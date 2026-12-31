using System.Text;
using System.Text.RegularExpressions;

namespace AbcDw.Semantic;

/// <summary>
/// An expression as a line of text a person reads and types, such as
/// <c>greater-than(members().sum(amount), 1000)</c>.
/// </summary>
/// <remarks>
/// <para>
/// A function is written as its ID with what it is applied to in brackets, separated by
/// commas: <c>divide(total-amount, order-count)</c>. A field is written as the way to it, with
/// a dot between the steps: <c>status</c>, <c>customer.country</c>. A value is written as
/// <see cref="ValueText"/> writes it, and a text between double quotes: <c>"open"</c>,
/// <c>42</c>, <c>1234.5</c>, <c>true</c>, <c>2026-03-01</c>, <c>2026-03-01T14:30:00</c>.
/// Inside a text, a double quote and a backslash each have a backslash before them.
/// </para>
/// <para>
/// The members a population says something of are written <c>members()</c>. What is done
/// with many entities is written after what gives them, with a dot, and with what it takes in
/// brackets: <c>members().count()</c>, <c>orders.where(is-open).sum(amount)</c>. Something
/// their population says of all its members is written after them the same way, without
/// brackets: <c>members().open-orders.total-amount</c>. So a name with brackets after a dot
/// is an operation, and a name without is a field. A line may break before a dot.
/// </para>
/// <para>
/// There are no signs between values: an ID may hold a hyphen, so <c>a-b</c> is one field and
/// never a subtraction. Whatever is said is said by a function or an operation.
/// </para>
/// <para>
/// Reading tells only that the text is an expression. Whether its fields exist and its
/// functions and operations take what they are given is told against a model by
/// <see cref="SemanticModel.ResultOf"/>.
/// </para>
/// </remarks>
public static class ExpressionText
{
    /// <summary>What the members a population says something of are written as, before their brackets.</summary>
    private const string Members = "members";

    private static readonly Regex Id = new(DefinitionRules.IdPattern, RegexOptions.CultureInvariant);

    /// <summary>Writes an expression as text.</summary>
    /// <exception cref="ArgumentException">
    /// A piece cannot be written: a field with no steps, a step, a function, or an operation
    /// that is no ID, a value that does not read as one of its kind, or a field that is read
    /// off another field.
    /// </exception>
    public static string Write(Expression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var text = new StringBuilder();
        Write(expression, text, places: null);
        return text.ToString();
    }

    /// <summary>
    /// Where a piece of an expression stands in the line of text the expression is written
    /// as: where it was read, for an expression that was read from text, and where
    /// <see cref="Write"/> puts it otherwise.
    /// </summary>
    /// <param name="whole">The expression.</param>
    /// <param name="piece">One of its pieces, or the expression itself.</param>
    /// <returns>
    /// The place of the piece. For an operation it is from its name to its closing bracket,
    /// and for a field that is read off many entities it is the way after the dot: what
    /// stands before either is a piece of its own. Null when the expression cannot be
    /// written, or does not hold the piece.
    /// </returns>
    public static ExpressionSpan? Locate(Expression whole, Expression piece)
    {
        ArgumentNullException.ThrowIfNull(whole);
        ArgumentNullException.ThrowIfNull(piece);
        if (whole.At is not null)
        {
            return piece.At;
        }

        var places = new Dictionary<Expression, ExpressionSpan>(ReferenceEqualityComparer.Instance);
        try
        {
            Write(whole, new StringBuilder(), places);
        }
        catch (ArgumentException)
        {
            return null;
        }

        return places.TryGetValue(piece, out var found) ? found : null;
    }

    private static void Write(Expression expression, StringBuilder text, Dictionary<Expression, ExpressionSpan>? places)
    {
        var start = text.Length;
        switch (expression)
        {
            case FieldExpression field:
                if (field.Path.Count == 0)
                {
                    throw new ArgumentException("A field of an expression names no field.");
                }

                foreach (var step in field.Path)
                {
                    if (!IsId(step) || IsBoolean(step))
                    {
                        throw new ArgumentException($"'{step}' cannot be written as a field of an expression.");
                    }
                }

                if (field.Receiver is { } many)
                {
                    if (many is FieldExpression)
                    {
                        throw new ArgumentException(
                            "A field that is read off another field cannot be written: a way of fields is one field, with every step in its path.");
                    }

                    Write(many, text, places);
                    text.Append('.');
                    start = text.Length;
                }

                text.AppendJoin('.', field.Path);
                break;
            case ValueExpression value:
                if (value.Kind is ValueKind.JSON || !ValueText.Reads(value.Kind, value.Text))
                {
                    throw new ArgumentException(
                        $"'{value.Text}' cannot be written as a value of kind {value.Kind} in an expression.");
                }

                if (value.Kind is ValueKind.Text)
                {
                    text.Append('"').Append(value.Text.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
                }
                else if (value.Kind is ValueKind.Number && !value.Text.Contains('.'))
                {
                    // Without a fraction it would read back as an integer.
                    text.Append(value.Text).Append(".0");
                }
                else
                {
                    text.Append(value.Text);
                }

                break;
            case FunctionExpression function:
                if (!IsId(function.Function))
                {
                    throw new ArgumentException($"'{function.Function}' cannot be written as a function of an expression.");
                }

                text.Append(function.Function);
                WriteArguments(function.Arguments, text, places);
                break;
            case MembersExpression:
                text.Append(Members).Append("()");
                break;
            case OperationExpression operation:
                if (!IsId(operation.Operation))
                {
                    throw new ArgumentException($"'{operation.Operation}' cannot be written as an operation of an expression.");
                }

                Write(operation.Receiver, text, places);
                text.Append('.');
                start = text.Length;
                text.Append(operation.Operation);
                WriteArguments(operation.Arguments, text, places);
                break;
        }

        places?.TryAdd(expression, new(start, text.Length - start));
    }

    private static void WriteArguments(IReadOnlyList<Expression> arguments, StringBuilder text, Dictionary<Expression, ExpressionSpan>? places)
    {
        text.Append('(');
        for (var index = 0; index < arguments.Count; index++)
        {
            if (index > 0)
            {
                text.Append(", ");
            }

            Write(arguments[index], text, places);
        }

        text.Append(')');
    }

    /// <summary>Reads an expression from text. Every piece says where in the text it was read.</summary>
    /// <exception cref="ExpressionException">The text is not an expression. The message says where it stops being one.</exception>
    public static Expression Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var at = 0;
        var expression = ReadPiece(text, ref at);
        SkipSpace(text, ref at);
        return at == text.Length
            ? expression
            : throw Refusal(text, at, "The expression ends before that, and more follows.");
    }

    private static bool IsId(string text) => text.Length is > 0 and <= DefinitionRules.MaxIdLength && Id.IsMatch(text);

    private static bool IsBoolean(string text) => text is "true" or "false";

    private static ExpressionException Refusal(string text, int at, string why) =>
        new(new(ExpressionDiagnosticCode.NotAnExpression, $"'{text}' is not an expression. {why} (At character {at + 1}.)", at, 0));

    private static void SkipSpace(string text, ref int at)
    {
        while (at < text.Length && char.IsWhiteSpace(text[at]))
        {
            at++;
        }
    }

    /// <summary>The run of characters a field, a value, a function, or an operation is written with, from a place on. Dots are part of it.</summary>
    private static string ReadWord(string text, ref int at)
    {
        var start = at;
        while (at < text.Length && (char.IsAsciiLetterOrDigit(text[at]) || text[at] is '_' or '-' or '.' or ':' or '+'))
        {
            at++;
        }

        return text[start..at];
    }

    /// <summary>Whether an opening bracket follows a place, with or without space before it, and where.</summary>
    private static bool IsCalled(string text, int at, out int bracket)
    {
        SkipSpace(text, ref at);
        bracket = at;
        return at < text.Length && text[at] == '(';
    }

    private static Expression ReadPiece(string text, ref int at)
    {
        SkipSpace(text, ref at);
        if (at == text.Length)
        {
            throw Refusal(text, at, "A field, a value or a function is missing at the end.");
        }

        Expression piece;
        if (text[at] == '"')
        {
            piece = ReadText(text, ref at);
        }
        else
        {
            var start = at;
            var word = ReadWord(text, ref at);
            if (word.Length == 0)
            {
                throw Refusal(text, start, $"A field, a value or a function is expected where '{text[start]}' is.");
            }

            piece = IsCalled(text, at, out var bracket) ? ReadCall(text, word, start, before: null, bracket, ref at) : Named(text, word, start);
        }

        // What follows with a dot goes on from what was read: something the population of the entities it gives says of
        // all its members, or an operation on them. A line may break before the dot.
        while (true)
        {
            var dot = at;
            SkipSpace(text, ref dot);
            if (dot == text.Length || text[dot] != '.')
            {
                return piece;
            }

            var start = dot + 1;
            at = start;
            var word = ReadWord(text, ref at);
            if (word.Length == 0)
            {
                throw Refusal(text, start, "A field or an operation is missing after the dot.");
            }

            piece = IsCalled(text, at, out var bracket)
                ? ReadCall(text, word, start, piece, bracket, ref at)
                : After(piece, PathOf(text, word, start), start, word.Length);
        }
    }

    /// <summary>
    /// A word that an opening bracket follows: a function, the members at hand, or, where a
    /// dot is in the word or something stands before it, an operation on what stands before
    /// its last dot.
    /// </summary>
    /// <param name="before">What the word was written after, with a dot between, or null when it starts a piece.</param>
    /// <param name="bracket">Where the opening bracket is.</param>
    private static Expression ReadCall(string text, string word, int start, Expression? before, int bracket, ref int at)
    {
        var dot = word.LastIndexOf('.');
        if (before is null && dot < 0)
        {
            if (!IsId(word))
            {
                throw Refusal(text, start, $"'{word}' cannot be the ID of a function.");
            }

            at = bracket + 1;
            var applied = ReadArguments(text, ref at);
            if (word != Members)
            {
                return new FunctionExpression { Function = word, Arguments = applied, At = new(start, at - start) };
            }

            return applied.Count == 0
                ? new MembersExpression { At = new(start, at - start) }
                : throw Refusal(text, start, "The members at hand are written members(), with nothing between the brackets.");
        }

        // An operation: the last step is its name, and what stands before it gives the entities it is done with.
        var name = word[(dot + 1)..];
        var nameAt = start + dot + 1;
        if (dot == 0)
        {
            throw Refusal(
                text, start,
                before is null
                    ? "What gives many entities is missing before the dot, such as members() or a field that leads to many."
                    : "A step is missing between two dots.");
        }

        if (dot > 0)
        {
            before = before is null
                ? Named(text, word[..dot], start)
                : After(before, PathOf(text, word[..dot], start), start, dot);
        }

        if (name.Length == 0)
        {
            throw Refusal(text, nameAt, "The name of an operation is missing between the dot and the bracket.");
        }

        if (!IsId(name))
        {
            throw Refusal(text, nameAt, $"'{name}' cannot be the ID of an operation.");
        }

        at = bracket + 1;
        var taken = ReadArguments(text, ref at);
        return new OperationExpression { Operation = name, Receiver = before!, Arguments = taken, At = new(nameAt, at - nameAt) };
    }

    /// <summary>
    /// A way of fields after something else: one more stretch of the same way where that is a
    /// field, so that a way is one field however it was spaced, and a field that is read off
    /// what an operation, the members at hand, or anything else gives otherwise.
    /// </summary>
    private static FieldExpression After(Expression before, IReadOnlyList<string> path, int start, int length) =>
        before is FieldExpression field
            ? new()
            {
                Receiver = field.Receiver,
                Path = [.. field.Path, .. path],
                At = field.At is { } first ? new(first.Start, start + length - first.Start) : null,
            }
            : new() { Receiver = before, Path = path, At = new(start, length) };

    /// <summary>What a word that no bracket follows is: true or false, a value, or the way to a field.</summary>
    private static Expression Named(string text, string word, int start)
    {
        var at = new ExpressionSpan(start, word.Length);
        if (IsBoolean(word))
        {
            return new ValueExpression { Kind = ValueKind.Boolean, Text = word, At = at };
        }

        if (char.IsAsciiDigit(word[0]) || word[0] is '-' or '+' or '.')
        {
            foreach (var kind in new[] { ValueKind.Integer, ValueKind.Number, ValueKind.Date, ValueKind.DateTime })
            {
                if (ValueText.Reads(kind, word))
                {
                    return new ValueExpression { Kind = kind, Text = word, At = at };
                }
            }

            throw Refusal(
                text, start,
                $"'{word}' is no value. Write {ValueText.WritingOf(ValueKind.Integer)}, {ValueText.WritingOf(ValueKind.Number)}, " +
                $"{ValueText.WritingOf(ValueKind.Date)}, or {ValueText.WritingOf(ValueKind.DateTime)}, and a text between double quotes.");
        }

        return new FieldExpression { Path = PathOf(text, word, start), At = at };
    }

    /// <summary>The steps of a way of fields, as a word with dots between them says it.</summary>
    private static string[] PathOf(string text, string word, int start)
    {
        var path = word.Split('.');
        if (path.FirstOrDefault(step => !IsId(step)) is { } other)
        {
            throw Refusal(
                text, start,
                other.Length == 0
                    ? $"'{word}' is no way to a field: a step is missing beside a dot."
                    : $"'{other}' cannot be the ID of a field. A text is written between double quotes.");
        }

        return path;
    }

    /// <summary>What a function or an operation takes, from after its opening bracket to after its closing one.</summary>
    private static IReadOnlyList<Expression> ReadArguments(string text, ref int at)
    {
        var arguments = new List<Expression>();
        SkipSpace(text, ref at);
        if (at < text.Length && text[at] == ')')
        {
            at++;
            return arguments;
        }

        while (true)
        {
            arguments.Add(ReadPiece(text, ref at));
            SkipSpace(text, ref at);
            if (at == text.Length)
            {
                throw Refusal(text, at, "A closing bracket is missing at the end.");
            }

            if (text[at] == ')')
            {
                at++;
                return arguments;
            }

            if (text[at] != ',')
            {
                throw Refusal(text, at, $"A comma or a closing bracket is expected where '{text[at]}' is.");
            }

            at++;
        }
    }

    private static ValueExpression ReadText(string text, ref int at)
    {
        var start = at;
        var value = new StringBuilder();
        for (at++; at < text.Length; at++)
        {
            switch (text[at])
            {
                case '"':
                    at++;
                    return new ValueExpression { Kind = ValueKind.Text, Text = value.ToString(), At = new(start, at - start) };
                case '\\' when at + 1 < text.Length && text[at + 1] is '"' or '\\':
                    value.Append(text[++at]);
                    break;
                case '\\':
                    throw Refusal(text, at, "Inside a text a backslash stands before a double quote or another backslash, and nothing else.");
                default:
                    value.Append(text[at]);
                    break;
            }
        }

        throw Refusal(text, start, "The text that starts there has no closing double quote.");
    }
}
