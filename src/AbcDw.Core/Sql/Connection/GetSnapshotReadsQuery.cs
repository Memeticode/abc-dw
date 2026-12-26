namespace AbcDw;

/// <summary>
/// Asks whether one statement sees the data as it was at one moment, whatever others change
/// while it runs.
/// </summary>
/// <remarks>
/// A statement that reads the same rows more than once, such as one that counts the calls of a
/// state and the calls of its country, gives an answer that holds together only where this is
/// so: otherwise a load that ends between the two reads is in one count and not in the other.
/// On an engine where it is always so the answer is true. Where it is a setting of the
/// database, <see cref="EnableSnapshotReadsCommand"/> turns it on.
/// </remarks>
public sealed record GetSnapshotReadsQuery : ISqlQuery<bool>;
