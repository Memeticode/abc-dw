namespace AbcDw;

/// <summary>
/// Tells, for every kind of link the model knows, whether this database can make links of
/// that kind, and whether it can read the constraints and indexes at the other end of one.
/// The answer has one entry for each <see cref="SqlLinkKind"/>, in the order of the kinds.
/// </summary>
/// <remarks>
/// What a database can link to depends on its engine, on what is installed in it, and on
/// what its login is allowed to do. So the answer is read from the database each time.
/// </remarks>
public sealed record GetLinkKindsQuery : ISqlQuery<IReadOnlyList<SqlLinkKindState>>;

/// <summary>What a database can do with links of a kind.</summary>
/// <param name="Kind">The kind of link.</param>
/// <param name="Availability">Whether links of the kind can be made.</param>
/// <param name="Reason">
/// Why links of the kind cannot be made as things are, and what would change that, in a
/// sentence or two. Null when they can be made.
/// </param>
/// <param name="Definitions">
/// Whether the constraints and indexes of the relations at the other end of a link of the
/// kind can be read, as <see cref="GetLinkRelationConstraintsQuery"/> and
/// <see cref="GetLinkRelationIndexesQuery"/> read them. That can need more of the database
/// than making a link does, so it is told apart: links can be made, and rows read through
/// them, while this is missing.
/// </param>
/// <param name="DefinitionsReason">
/// Why they cannot be read as things are, and what would change that, in a sentence or two.
/// Null when they can be read.
/// </param>
public sealed record SqlLinkKindState(
    SqlLinkKind Kind,
    SqlLinkAvailability Availability,
    string? Reason,
    SqlLinkAvailability Definitions,
    string? DefinitionsReason)
{
    /// <summary>
    /// The ways this database can encrypt a link of the kind, the least guarded first. A link
    /// is made or changed to one of them only. All three, unless the engine says otherwise.
    /// </summary>
    public IReadOnlyList<SqlLinkEncryption> Encryptions { get; init; } =
        [SqlLinkEncryption.Prefer, SqlLinkEncryption.Require, SqlLinkEncryption.VerifyFull];

    /// <summary>
    /// Why the encryption of a link of the kind is not chosen here as it is for others, and
    /// who decides it instead, in a sentence or two. Null when every way can be chosen.
    /// </summary>
    public string? EncryptionNote { get; init; }

    /// <summary>
    /// Whether a statement that reads a relation through a link of the kind more than once
    /// sees it as it was at one moment each time, whatever is changed at the other end
    /// meanwhile. False unless the engine says otherwise: then what is read twice, as a key
    /// that is checked and the rows it is checked for, can be of two moments.
    /// </summary>
    public bool ReadsOneState { get; init; }

    /// <summary>Whether two states say the same, the ways of encrypting compared one by one.</summary>
    public bool Equals(SqlLinkKindState? other) =>
        other is not null
        && Kind == other.Kind
        && Availability == other.Availability
        && Reason == other.Reason
        && Definitions == other.Definitions
        && DefinitionsReason == other.DefinitionsReason
        && Encryptions.SequenceEqual(other.Encryptions)
        && EncryptionNote == other.EncryptionNote
        && ReadsOneState == other.ReadsOneState;

    public override int GetHashCode() => HashCode.Combine(Kind, Availability, Reason, Definitions, DefinitionsReason);

    /// <summary>Checks that a link of the kind can be encrypted as the given one is.</summary>
    /// <exception cref="InvalidOperationException">It cannot, with the ways it can.</exception>
    public void CheckEncryption(SqlLink link)
    {
        if (!Encryptions.Contains(link.Encryption))
        {
            var ways = string.Join(" or ", Encryptions);
            throw new InvalidOperationException(
                $"A link to {SqlLinkRules.Describe(Kind)} is encrypted here as {ways} only, not as " +
                $"{link.Encryption}. {EncryptionNote}".TrimEnd());
        }
    }
}

/// <summary>
/// Whether a database can do something that may need more than it comes with: something with
/// links of a kind, or holding shapes.
/// </summary>
public enum SqlLinkAvailability
{
    /// <summary>It can.</summary>
    Available,

    /// <summary>
    /// Something is missing that <see cref="EnableLinkKindCommand"/>, or
    /// <see cref="EnableShapesCommand"/> for shapes, can install with the login the database
    /// is reached with.
    /// </summary>
    CanBeEnabled,

    /// <summary>
    /// It cannot, and nothing this login may do changes that.
    /// </summary>
    NotAvailable,
}
