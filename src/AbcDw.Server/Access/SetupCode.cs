using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace AbcDw.Server;

/// <summary>
/// The code that proves someone runs the deployment, by which its first administrator is
/// made: a deployment that has no administrator cannot ask one who may.
/// </summary>
/// <remarks>
/// <para>
/// The host makes the code up as it starts, keeps it in memory alone, and writes it to its
/// log when someone opens a deployment that has no administrator who may sign in. Whoever
/// can read the host's log runs the host, so the code is theirs to use. It is good for as
/// long as the host runs and the deployment has no administrator, and for nothing after.
/// </para>
/// <para>
/// It is 16 characters out of 32, so there are too many to find one by trying.
/// </para>
/// </remarks>
internal sealed class SetupCode(ILogger<SetupCode> logger, TimeProvider clock)
{
    // Without the letters and digits that are taken for one another when read off a screen: I, O, 0, and 1.
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int Length = 16;

    /// <summary>How long the code is not written to the log again for, so that asking often does not fill the log.</summary>
    private static readonly TimeSpan SaidAgainAfter = TimeSpan.FromMinutes(10);

    private readonly string _code = new(RandomNumberGenerator.GetItems<char>(Alphabet, Length));
    private readonly Lock _saying = new();
    private DateTimeOffset? _saidAt;

    /// <summary>
    /// Writes the code to the host's log, for whoever runs the deployment to read. It is
    /// written once in a while and not every time it is asked for.
    /// </summary>
    public void Announce()
    {
        lock (_saying)
        {
            var now = clock.GetUtcNow();
            if (_saidAt is { } said && now - said < SaidAgainAfter)
            {
                return;
            }

            _saidAt = now;
        }

        logger.LogWarning(
            "This deployment has no administrator who may sign in. Open it in a browser and type this setup code " +
            "to make one: {SetupCode}",
            string.Join('-', _code.Chunk(4).Select(group => new string(group))));
    }

    /// <summary>Whether what was typed is the code. Capitals, blanks, and dashes do not matter.</summary>
    public bool Is(string? typed)
    {
        var given = new string((typed ?? "").Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(given), Encoding.ASCII.GetBytes(_code));
    }
}
