namespace AbcDw;

/// <summary>
/// A way to read a column of a relation other than as what it is, where the database keeps
/// something whose meaning it does not say. A dataset that reads a column in such a way is
/// registered with it, and its view hands the column over as the reading makes it.
/// </summary>
/// <remarks>
/// The readings there are today are of a flat shape, a <see cref="SqlDataKind.Geometry"/>
/// value, that the database keeps as a type of its own with two numbers to a point and
/// nothing that says what they measure, as PostgreSQL's <c>point</c> does. Read as it is, it is
/// a flat shape. Read as a place on the earth, it is a <see cref="SqlDataKind.Geography"/>
/// value in the usual coordinate system, and the reading says which of the two numbers is the
/// longitude. A shape that is not on the earth when it is read that way is refused, not moved.
/// </remarks>
public enum SqlColumnReading
{
    /// <summary>A place on the earth: the first number of each point is its longitude and the second its latitude, in degrees.</summary>
    OnTheEarth,

    /// <summary>A place on the earth: the first number of each point is its latitude and the second its longitude, in degrees.</summary>
    OnTheEarthLatitudeFirst,
}

/// <summary>What the readings of <see cref="SqlColumnReading"/> make of a column.</summary>
public static class SqlColumnReadings
{
    /// <summary>The kind of value a column holds when it is read in the given way.</summary>
    public static SqlDataKind KindOf(SqlColumnReading reading) => reading switch
    {
        SqlColumnReading.OnTheEarth or SqlColumnReading.OnTheEarthLatitudeFirst => SqlDataKind.Geography,
        _ => throw new ArgumentException($"'{reading}' is not a known way to read a column."),
    };

    /// <summary>The reading in words, as the end of a sentence about a column that is read that way.</summary>
    public static string Words(SqlColumnReading reading) => reading switch
    {
        SqlColumnReading.OnTheEarth => "as a place on the earth, longitude first",
        SqlColumnReading.OnTheEarthLatitudeFirst => "as a place on the earth, latitude first",
        _ => reading.ToString(),
    };
}
