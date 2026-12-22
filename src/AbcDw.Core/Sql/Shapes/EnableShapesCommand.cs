namespace AbcDw;

/// <summary>
/// Installs in the database what holding shapes needs and it lacks, such as an extension.
/// Does nothing when nothing is missing.
/// </summary>
/// <remarks>
/// The command fails with <see cref="InvalidOperationException"/> when the database cannot be
/// made to hold shapes by this login, with the reason <see cref="GetShapeSupportQuery"/> gives.
/// </remarks>
public sealed record EnableShapesCommand : ISqlCommand;
