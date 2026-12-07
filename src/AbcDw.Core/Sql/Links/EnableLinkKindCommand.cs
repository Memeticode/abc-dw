namespace AbcDw;

/// <summary>
/// Installs in the database what links of a kind need, such as an extension. Does nothing
/// when links of the kind can be made already.
/// </summary>
/// <param name="Kind">The kind of link.</param>
/// <remarks>
/// The command fails with <see cref="InvalidOperationException"/> when the database cannot
/// be made to take links of the kind by this login, with the reason
/// <see cref="GetLinkKindsQuery"/> gives.
/// </remarks>
public sealed record EnableLinkKindCommand(SqlLinkKind Kind) : ISqlCommand;
