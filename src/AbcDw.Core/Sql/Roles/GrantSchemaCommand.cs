namespace AbcDw;

/// <summary>
/// Lets a role do something in a schema: with what the schema holds now, and with what the
/// login the controller connects with makes in it later. Does nothing the role may do already.
/// </summary>
/// <param name="Schema">The schema.</param>
/// <param name="Role">The role.</param>
/// <param name="Access">What the role may do there.</param>
public sealed record GrantSchemaCommand(string Schema, string Role, SqlSchemaAccess Access) : ISqlCommand;

/// <summary>What a role may do in a schema.</summary>
public enum SqlSchemaAccess
{
    /// <summary>Read every table and view in it.</summary>
    Read,

    /// <summary>Add, change, and remove the rows of every table in it. It says nothing of reading them.</summary>
    Load,

    /// <summary>Own objects in it: a view or a routine can be made the role's.</summary>
    Own,
}
