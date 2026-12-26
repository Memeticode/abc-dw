namespace AbcDw;

/// <summary>
/// Makes each statement see the data as it was at one moment, in a database where that is a
/// setting and is off. It does nothing where <see cref="GetSnapshotReadsQuery"/> already says yes.
/// </summary>
/// <remarks>
/// <para>
/// The setting is the whole database's, and a database takes it only while nothing else is
/// connected to it. No connection is ended to make room: when another is open the command
/// fails at once with an <see cref="InvalidOperationException"/> that says so, and the
/// database is as it was.
/// </para>
/// <para>
/// A database does not take the setting inside a transaction. As part of a batch the command
/// is therefore done once the batch has been kept, after everything else of it, and a batch
/// that is only looked at shows the statement and does not run it.
/// </para>
/// </remarks>
public sealed record EnableSnapshotReadsCommand : ISqlCommand;
