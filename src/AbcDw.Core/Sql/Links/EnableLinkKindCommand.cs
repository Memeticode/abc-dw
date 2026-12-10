namespace AbcDw;

/// <summary>
/// Installs in the database what links of a kind need and it lacks, such as an extension:
/// what making a link needs, and what reading the constraints and indexes at the other end
/// needs. Does nothing when nothing is missing that this login could install.
/// </summary>
/// <param name="Kind">The kind of link.</param>
/// <remarks>
/// The command fails with <see cref="InvalidOperationException"/> when the database cannot
/// be made to take links of the kind by this login, with the reason
/// <see cref="GetLinkKindsQuery"/> gives. When links can be made and only what reading
/// constraints and indexes needs cannot be installed, it leaves that as it is, and
/// <see cref="SqlLinkKindState.DefinitionsReason"/> goes on saying why.
/// </remarks>
public sealed record EnableLinkKindCommand(SqlLinkKind Kind) : ISqlCommand;
