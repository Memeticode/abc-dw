namespace AbcDw;

/// <summary>
/// What a user may do in a deployment. The roles are in order: each may do what the one
/// before it may, and more, so a role is enough for what asks for a lesser one.
/// </summary>
public enum UserRole
{
    /// <summary>Sees what there is: the definitions, the rows, and where each comes from. Changes nothing.</summary>
    Consumer = 0,

    /// <summary>
    /// Also changes what the warehouse holds: sources and their datasets, references and
    /// their rows, transformations and validations, and what refreshing them does.
    /// </summary>
    Engineer = 1,

    /// <summary>
    /// Also changes the deployment itself: its database, what it calls itself, its secrets,
    /// its connections to other servers, and its users.
    /// </summary>
    Administrator = 2,
}
