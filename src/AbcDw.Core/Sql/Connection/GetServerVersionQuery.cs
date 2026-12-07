namespace AbcDw;

/// <summary>Asks the database server for its version.</summary>
/// <remarks>
/// The answer is in the server's own words, without the engine's name, for example
/// <c>17.5 (Debian 17.5-1.pgdg120+1)</c>. It is for showing to a person: its form differs
/// between engines, so code must not take it apart.
/// </remarks>
public sealed record GetServerVersionQuery : ISqlQuery<string>;
