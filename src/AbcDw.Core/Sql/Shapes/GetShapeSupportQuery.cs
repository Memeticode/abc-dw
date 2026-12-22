namespace AbcDw;

/// <summary>
/// Asks whether the database can hold shapes, values of the kinds
/// <see cref="SqlDataKind.Geography"/> and <see cref="SqlDataKind.Geometry"/>, and why not when
/// it cannot.
/// </summary>
public sealed record GetShapeSupportQuery : ISqlQuery<SqlShapeSupport>;

/// <summary>Whether a database can hold shapes.</summary>
/// <param name="Availability">
/// Whether it can, or could once <see cref="EnableShapesCommand"/> installed what is missing,
/// or cannot whatever the login it is reached with does.
/// </param>
/// <param name="Reason">
/// Why it cannot as things are, with the statement that changes it where there is one. Null
/// when it can.
/// </param>
public sealed record SqlShapeSupport(SqlLinkAvailability Availability, string? Reason);
