namespace AbcDw;

/// <summary>
/// Gives a table that exists a comment, in place of any it has, or takes its comment away when
/// <paramref name="Comment"/> is null. Nothing else of the table changes.
/// </summary>
/// <param name="Table">The table.</param>
/// <param name="Comment">The comment, which follows the rules <see cref="SqlTable.Comment"/> lists, or null for none.</param>
/// <remarks>
/// The command fails with <see cref="ArgumentException"/> when the comment breaks a rule, and
/// with <see cref="InvalidOperationException"/> when the table does not exist.
/// </remarks>
public sealed record SetTableCommentCommand(SqlObjectName Table, string? Comment) : ISqlCommand;
