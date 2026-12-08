namespace AbcDw;

/// <summary>Creates the view, or replaces its definition when it already exists.</summary>
/// <remarks>
/// The view's definition is one SELECT statement. A definition that holds a second statement
/// is refused with <see cref="InvalidOperationException"/> or by the database, and none of it
/// is run, so text that a person wrote can be given as a definition.
/// </remarks>
public sealed record CreateOrReplaceViewCommand(SqlView View) : ISqlCommand;
