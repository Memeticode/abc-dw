namespace AbcDw;

/// <summary>
/// An operation needs something of AbcDw's own that setting up the database creates, such as
/// a schema or a table, and the database does not have it.
/// </summary>
/// <remarks>
/// Nothing creates these on the way to doing something else. They are created when the
/// database is set up, with <see cref="AbcDwDatabase.SetUpAsync"/>, so that what AbcDw keeps
/// in a database comes into being in one place, when someone has asked for it.
/// </remarks>
public sealed class DatabaseNotSetUpException(string missing) : InvalidOperationException(
    $"The database is not set up for this yet: {missing} is missing. It is created when the database is set up.")
{
    /// <summary>What is missing, in words, such as <c>schema 'reference'</c>.</summary>
    public string Missing { get; } = missing;
}
