using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Sql.Rows;

public sealed class SqlShapeTextTests
{
    private static string Flat(string text) => SqlShapeText.Read(text, SqlDataKind.Geometry);

    private static string OnEarth(string text) => SqlShapeText.Read(text, SqlDataKind.Geography);

    private static string Refusal(string text, SqlDataKind kind = SqlDataKind.Geometry) =>
        Assert.Throws<ArgumentException>(() => SqlShapeText.Read(text, kind)).Message;

    private static string FromHex(string hexadecimal, SqlDataKind kind) =>
        SqlShapeText.FromExtendedBinary(Convert.FromHexString(hexadecimal), kind);

    [Theory]
    [InlineData("POINT (4.47917 51.9225)")]
    [InlineData("POINT EMPTY")]
    [InlineData("LINESTRING (0 0, 3 4)")]
    [InlineData("POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))")]
    [InlineData("POLYGON ((0 0, 9 0, 9 9, 0 9, 0 0), (1 1, 2 1, 2 2, 1 1))")]
    [InlineData("MULTIPOINT ((1 2), (3 4))")]
    [InlineData("MULTIPOINT ((1 2), EMPTY)")]
    [InlineData("MULTILINESTRING ((0 0, 1 1), (2 2, 3 3))")]
    [InlineData("MULTIPOLYGON (((0 0, 1 0, 1 1, 0 0)), ((5 5, 6 5, 6 6, 5 5)))")]
    [InlineData("GEOMETRYCOLLECTION (POINT (1 2), LINESTRING (0 0, 1 1))")]
    [InlineData("GEOMETRYCOLLECTION EMPTY")]
    [InlineData("CIRCULARSTRING (4 51, 4.5 51.5, 5 51)")]
    [InlineData("COMPOUNDCURVE (CIRCULARSTRING (0 0, 1 1, 2 0), (2 0, 3 0))")]
    [InlineData("CURVEPOLYGON (CIRCULARSTRING (0 0, 4 0, 4 4, 0 4, 0 0), (1 1, 3 3, 3 1, 1 1))")]
    [InlineData("MULTICURVE ((0 0, 5 5), CIRCULARSTRING (4 0, 4 4, 8 4))")]
    [InlineData("MULTISURFACE (CURVEPOLYGON (CIRCULARSTRING (0 0, 4 0, 4 4, 0 4, 0 0)), ((10 10, 14 12, 11 10, 10 10)))")]
    [InlineData("TRIANGLE ((0 0, 0 9, 9 0, 0 0))")]
    [InlineData("TIN (((0 0, 0 1, 1 0, 0 0)), ((0 1, 1 1, 1 0, 0 1)))")]
    [InlineData("POLYHEDRALSURFACE (((0 0, 0 1, 1 1, 1 0, 0 0)))")]
    [InlineData("POINT Z (4.4 51.9 12.5)")]
    [InlineData("POINT M (4.4 51.9 7)")]
    [InlineData("LINESTRING ZM (0 0 1 2, 3 4 5 6)")]
    [InlineData("GEOMETRYCOLLECTION Z (POINT Z (1 2 3), LINESTRING Z (0 0 0, 1 1 1))")]
    [InlineData("SRID=28992;POINT (155000 463000)")]
    public void AShapeThatIsWrittenAsOneIsReadBackAsItIs(string text)
    {
        Assert.Equal(text, Flat(text));
    }

    [Theory]
    [InlineData("point(4.47917 51.9225)", "POINT (4.47917 51.9225)")]
    [InlineData("  Point  ( 1   2 )  ", "POINT (1 2)")]
    [InlineData("POLYGON((4 51,5 51,5 52,4 52,4 51))", "POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))")]
    [InlineData("MULTIPOINT (1 2, 3 4)", "MULTIPOINT ((1 2), (3 4))")]
    [InlineData("POINT (1 2 3)", "POINT Z (1 2 3)")]
    [InlineData("POINT (1 2 3 4)", "POINT ZM (1 2 3 4)")]
    [InlineData("POINTZ (1 2 3)", "POINT Z (1 2 3)")]
    [InlineData("LINESTRING M EMPTY", "LINESTRING M EMPTY")]
    [InlineData("GEOMETRYCOLLECTION Z (POINT (1 2 3))", "GEOMETRYCOLLECTION Z (POINT Z (1 2 3))")]
    [InlineData("srid=28992; point (155000 463000)", "SRID=28992;POINT (155000 463000)")]
    [InlineData("SRID=0;POINT (1 2)", "POINT (1 2)")]
    [InlineData("POINT (1.50 -0.0)", "POINT (1.5 0)")]
    [InlineData("POINT (1e3 2.5E-7)", "POINT (1000 0.00000025)")]
    [InlineData("POINT (+1 .5)", "POINT (1 0.5)")]
    [InlineData("POINT (123456789012345680000 -0.1)", "POINT (123456789012345680000 -0.1)")]
    public void TextIsReadMoreFreelyThanItIsWritten(string text, string written)
    {
        Assert.Equal(written, Flat(text));
    }

    [Fact]
    public void TheUsualCoordinateSystemIsLeftOutAndItIsAnotherForEachKind()
    {
        Assert.Equal("POINT (4.4 51.9)", OnEarth("SRID=4326;POINT (4.4 51.9)"));
        Assert.Equal("SRID=4269;POINT (4.4 51.9)", OnEarth("SRID=4269;POINT (4.4 51.9)"));
        Assert.Equal("SRID=4326;POINT (4.4 51.9)", Flat("SRID=4326;POINT (4.4 51.9)"));
        Assert.Equal("POINT (4.4 51.9)", Flat("POINT (4.4 51.9)"));
    }

    [Theory]
    [InlineData("", "The name of a form is expected at character 1, such as POINT, LINESTRING, or POLYGON.")]
    [InlineData("4.4 51.9", "The name of a form is expected at character 1, such as POINT, LINESTRING, or POLYGON.")]
    [InlineData("POINT", "The text ends where an opening bracket or EMPTY after POINT is expected.")]
    [InlineData("POINT (1)", "The point at character 9 has 1 number. A point has an x and a y, with a space between them, and after them a height, a measure, or both.")]
    [InlineData("POINT (1, 2)", "The point at character 9 has 1 number. A point has an x and a y, with a space between them, and after them a height, a measure, or both.")]
    [InlineData("POINT (1 2", "The text ends where a closing bracket at the end of the POINT is expected.")]
    [InlineData("POINT (1 2) x", "There is text after the end of the shape, from character 13.")]
    [InlineData("POINT (1 two)", "The point at character 10 has 1 number. A point has an x and a y, with a space between them, and after them a height, a measure, or both.")]
    [InlineData("POINT (1 2.3.4)", "'2.3.4' is not a number. A number is written with a point before its decimals, like 12.5.")]
    [InlineData("LINESTRING (0 0, 1 1 1)", "The point at character 23 has 3 numbers where the shape's other points, or what follows the name of its form, say 2.")]
    [InlineData("POINT Z (1 2)", "The point at character 13 has 2 numbers where the shape's other points, or what follows the name of its form, say 3.")]
    [InlineData("MULTIPOINT (POINT (1 2), LINESTRING (0 0, 1 1))", "A MULTIPOINT cannot have a LINESTRING as a part.")]
    [InlineData("GEOMETRYCOLLECTION ((1 2))", "Each part of a GEOMETRYCOLLECTION starts with the name of its form, and the part at character 21 does not.")]
    [InlineData("SRID=x;POINT (1 2)", "SRID= is followed by the number of a coordinate system, such as SRID=4326;.")]
    [InlineData("SRID=4326 POINT (1 2)", "There is 'P' at character 11 where a semicolon after the coordinate system is expected.")]
    public void TextThatIsNotAShapeIsRefusedWithTheReason(string text, string reason)
    {
        Assert.Equal(reason, Refusal(text));
    }

    [Fact]
    public void AFormThatIsNotOneIsRefusedWithTheFormsThereAre()
    {
        Assert.Equal(
            "'CIRCLE' is not the name of a form. The forms are POINT, LINESTRING, POLYGON, MULTIPOINT, MULTILINESTRING, " +
            "MULTIPOLYGON, GEOMETRYCOLLECTION, CIRCULARSTRING, COMPOUNDCURVE, CURVEPOLYGON, MULTICURVE, MULTISURFACE, " +
            "POLYHEDRALSURFACE, TIN, TRIANGLE.",
            Refusal("CIRCLE (1 2, 3)"));
    }

    [Theory]
    [InlineData("POINT (51.9225 104.47917)", "51.9225 104.47917")]
    [InlineData("POINT (181 0)", "181 0")]
    [InlineData("LINESTRING (0 0, 4 -90.5)", "4 -90.5")]
    [InlineData("GEOMETRYCOLLECTION (POLYGON ((0 0, 200 0, 1 1, 0 0)))", "200 0")]
    public void AShapeOnTheEarthIsHeldToTheEarth(string text, string point)
    {
        Assert.Equal(
            $"The point {point} is not on the earth. The longitude comes first and is from -180 to 180, and the " +
            "latitude follows and is from -90 to 90.",
            Refusal(text, SqlDataKind.Geography));

        // A flat shape is held to nothing.
        Assert.NotNull(Flat(text));
    }

    [Fact]
    public void WhatPostGisHandsOverIsWrittenTheSameWay()
    {
        // As PostgreSQL writes a geography and a geometry as text. The first two were read
        // from a SQL Server's geography::Point(51.9225, 4.47917, 4326) through PostGIS.
        Assert.Equal(
            "POINT (4.47917 51.9225)",
            FromHex("0101000020E6100000B4E55C8AABEA1140AE47E17A14F64940", SqlDataKind.Geography));
        Assert.Equal(
            "SRID=4326;POINT (4.47917 51.9225)",
            FromHex("0101000020E6100000B4E55C8AABEA1140AE47E17A14F64940", SqlDataKind.Geometry));

        // Without a coordinate system, and in the byte order of the network.
        Assert.Equal("POINT (4.47917 51.9225)", FromHex("0101000000B4E55C8AABEA1140AE47E17A14F64940", SqlDataKind.Geometry));
        Assert.Equal("POINT (1 2)", FromHex("00000000013FF00000000000004000000000000000", SqlDataKind.Geometry));

        // An area, a point with a height as PostGIS and as the standard number it, and an arc.
        Assert.Equal(
            "POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))",
            FromHex(
                "01030000000100000005000000000000000000104000000000008049400000000000001440000000000080494000000000000014400000000000004A4000000000000010400000000000004A4000000000000010400000000000804940",
                SqlDataKind.Geometry));
        Assert.Equal(
            "POINT Z (1 2 3)", FromHex("0101000080000000000000F03F00000000000000400000000000000840", SqlDataKind.Geometry));
        Assert.Equal(
            "POINT Z (1 2 3)", FromHex("01E9030000000000000000F03F00000000000000400000000000000840", SqlDataKind.Geometry));
        Assert.Equal(
            "CIRCULARSTRING (4 51, 4.5 51.5, 5 51)",
            FromHex(
                "0108000000030000000000000000001040000000000080494000000000000012400000000000C0494000000000000014400000000000804940",
                SqlDataKind.Geometry));

        // A point with nothing in it is kept as one whose numbers are not numbers.
        Assert.Equal("POINT EMPTY", FromHex("0101000000000000000000F87F000000000000F87F", SqlDataKind.Geometry));
    }

    [Theory]
    [InlineData("")]
    [InlineData("02")]
    [InlineData("0101000000B4E55C8AABEA1140")]
    [InlineData("0163000000")]
    [InlineData("0102000000FFFFFFFF")]
    [InlineData("0101000000B4E55C8AABEA1140AE47E17A14F6494000")]
    public void BytesThatAreNotAShapeAreRefused(string hexadecimal)
    {
        var refusal = Assert.Throws<FormatException>(() => FromHex(hexadecimal, SqlDataKind.Geometry));
        Assert.StartsWith("The database handed over a shape that cannot be read.", refusal.Message);
    }

    [Theory]
    [InlineData("POINT (1 2)", false)]
    [InlineData("GEOMETRYCOLLECTION (POINT (1 2), LINESTRING (0 0, 1 1))", false)]
    [InlineData("CIRCULARSTRING (4 51, 4.5 51.5, 5 51)", true)]
    [InlineData("GEOMETRYCOLLECTION (POINT (1 2), COMPOUNDCURVE ((0 0, 1 1)))", true)]
    [InlineData("MULTISURFACE (((0 0, 1 0, 1 1, 0 0)))", true)]
    public void AShapeSaysWhetherItHasAnArc(string written, bool holdsCurve)
    {
        Assert.Equal(holdsCurve, SqlShapeText.HoldsCurve(written));
    }

    [Theory]
    [InlineData("POINT (4.4 51.9)", SqlDataKind.Geography, "POINT (4.4 51.9)", 4326)]
    [InlineData("POINT (4.4 51.9)", SqlDataKind.Geometry, "POINT (4.4 51.9)", 0)]
    [InlineData("SRID=28992;POINT Z (1 2 3)", SqlDataKind.Geometry, "POINT (1 2 3)", 28992)]
    [InlineData("POINT M (1 2 4)", SqlDataKind.Geometry, "POINT (1 2 NULL 4)", 0)]
    [InlineData("LINESTRING ZM (0 0 1 2, 3 4 5 6)", SqlDataKind.Geometry, "LINESTRING (0 0 1 2, 3 4 5 6)", 0)]
    [InlineData("GEOMETRYCOLLECTION M (POINT M (1 2 4), LINESTRING M (0 0 1, 1 1 2))", SqlDataKind.Geometry, "GEOMETRYCOLLECTION (POINT (1 2 NULL 4), LINESTRING (0 0 NULL 1, 1 1 NULL 2))", 0)]
    [InlineData("SRID=4269;POINT EMPTY", SqlDataKind.Geography, "POINT EMPTY", 4269)]
    public void AShapeIsAlsoWrittenWithoutTheWordsForWhatAPointHasAndReadBackFromThat(
        string written, SqlDataKind kind, string unworded, int srid)
    {
        Assert.Equal((unworded, srid), SqlShapeText.ToUnworded(written, kind));
        Assert.Equal(written, SqlShapeText.FromUnworded(unworded, srid, kind));
    }

    [Theory]
    [InlineData("POINT (1 NULL)")]
    [InlineData("POINT (NULL 2 3)")]
    [InlineData("POINT (1 2 NULL 4 5)")]
    [InlineData("LINESTRING (0 0 1, 1 1 NULL)")]
    public void NullStandsOnlyWhereAHeightOrAMeasureWouldAndTheSameInEveryPoint(string text)
    {
        Assert.Throws<FormatException>(() => SqlShapeText.FromUnworded(text, 0, SqlDataKind.Geometry));
    }

    [Fact]
    public void AShapeSaysWhichFormsItIsMadeOf()
    {
        Assert.Equal(["POINT"], SqlShapeText.FormsOf("SRID=28992;POINT Z (1 2 3)"));
        Assert.Equal(
            ["GEOMETRYCOLLECTION", "TIN", "TRIANGLE", "POINT"],
            SqlShapeText.FormsOf("GEOMETRYCOLLECTION (TIN (((0 0, 0 1, 1 0, 0 0))), TRIANGLE ((0 0, 0 9, 9 0, 0 0)), POINT EMPTY, POINT M (1 2 3))"));
        Assert.Equal(["MULTILINESTRING"], SqlShapeText.FormsOf("MULTILINESTRING ((0 0, 1 1), (2 2, 3 3))"));
    }

    [Theory]
    [InlineData("POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))", "POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))")]
    [InlineData("POLYGON ((4 51, 4 52, 5 52, 5 51, 4 51))", "POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))")]
    [InlineData(
        "POLYGON ((0 0, 10 0, 10 10, 0 10, 0 0), (4 4, 6 4, 6 6, 4 6, 4 4))",
        "POLYGON ((0 0, 10 0, 10 10, 0 10, 0 0), (4 4, 4 6, 6 6, 6 4, 4 4))")]
    [InlineData(
        "POLYGON ((0 0, 0 10, 10 10, 10 0, 0 0), (4 4, 4 6, 6 6, 6 4, 4 4))",
        "POLYGON ((0 0, 10 0, 10 10, 0 10, 0 0), (4 4, 4 6, 6 6, 6 4, 4 4))")]
    [InlineData(
        "MULTIPOLYGON (((4 51, 4 52, 5 52, 5 51, 4 51)), ((0 0, 1 0, 1 1, 0 1, 0 0)))",
        "MULTIPOLYGON (((4 51, 5 51, 5 52, 4 52, 4 51)), ((0 0, 1 0, 1 1, 0 1, 0 0)))")]
    [InlineData(
        "GEOMETRYCOLLECTION (POINT (1 2), POLYGON ((4 51, 4 52, 5 52, 5 51, 4 51)))",
        "GEOMETRYCOLLECTION (POINT (1 2), POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51)))")]
    // Around the north pole, across where the longitudes start over, and south of the equator.
    [InlineData("POLYGON ((0 80, -90 80, 180 80, 90 80, 0 80))", "POLYGON ((0 80, 90 80, 180 80, -90 80, 0 80))")]
    [InlineData("POLYGON ((179 10, 179 11, -179 11, -179 10, 179 10))", "POLYGON ((179 10, -179 10, -179 11, 179 11, 179 10))")]
    [InlineData("POLYGON ((20 -30, 20 -29, 21 -29, 21 -30, 20 -30))", "POLYGON ((20 -30, 21 -30, 21 -29, 20 -29, 20 -30))")]
    [InlineData(
        "CURVEPOLYGON (COMPOUNDCURVE ((0 0, 0 2), CIRCULARSTRING (0 2, 1 3, 2 2), (2 2, 2 0, 0 0)))",
        "CURVEPOLYGON (COMPOUNDCURVE ((0 0, 2 0, 2 2), CIRCULARSTRING (2 2, 1 3, 0 2), (0 2, 0 0)))")]
    public void AnAreaOnTheEarthIsWrittenWithItsOuterRingAnticlockwiseAndItsHolesClockwise(string given, string written)
    {
        Assert.Equal(written, OnEarth(given));

        // What is written so is left so, and a flat area is written as it was given.
        Assert.Equal(written, OnEarth(written));
        Assert.Equal(given, Flat(given));
    }

    [Fact]
    public void WhatADatabaseHandsOverAsAnAreaOnTheEarthIsWrittenTheSameWayRound()
    {
        // POLYGON((4 51,4 52,5 52,5 51,4 51)) as PostGIS keeps it, which is the way it was given.
        const string clockwise =
            "0103000020E610000001000000050000000000000000001040000000000080494000000000000010400000000000004A40" +
            "00000000000014400000000000004A40000000000000144000000000008049400000000000001040000000000080494" + "0";

        Assert.Equal("POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))", FromHex(clockwise, SqlDataKind.Geography));
        Assert.Equal("SRID=4326;POLYGON ((4 51, 4 52, 5 52, 5 51, 4 51))", FromHex(clockwise, SqlDataKind.Geometry));
    }

    [Fact]
    public void OnlyTheTwoKindsOfShapesAreShapes()
    {
        Assert.Equal(
            [SqlDataKind.Geography, SqlDataKind.Geometry],
            Enum.GetValues<SqlDataKind>().Where(SqlShapeText.IsShape));
        Assert.Throws<ArgumentException>(() => SqlShapeText.Read("POINT (1 2)", SqlDataKind.String));
    }
}
