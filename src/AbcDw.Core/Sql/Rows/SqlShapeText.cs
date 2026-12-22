using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace AbcDw;

/// <summary>
/// Reads and writes a shape: a value of the kind <see cref="SqlDataKind.Geography"/>, which is
/// on the earth, or <see cref="SqlDataKind.Geometry"/>, which is on a flat plane.
/// </summary>
/// <remarks>
/// <para>
/// A shape is written as its well-known text, in one way wherever it is shown, typed, or sent:
/// </para>
/// <list type="table">
/// <item><term><c>POINT (4.47917 51.9225)</c></term><description>a point: x then y, which on the earth is longitude then latitude, in degrees</description></item>
/// <item><term><c>LINESTRING (0 0, 3 4)</c></term><description>a line through its points</description></item>
/// <item><term><c>POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))</c></term><description>an area: its outer ring, then any holes</description></item>
/// <item><term><c>POINT Z (4.4 51.9 12.5)</c></term><description>a point with a height. <c>M</c> and <c>ZM</c> say that a measure follows.</description></item>
/// <item><term><c>POINT EMPTY</c></term><description>a shape with nothing in it</description></item>
/// <item><term><c>SRID=28992;POINT (155000 463000)</c></term><description>a shape in the coordinate system of that number</description></item>
/// </list>
/// <para>
/// The coordinate system is left out when it is the usual one: 4326 (WGS 84) for a shape on
/// the earth, and none (0) for a flat one. The names of the forms are in capitals, a space
/// follows each name and each comma, and a number is written with a point before its decimals
/// and never as a power of ten.
/// </para>
/// <para>
/// An area on the earth is the smaller side of its ring, whichever way round the ring was
/// given, and is written one way: its outer ring anticlockwise, as seen from above it, and its
/// holes clockwise. That is the way round that says the same to an engine that tells the two
/// sides of a ring apart by it. A flat area is written as it was given.
/// </para>
/// <para>
/// Text is read more freely than it is written: capitals and spaces do not matter, and a
/// height or measure is also taken from the number of coordinates. What is checked is that the
/// text is a shape. Whether the shape is one the database holds, such as an area whose ring
/// ends where it began, is for the database to say.
/// </para>
/// </remarks>
public static class SqlShapeText
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>The coordinate system a shape on the earth has when none is said: WGS 84.</summary>
    public const int EarthSrid = 4326;

    /// <summary>Whether values of the kind are shapes.</summary>
    public static bool IsShape(SqlDataKind kind) => kind is SqlDataKind.Geography or SqlDataKind.Geometry;

    /// <summary>The forms a shape can have, numbered as the well-known binary numbers them.</summary>
    private enum Form
    {
        Point = 1,
        LineString = 2,
        Polygon = 3,
        MultiPoint = 4,
        MultiLineString = 5,
        MultiPolygon = 6,
        GeometryCollection = 7,
        CircularString = 8,
        CompoundCurve = 9,
        CurvePolygon = 10,
        MultiCurve = 11,
        MultiSurface = 12,
        PolyhedralSurface = 15,
        Tin = 16,
        Triangle = 17,
    }

    private static readonly Dictionary<string, Form> Forms = Enum.GetValues<Form>()
        .ToDictionary(form => form.ToString().ToUpperInvariant(), StringComparer.Ordinal);

    /// <summary>One shape, or one part of one.</summary>
    /// <param name="Form">Its form.</param>
    /// <param name="Points">The points of a point, a line, or an arc. A point has one, or none when it is empty.</param>
    /// <param name="Rings">The rings of an area or a triangle, each a list of points.</param>
    /// <param name="Parts">The shapes a shape of several is made of.</param>
    private sealed record Shape(
        Form Form, List<double[]> Points, List<List<double[]>> Rings, List<Shape> Parts)
    {
        public bool IsEmpty => Points.Count == 0 && Rings.Count == 0 && Parts.Count == 0;
    }

    /// <summary>A whole shape: what it is made of, whether its points have a height and a measure, and its coordinate system.</summary>
    private sealed record Whole(Shape Shape, bool HasZ, bool HasM, int? Srid);

    /// <summary>The reason text or bytes are not a shape, as a sentence.</summary>
    private sealed class NotAShapeException(string reason) : Exception(reason);

    /// <summary>
    /// Reads text as a shape and returns it as a shape is written, which is the value a column
    /// of the kind holds.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="kind">The kind of shape: on the earth or flat.</param>
    /// <exception cref="ArgumentException">
    /// The text is not a shape, with the reason as its message; or it is to be on the earth and
    /// has a longitude outside -180 to 180 or a latitude outside -90 to 90.
    /// </exception>
    public static string Read(string text, SqlDataKind kind)
    {
        ArgumentNullException.ThrowIfNull(text);
        RequireShapeKind(kind);
        try
        {
            var whole = new ShapeTextReader(text).ReadWhole();
            if (kind is SqlDataKind.Geography)
            {
                CheckIsOnTheEarth(whole.Shape);
            }

            return Write(whole, kind);
        }
        catch (NotAShapeException refused)
        {
            throw new ArgumentException(refused.Message);
        }
    }

    /// <summary>
    /// Reads a shape from its extended well-known binary, which is what PostGIS keeps and hands
    /// over, and returns it as a shape is written.
    /// </summary>
    /// <param name="binary">The bytes.</param>
    /// <param name="kind">The kind of shape: on the earth or flat.</param>
    /// <exception cref="FormatException">The bytes are not a shape, with the reason.</exception>
    public static string FromExtendedBinary(ReadOnlySpan<byte> binary, SqlDataKind kind)
    {
        RequireShapeKind(kind);
        try
        {
            var reader = new ShapeBinaryReader(binary);
            var whole = reader.ReadWhole();
            return Write(whole, kind);
        }
        catch (NotAShapeException refused)
        {
            throw new FormatException($"The database handed over a shape that cannot be read. {refused.Message}");
        }
    }

    /// <summary>
    /// Whether a shape, as it is written, has an arc in it: a part that is a circular string,
    /// or one of the forms that can hold one.
    /// </summary>
    /// <param name="written">The shape, as <see cref="Read"/> returns it.</param>
    public static bool HoldsCurve(string written)
    {
        ArgumentNullException.ThrowIfNull(written);
        return written.Contains("CIRCULARSTRING", StringComparison.Ordinal)
            || written.Contains("COMPOUNDCURVE", StringComparison.Ordinal)
            || written.Contains("CURVEPOLYGON", StringComparison.Ordinal)
            || written.Contains("MULTICURVE", StringComparison.Ordinal)
            || written.Contains("MULTISURFACE", StringComparison.Ordinal);
    }

    /// <summary>
    /// A shape as well-known text was written before the standard gave the name of a form the
    /// words Z, M, and ZM, which is how SQL Server reads and writes it, and the number of its
    /// coordinate system beside it. What a point has is told by how many numbers it has, with
    /// NULL in the place of a height it lacks: <c>POINT (1 2 3)</c>, <c>POINT (1 2 NULL 4)</c>.
    /// </summary>
    /// <param name="written">The shape, as <see cref="Read"/> returns it.</param>
    /// <param name="kind">The kind of shape, which says what its coordinate system is when the text names none.</param>
    /// <exception cref="ArgumentException">The text is not a shape as one is written.</exception>
    public static (string Text, int Srid) ToUnworded(string written, SqlDataKind kind)
    {
        ArgumentNullException.ThrowIfNull(written);
        RequireShapeKind(kind);
        try
        {
            var whole = new ShapeTextReader(written).ReadWhole();
            var text = new StringBuilder();
            Write(text, whole.Shape, "", named: true, nullHeight: whole is { HasZ: false, HasM: true });
            return (text.ToString(), whole.Srid ?? UsualSrid(kind));
        }
        catch (NotAShapeException refused)
        {
            throw new ArgumentException(refused.Message);
        }
    }

    /// <summary>
    /// Reads a shape from well-known text without the words Z, M, and ZM, as
    /// <see cref="ToUnworded"/> describes it and SQL Server writes it, and returns it as a shape
    /// is written.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="srid">The number of the shape's coordinate system.</param>
    /// <param name="kind">The kind of shape: on the earth or flat.</param>
    /// <exception cref="FormatException">The text is not a shape, with the reason.</exception>
    public static string FromUnworded(string text, int srid, SqlDataKind kind)
    {
        ArgumentNullException.ThrowIfNull(text);
        RequireShapeKind(kind);
        try
        {
            return Write(new ShapeTextReader(text).ReadWhole() with { Srid = srid }, kind);
        }
        catch (NotAShapeException refused)
        {
            throw new FormatException($"The database handed over a shape that cannot be read. {refused.Message}");
        }
    }

    /// <summary>
    /// The names of the forms a shape, as it is written, is and is made of, each once, in the
    /// order they come: <c>GEOMETRYCOLLECTION</c>, <c>POINT</c>, <c>LINESTRING</c> for a
    /// collection of a point and a line. Not every engine has every form.
    /// </summary>
    /// <param name="written">The shape, as <see cref="Read"/> returns it.</param>
    public static IReadOnlyList<string> FormsOf(string written)
    {
        ArgumentNullException.ThrowIfNull(written);
        var forms = new List<string>();
        for (var at = 0; at < written.Length;)
        {
            if (!char.IsAsciiLetterUpper(written[at]))
            {
                at++;
                continue;
            }

            var start = at;
            while (at < written.Length && char.IsAsciiLetterUpper(written[at]))
            {
                at++;
            }

            var word = written[start..at];
            if (Forms.ContainsKey(word) && !forms.Contains(word))
            {
                forms.Add(word);
            }
        }

        return forms;
    }

    /// <summary>The coordinate system a shape of the kind has when none is said.</summary>
    private static int UsualSrid(SqlDataKind kind) => kind is SqlDataKind.Geography ? EarthSrid : 0;

    private static void RequireShapeKind(SqlDataKind kind)
    {
        if (!IsShape(kind))
        {
            throw new ArgumentException($"A {kind} value is not a shape.");
        }
    }

    /// <summary>The shapes a shape of several may be made of.</summary>
    private static bool CanHold(Form whole, Form part) => whole switch
    {
        Form.MultiPoint => part is Form.Point,
        Form.MultiLineString => part is Form.LineString,
        Form.MultiPolygon or Form.PolyhedralSurface => part is Form.Polygon,
        Form.Tin => part is Form.Triangle,
        Form.GeometryCollection => true,
        Form.CompoundCurve => part is Form.LineString or Form.CircularString,
        Form.CurvePolygon or Form.MultiCurve => part is Form.LineString or Form.CircularString or Form.CompoundCurve,
        Form.MultiSurface => part is Form.Polygon or Form.CurvePolygon,
        _ => false,
    };

    /// <summary>
    /// The form a part has when it is written without its name inside a shape of several, or
    /// null when every part is written with its name.
    /// </summary>
    private static Form? UnnamedPartOf(Form whole) => whole switch
    {
        Form.MultiPoint => Form.Point,
        Form.MultiLineString or Form.CompoundCurve or Form.CurvePolygon or Form.MultiCurve => Form.LineString,
        Form.MultiPolygon or Form.PolyhedralSurface or Form.MultiSurface => Form.Polygon,
        Form.Tin => Form.Triangle,
        _ => null,
    };

    private static bool IsMadeOfParts(Form form) =>
        form is not (Form.Point or Form.LineString or Form.CircularString or Form.Polygon or Form.Triangle);

    private static string NameOf(Form form) => form.ToString().ToUpperInvariant();

    private static void CheckIsOnTheEarth(Shape shape)
    {
        foreach (var point in shape.Points.Concat(shape.Rings.SelectMany(ring => ring)))
        {
            if (point[0] is < -180 or > 180 || point[1] is < -90 or > 90)
            {
                throw new NotAShapeException(
                    $"The point {Number(point[0])} {Number(point[1])} is not on the earth. The longitude comes first " +
                    "and is from -180 to 180, and the latitude follows and is from -90 to 90.");
            }
        }

        foreach (var part in shape.Parts)
        {
            CheckIsOnTheEarth(part);
        }
    }

    // Writing

    private static string Write(Whole whole, SqlDataKind kind)
    {
        if (kind is SqlDataKind.Geography)
        {
            TurnRings(whole.Shape);
        }

        var text = new StringBuilder();
        var usual = UsualSrid(kind);
        var srid = whole.Srid ?? usual;
        if (srid != usual)
        {
            text.Append("SRID=").Append(srid.ToString(Invariant)).Append(';');
        }

        var dimensions = (whole.HasZ, whole.HasM) switch
        {
            (true, true) => " ZM",
            (true, false) => " Z",
            (false, true) => " M",
            _ => "",
        };
        Write(text, whole.Shape, dimensions, named: true, nullHeight: false);
        return text.ToString();
    }

    /// <param name="text">What is written to.</param>
    /// <param name="shape">The shape, or the part of one.</param>
    /// <param name="dimensions">What follows the name of a form to say what a point has, with a space before it, or nothing.</param>
    /// <param name="named">Whether the shape is written with the name of its form.</param>
    /// <param name="nullHeight">Whether a point is written with NULL where its height would be, before its measure.</param>
    private static void Write(StringBuilder text, Shape shape, string dimensions, bool named, bool nullHeight)
    {
        if (named)
        {
            text.Append(NameOf(shape.Form)).Append(dimensions).Append(' ');
        }

        if (shape.IsEmpty)
        {
            text.Append("EMPTY");
            return;
        }

        text.Append('(');
        if (shape.Form is Form.Polygon or Form.Triangle)
        {
            for (var i = 0; i < shape.Rings.Count; i++)
            {
                text.Append(i > 0 ? ", (" : "(");
                WritePoints(text, shape.Rings[i], nullHeight);
                text.Append(')');
            }
        }
        else if (IsMadeOfParts(shape.Form))
        {
            var unnamed = UnnamedPartOf(shape.Form);
            for (var i = 0; i < shape.Parts.Count; i++)
            {
                if (i > 0)
                {
                    text.Append(", ");
                }

                Write(text, shape.Parts[i], dimensions, named: shape.Parts[i].Form != unnamed, nullHeight);
            }
        }
        else
        {
            WritePoints(text, shape.Points, nullHeight);
        }

        text.Append(')');
    }

    private static void WritePoints(StringBuilder text, List<double[]> points, bool nullHeight)
    {
        for (var i = 0; i < points.Count; i++)
        {
            if (i > 0)
            {
                text.Append(", ");
            }

            for (var c = 0; c < points[i].Length; c++)
            {
                text.Append(c > 0 ? " " : "").Append(nullHeight && c == 2 ? "NULL " : "").Append(Number(points[i][c]));
            }
        }
    }

    // The rings of an area on the earth

    /// <summary>
    /// Turns the rings of every area of a shape on the earth the way they are written: the
    /// outer ring anticlockwise and the holes clockwise.
    /// </summary>
    private static void TurnRings(Shape shape)
    {
        if (shape.Form is Form.Polygon or Form.Triangle)
        {
            for (var i = 0; i < shape.Rings.Count; i++)
            {
                if (IsAnticlockwise(shape.Rings[i]) is { } anticlockwise && anticlockwise != (i == 0))
                {
                    shape.Rings[i].Reverse();
                }
            }
        }
        else if (shape.Form is Form.CurvePolygon)
        {
            // Each ring is a line, an arc, or several of them end to end.
            for (var i = 0; i < shape.Parts.Count; i++)
            {
                var ring = shape.Parts[i];
                var points = ring.Parts.Count > 0 ? ring.Parts.SelectMany(part => part.Points).ToList() : ring.Points;
                if (IsAnticlockwise(points) is { } anticlockwise && anticlockwise != (i == 0))
                {
                    ring.Points.Reverse();
                    ring.Parts.Reverse();
                    ring.Parts.ForEach(part => part.Points.Reverse());
                }
            }
        }
        else
        {
            shape.Parts.ForEach(TurnRings);
        }
    }

    /// <summary>
    /// Whether a ring on the earth runs anticlockwise around the smaller of its two sides, as
    /// seen from above, or null when it has no side: too few points, or all of them on one line.
    /// </summary>
    /// <remarks>
    /// Worked out with each point as a direction from the centre of the earth, which knows
    /// nothing of where the poles are or where the longitudes start over. The cross products
    /// of each point with the next add up to a direction that the ring runs anticlockwise
    /// around, and the points themselves add up to where the ring is.
    /// </remarks>
    private static bool? IsAnticlockwise(List<double[]> ring)
    {
        if (ring.Count < 4)
        {
            return null;
        }

        var directions = ring
            .Select(point =>
            {
                var (longitude, latitude) = (point[0] * Math.PI / 180, point[1] * Math.PI / 180);
                return (
                    X: Math.Cos(latitude) * Math.Cos(longitude),
                    Y: Math.Cos(latitude) * Math.Sin(longitude),
                    Z: Math.Sin(latitude));
            })
            .ToList();
        double aroundX = 0, aroundY = 0, aroundZ = 0, whereX = 0, whereY = 0, whereZ = 0;
        for (var i = 0; i < directions.Count - 1; i++)
        {
            var (a, b) = (directions[i], directions[i + 1]);
            aroundX += (a.Y * b.Z) - (a.Z * b.Y);
            aroundY += (a.Z * b.X) - (a.X * b.Z);
            aroundZ += (a.X * b.Y) - (a.Y * b.X);
            whereX += a.X;
            whereY += a.Y;
            whereZ += a.Z;
        }

        var side = (aroundX * whereX) + (aroundY * whereY) + (aroundZ * whereZ);
        return Math.Abs(side) < 1e-18 ? null : side > 0;
    }

    /// <summary>
    /// A number as it is written in a shape: with the fewest digits that give the same number
    /// back, and never as a power of ten.
    /// </summary>
    private static string Number(double value)
    {
        if (value == 0)
        {
            return "0";
        }

        var text = value.ToString("R", Invariant);
        var power = text.IndexOf('E');
        if (power < 0)
        {
            return text;
        }

        // The digits are kept and the point is moved by the power of ten.
        var negative = text[0] == '-';
        var mantissa = text[(negative ? 1 : 0)..power];
        var point = mantissa.IndexOf('.');
        var digits = mantissa.Replace(".", "", StringComparison.Ordinal);
        var pointAt = (point < 0 ? mantissa.Length : point) + int.Parse(text[(power + 1)..], Invariant);
        var written = pointAt <= 0
            ? $"0.{new string('0', -pointAt)}{digits}"
            : pointAt >= digits.Length
                ? digits + new string('0', pointAt - digits.Length)
                : $"{digits[..pointAt]}.{digits[pointAt..]}";
        return negative ? $"-{written}" : written;
    }

    // Reading text

    private sealed class ShapeTextReader(string text)
    {
        private int _at;

        // Whether the points have a height and a measure, once the text has said so.
        private bool? _hasZ;
        private bool? _hasM;

        public Whole ReadWhole()
        {
            int? srid = null;
            SkipSpaces();
            if (text.AsSpan(_at).StartsWith("SRID", StringComparison.OrdinalIgnoreCase))
            {
                _at += 4;
                Expect('=', "an equals sign after SRID");
                SkipSpaces();
                var start = _at;
                while (_at < text.Length && char.IsAsciiDigit(text[_at]))
                {
                    _at++;
                }

                if (!int.TryParse(text.AsSpan(start, _at - start), NumberStyles.None, Invariant, out var number))
                {
                    throw new NotAShapeException("SRID= is followed by the number of a coordinate system, such as SRID=4326;.");
                }

                srid = number;
                Expect(';', "a semicolon after the coordinate system");
            }

            var shape = ReadNamed(null);
            SkipSpaces();
            if (_at < text.Length)
            {
                throw new NotAShapeException($"There is text after the end of the shape, from character {_at + 1}.");
            }

            return new Whole(shape, _hasZ ?? false, _hasM ?? false, srid);
        }

        /// <summary>Reads a shape that starts with the name of its form.</summary>
        /// <param name="inside">The form of the shape this one is a part of, or null for the whole shape.</param>
        private Shape ReadNamed(Form? inside)
        {
            var word = ReadWord();
            if (word.Length == 0)
            {
                throw new NotAShapeException(
                    $"The name of a form is expected at character {_at + 1}, such as POINT, LINESTRING, or POLYGON.");
            }

            // The letters that say what a point has can follow the name without a space.
            var dimensions = "";
            if (!Forms.TryGetValue(word, out var form))
            {
                foreach (var suffix in new[] { "ZM", "Z", "M" })
                {
                    if (word.EndsWith(suffix, StringComparison.Ordinal) && Forms.TryGetValue(word[..^suffix.Length], out form))
                    {
                        dimensions = suffix;
                        break;
                    }
                }

                if (dimensions.Length == 0)
                {
                    throw new NotAShapeException(
                        $"'{word}' is not the name of a form. The forms are {string.Join(", ", Forms.Keys)}.");
                }
            }

            if (inside is { } whole && !CanHold(whole, form))
            {
                throw new NotAShapeException($"A {NameOf(whole)} cannot have a {NameOf(form)} as a part.");
            }

            if (dimensions.Length == 0)
            {
                var before = _at;
                var next = ReadWord();
                if (next is "Z" or "M" or "ZM")
                {
                    dimensions = next;
                }
                else
                {
                    _at = before;
                }
            }

            if (dimensions.Length > 0)
            {
                Has(dimensions.Contains('Z'), dimensions.Contains('M'));
            }

            return ReadBody(form);
        }

        /// <summary>Reads what follows the name of a form: EMPTY, or its points, rings, or parts in brackets.</summary>
        private Shape ReadBody(Form form)
        {
            var shape = new Shape(form, [], [], []);
            var before = _at;
            if (ReadWord() == "EMPTY")
            {
                return shape;
            }

            _at = before;
            Expect('(', $"an opening bracket or EMPTY after {NameOf(form)}");
            if (form is Form.Point)
            {
                shape.Points.Add(ReadPoint());
            }
            else if (form is Form.LineString or Form.CircularString)
            {
                ReadPoints(shape.Points);
            }
            else if (form is Form.Polygon or Form.Triangle)
            {
                do
                {
                    Expect('(', "an opening bracket before the points of a ring");
                    var ring = new List<double[]>();
                    ReadPoints(ring);
                    Expect(')', "a closing bracket after the points of a ring");
                    shape.Rings.Add(ring);
                }
                while (TakeComma());
            }
            else
            {
                var unnamed = UnnamedPartOf(form);
                do
                {
                    SkipSpaces();
                    var named = _at < text.Length && char.IsAsciiLetter(text[_at]);
                    if (named && unnamed is not null && PeekWord() == "EMPTY")
                    {
                        // A part with nothing in it, written without its name.
                        ReadWord();
                        shape.Parts.Add(new Shape(unnamed.Value, [], [], []));
                    }
                    else if (named)
                    {
                        shape.Parts.Add(ReadNamed(form));
                    }
                    else if (unnamed is { } part)
                    {
                        shape.Parts.Add(form is Form.MultiPoint && !NextIs('(') ? BarePoint() : ReadBody(part));
                    }
                    else
                    {
                        throw new NotAShapeException(
                            $"Each part of a {NameOf(form)} starts with the name of its form, and the part at character " +
                            $"{_at + 1} does not.");
                    }
                }
                while (TakeComma());
            }

            Expect(')', $"a closing bracket at the end of the {NameOf(form)}");
            return shape;
        }

        /// <summary>A point of a multipoint that is written without brackets of its own, as older text does.</summary>
        private Shape BarePoint() => new(Form.Point, [ReadPoint()], [], []);

        private void ReadPoints(List<double[]> points)
        {
            do
            {
                points.Add(ReadPoint());
            }
            while (TakeComma());
        }

        private double[] ReadPoint()
        {
            var numbers = new List<double>(4);

            // Where NULL stands in the place of a number, as it does for a height or a measure
            // a point lacks in text that does not say what its points have in words.
            var missing = new List<int>(2);
            while (true)
            {
                SkipSpaces();
                var start = _at;
                if (PeekWord() == "NULL")
                {
                    ReadWord();
                    missing.Add(numbers.Count + missing.Count);
                    continue;
                }

                while (_at < text.Length && (char.IsAsciiDigit(text[_at]) || text[_at] is '+' or '-' or '.' or 'e' or 'E'))
                {
                    _at++;
                }

                if (_at == start)
                {
                    break;
                }

                if (!double.TryParse(text.AsSpan(start, _at - start), NumberStyles.Float, Invariant, out var number)
                    || !double.IsFinite(number))
                {
                    throw new NotAShapeException(
                        $"'{text[start.._at]}' is not a number. A number is written with a point before its decimals, like 12.5.");
                }

                numbers.Add(number);
            }

            if (missing.Count > 0)
            {
                // Only the third and the fourth of four can be missing, and what is there says what the point has.
                var places = numbers.Count + missing.Count;
                if (numbers.Count < 2 || places > 4 || missing.Any(place => place < 2))
                {
                    throw new NotAShapeException(
                        $"The point at character {_at + 1} has NULL where a point has a number. Only a height or a " +
                        "measure can be left out so, after an x and a y.");
                }

                Has(places >= 3 && !missing.Contains(2), places == 4 && !missing.Contains(3));
                return [.. numbers];
            }

            if (numbers.Count is < 2 or > 4)
            {
                throw new NotAShapeException(
                    $"The point at character {_at + 1} has {numbers.Count} " +
                    $"{(numbers.Count == 1 ? "number" : "numbers")}. A point has an x and a y, with a space between them, " +
                    "and after them a height, a measure, or both.");
            }

            // Text that does not say what its points have says it by how many numbers a point has.
            if (_hasZ is null)
            {
                Has(numbers.Count >= 3, numbers.Count == 4);
            }

            var expected = 2 + (_hasZ == true ? 1 : 0) + (_hasM == true ? 1 : 0);
            if (numbers.Count != expected)
            {
                throw new NotAShapeException(
                    $"The point at character {_at + 1} has {numbers.Count} numbers where the shape's other points, or " +
                    $"what follows the name of its form, say {expected}.");
            }

            return [.. numbers];
        }

        private void Has(bool z, bool m)
        {
            if (_hasZ is { } hasZ && _hasM is { } hasM && (hasZ != z || hasM != m))
            {
                throw new NotAShapeException(
                    "The parts of the shape do not agree on whether a point has a height and a measure.");
            }

            _hasZ = z;
            _hasM = m;
        }

        private void SkipSpaces()
        {
            while (_at < text.Length && char.IsWhiteSpace(text[_at]))
            {
                _at++;
            }
        }

        /// <summary>The letters from here on, in capitals, or nothing when what is here is not a letter.</summary>
        private string ReadWord()
        {
            SkipSpaces();
            var start = _at;
            while (_at < text.Length && char.IsAsciiLetter(text[_at]))
            {
                _at++;
            }

            return text[start.._at].ToUpperInvariant();
        }

        private string PeekWord()
        {
            var before = _at;
            var word = ReadWord();
            _at = before;
            return word;
        }

        private bool NextIs(char character)
        {
            SkipSpaces();
            return _at < text.Length && text[_at] == character;
        }

        private bool TakeComma()
        {
            if (!NextIs(','))
            {
                return false;
            }

            _at++;
            return true;
        }

        private void Expect(char character, string what)
        {
            if (!NextIs(character))
            {
                throw new NotAShapeException(
                    _at < text.Length
                        ? $"There is '{text[_at]}' at character {_at + 1} where {what} is expected."
                        : $"The text ends where {what} is expected.");
            }

            _at++;
        }
    }

    // Reading the extended well-known binary

    private ref struct ShapeBinaryReader(ReadOnlySpan<byte> bytes)
    {
        private readonly ReadOnlySpan<byte> _bytes = bytes;
        private int _at;
        private bool? _hasZ;
        private bool? _hasM;
        private int? _srid;

        public Whole ReadWhole()
        {
            var shape = ReadShape(null);
            if (_at != _bytes.Length)
            {
                throw new NotAShapeException("There are bytes after the end of the shape.");
            }

            return new Whole(shape, _hasZ ?? false, _hasM ?? false, _srid);
        }

        private Shape ReadShape(Form? inside)
        {
            var order = Take(1)[0];
            if (order > 1)
            {
                throw new NotAShapeException("It does not start as well-known binary does.");
            }

            var littleEndian = order == 1;
            var type = UInt32(littleEndian);

            // PostGIS says what a point has in the highest bits of the form's number, and the
            // standard says it in the thousands.
            var hasZ = (type & 0x80000000) != 0;
            var hasM = (type & 0x40000000) != 0;
            var hasSrid = (type & 0x20000000) != 0;
            var number = type & 0x1FFFFFFF;
            if (number >= 1000)
            {
                hasZ |= number / 1000 is 1 or 3;
                hasM |= number / 1000 is 2 or 3;
                number %= 1000;
            }

            if (!Enum.IsDefined((Form)number))
            {
                throw new NotAShapeException($"It has a form that AbcDw does not know, number {number}.");
            }

            var form = (Form)number;
            if (hasSrid)
            {
                var srid = (int)UInt32(littleEndian);
                _srid ??= srid;
            }

            if (inside is { } whole && !CanHold(whole, form))
            {
                throw new NotAShapeException($"A {NameOf(whole)} has a {NameOf(form)} as a part, which it cannot.");
            }

            if (_hasZ is { } z && _hasM is { } m && (z != hasZ || m != hasM))
            {
                throw new NotAShapeException("Its parts do not agree on whether a point has a height and a measure.");
            }

            _hasZ = hasZ;
            _hasM = hasM;
            var size = 2 + (hasZ ? 1 : 0) + (hasM ? 1 : 0);

            var shape = new Shape(form, [], [], []);
            if (form is Form.Point)
            {
                // A point with nothing in it is kept as one whose numbers are not numbers.
                var point = Point(size, littleEndian);
                if (!double.IsNaN(point[0]))
                {
                    shape.Points.Add(point);
                }
            }
            else if (form is Form.LineString or Form.CircularString)
            {
                Points(shape.Points, size, littleEndian);
            }
            else if (form is Form.Polygon or Form.Triangle)
            {
                for (var rings = Count(littleEndian, 4); rings > 0; rings--)
                {
                    var ring = new List<double[]>();
                    Points(ring, size, littleEndian);
                    shape.Rings.Add(ring);
                }
            }
            else
            {
                for (var parts = Count(littleEndian, 5); parts > 0; parts--)
                {
                    shape.Parts.Add(ReadShape(form));
                }
            }

            return shape;
        }

        private void Points(List<double[]> points, int size, bool littleEndian)
        {
            for (var count = Count(littleEndian, size * 8); count > 0; count--)
            {
                points.Add(Point(size, littleEndian));
            }
        }

        private double[] Point(int size, bool littleEndian)
        {
            var point = new double[size];
            for (var i = 0; i < size; i++)
            {
                var bytes = Take(8);
                point[i] = littleEndian
                    ? BinaryPrimitives.ReadDoubleLittleEndian(bytes)
                    : BinaryPrimitives.ReadDoubleBigEndian(bytes);
            }

            return point;
        }

        /// <summary>How many of something follow, each of which takes at least the given number of bytes.</summary>
        private int Count(bool littleEndian, int bytesEach)
        {
            var count = UInt32(littleEndian);
            if (count > (uint)((_bytes.Length - _at) / bytesEach))
            {
                throw new NotAShapeException("It ends before the shape does.");
            }

            return (int)count;
        }

        private uint UInt32(bool littleEndian)
        {
            var bytes = Take(4);
            return littleEndian
                ? BinaryPrimitives.ReadUInt32LittleEndian(bytes)
                : BinaryPrimitives.ReadUInt32BigEndian(bytes);
        }

        private ReadOnlySpan<byte> Take(int count)
        {
            if (_bytes.Length - _at < count)
            {
                throw new NotAShapeException("It ends before the shape does.");
            }

            var taken = _bytes.Slice(_at, count);
            _at += count;
            return taken;
        }
    }
}
