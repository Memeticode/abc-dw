using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Counts the commands that are sent to a database from where it is begun, as the drivers
/// themselves tell of them: Npgsql through the activity it starts for a command, SqlClient
/// through what it writes before one. Nothing of AbcDw is changed or wrapped for it.
/// </summary>
/// <remarks>
/// <para>
/// It counts what is sent in the flow of work it was begun in, and so by the test that began
/// it: the drivers tell of every command of the process, and each is given to the count of
/// the flow that sent it, which for the tests running beside this one is none.
/// </para>
/// <para>
/// A command is what a driver sends as one: a statement, or several sent together. Opening a
/// connection, and beginning or ending a transaction, is none.
/// </para>
/// </remarks>
public sealed class SqlCommandCount : IDisposable
{
    private static readonly AsyncLocal<SqlCommandCount?> OfThisFlow = new();
    private static readonly Lock Gate = new();
    private static bool _listening;

    private readonly ConcurrentQueue<string> _sent = new();

    private SqlCommandCount()
    {
    }

    /// <summary>Begins to count what the flow of work that calls this sends, until what it returns is disposed of.</summary>
    public static SqlCommandCount Begin()
    {
        Listen();
        return OfThisFlow.Value = new SqlCommandCount();
    }

    /// <summary>The text of each command that was sent, in the order they were told of.</summary>
    public IReadOnlyList<string> Sent => [.. _sent];

    /// <summary>The commands as lines to read, each on one line and cut to a length.</summary>
    public string Listed => string.Join(
        Environment.NewLine,
        Sent.Select((text, at) =>
        {
            var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return $"{at + 1,3}. {(line.Length > 160 ? line[..160] + "…" : line)}";
        }));

    public void Dispose()
    {
        if (ReferenceEquals(OfThisFlow.Value, this))
        {
            OfThisFlow.Value = null;
        }
    }

    /// <summary>Has the drivers tell of their commands, once for the process and from then on.</summary>
    private static void Listen()
    {
        lock (Gate)
        {
            if (_listening)
            {
                return;
            }

            ActivitySource.AddActivityListener(new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Npgsql",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,

                // Npgsql says what a command holds once it has been sent. What it starts for anything else holds no statement.
                ActivityStopped = activity =>
                {
                    if ((activity.GetTagItem("db.query.text") ?? activity.GetTagItem("db.statement")) is string text)
                    {
                        OfThisFlow.Value?._sent.Enqueue(text);
                    }
                },
            });
            DiagnosticListener.AllListeners.Subscribe(new Drivers());
            _listening = true;
        }
    }

    /// <summary>Hears of each source of diagnostics the process has, and listens to SqlClient's.</summary>
    private sealed class Drivers : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
    {
        void IObserver<DiagnosticListener>.OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "SqlClientDiagnosticListener")
            {
                listener.Subscribe(this);
            }
        }

        void IObserver<KeyValuePair<string, object?>>.OnNext(KeyValuePair<string, object?> told)
        {
            // What SqlClient writes before it sends a command holds the command. Its type is the driver's own, so it is read by name.
            if (told.Key.EndsWith("WriteCommandBefore", StringComparison.Ordinal)
                && told.Value is { } payload
                && payload.GetType().GetProperty("Command")?.GetValue(payload) is DbCommand command)
            {
                OfThisFlow.Value?._sent.Enqueue(command.CommandText);
            }
        }

        void IObserver<DiagnosticListener>.OnCompleted()
        {
        }

        void IObserver<DiagnosticListener>.OnError(Exception error)
        {
        }

        void IObserver<KeyValuePair<string, object?>>.OnCompleted()
        {
        }

        void IObserver<KeyValuePair<string, object?>>.OnError(Exception error)
        {
        }
    }
}
