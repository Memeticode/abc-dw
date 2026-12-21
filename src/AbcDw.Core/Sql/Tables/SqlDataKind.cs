namespace AbcDw;

/// <summary>
/// The kinds of values a SQL column, parameter, or return value can hold.
/// Each database engine maps every kind to one of its own types.
/// </summary>
public enum SqlDataKind
{
    /// <summary>True or false.</summary>
    Boolean,

    /// <summary>A 16-bit signed integer.</summary>
    Int16,

    /// <summary>A 32-bit signed integer.</summary>
    Int32,

    /// <summary>A 64-bit signed integer.</summary>
    Int64,

    /// <summary>A 32-bit floating-point number.</summary>
    Float32,

    /// <summary>A 64-bit floating-point number.</summary>
    Float64,

    /// <summary>An exact decimal number.</summary>
    Decimal,

    /// <summary>Text of any length.</summary>
    String,

    /// <summary>A universally unique identifier.</summary>
    Uuid,

    /// <summary>Raw bytes.</summary>
    Binary,

    /// <summary>A calendar date with no time of day.</summary>
    Date,

    /// <summary>A time of day with no date.</summary>
    Time,

    /// <summary>A date and time with no time zone.</summary>
    DateTime,

    /// <summary>A date and time that identifies one instant, stored with a time zone or UTC offset.</summary>
    DateTimeOffset,

    /// <summary>A JSON document.</summary>
    JSON,

    /// <summary>
    /// A shape on the earth: a point, a line, an area, or several of them, whose coordinates are
    /// a longitude and a latitude in degrees. <see cref="SqlShapeText"/> says how one is written.
    /// </summary>
    Geography,

    /// <summary>
    /// A shape on a flat plane: a point, a line, an area, or several of them, whose coordinates
    /// are an x and a y in the unit of its coordinate system. <see cref="SqlShapeText"/> says
    /// how one is written.
    /// </summary>
    Geometry,
}
