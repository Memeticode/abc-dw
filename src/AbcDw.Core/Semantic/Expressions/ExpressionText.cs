using System.Text;
using System.Text.RegularExpressions;

namespace AbcDw.Semantic;

/// <summary>
/// An expression as a line of text a person reads and types, such as
/// <c>greater-than(sum(amount), 1000)</c>.
/// </summary>
/// <remarks>
/// <para>
/// A function is written as its ID with what it is applied to in brackets, separated by
/// commas: <c>sum(amount)</c>, <c>count()</c>. A field is written as the way to it, with a dot
/// between the steps: <c>status</c>, <c>customer.country</c>. A value is written as
/// <see cref="ValueText"/> writes it, and a text between double quotes: <c>"open"</c>,
/// <c>42</c>, <c>1234.5</c>, <c>true</c>, <c>2026-03-01</c>, <c>2026-03-01T14:30:00</c>.
/// Inside a text, a double quote and a backslash each have a backslash before them.
/// </para>
/// <para>
/// There are no signs between values: an ID may hold a hyphen, so <c>a-b</c> is one field and
/// never a subtraction. Whatever is said is said by a function.
/// </para>
/// <para>
/// Reading tells only that the text is an expression. Whether its fields exist and its
/// functions take what they are given is told against a model by
/// <see cref="SemanticModel.ResultOf"/>.
/// </para>
/// </remarks>
public static class ExpressionText
{
    private static readonly Regex Id = new(DefinitionRules.IdPattern, RegexOptions.CultureInvariant);

    /// <summary>Writes an expression as text.</summary>
    /// <exception cref="ArgumentException">
    /// A piece cannot be written: a field with no steps, a step or a function that is no ID,
    /// or a value that does not read as one of its kind.
    /// </exception>
    public static string Write(Expression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var text = new StringBuilder();
        Write(expression, text);
        return text.ToString();
    }

    private static void Write(Expression expression, StringBuilder text)
    {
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

                text.Append(function.Function).Append('(');
                for (var index = 0; index < function.Arguments.Count; index++)
                {
                    if (index > 0)
                    {
                        text.Append(", ");
                    }

                    Write(function.Arguments[index], text);
                }

                text.Append(')');
                break;
        }
    }

    /// <summary>Reads an expression from text.</summary>
    /// <exception cref="ArgumentException">The text is not an expression. The message says where it stops being one.</exception>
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

    private static ArgumentException Refusal(string text, int at, string why) =>
        new($"'{text}' is not an expression. {why} (At character {at + 1}.)");

    private static void SkipSpace(string text, ref int at)
    {
        while (at < text.Length && char.IsWhiteSpace(text[at]))
        {
            at++;
        }
    }

    private static Expression ReadPiece(string text, ref int at)
    {
        SkipSpace(text, ref at);
        if (at == text.Length)
        {
            throw Refusal(text, at, "A field, a value or a function is missing at the end.");
        }

        if (text[at] == '"')
        {
            return ReadText(text, ref at);
        }

        var start = at;
        while (at < text.Length && (char.IsAsciiLetterOrDigit(text[at]) || text[at] is '_' or '-' or '.' or ':' or '+'))
        {
            at++;
        }

        var word = text[start..at];
        if (word.Length == 0)
        {
            throw Refusal(text, start, $"A field, a value or a function is expected where '{text[start]}' is.");
        }

        var after = at;
        SkipSpace(text, ref after);
        if (after < text.Length && text[after] == '(')
        {
            if (!IsId(word))
            {
                throw Refusal(text, start, $"'{word}' cannot be the ID of a function.");
            }

            at = after + 1;
            return new FunctionExpression { Function = word, Arguments = ReadArguments(text, ref at) };
        }

        if (IsBoolean(word))
        {
            return new ValueExpression { Kind = ValueKind.Boolean, Text = word };
        }

        if (char.IsAsciiDigit(word[0]) || word[0] is '-' or '+' or '.')
        {
            foreach (var kind in new[] { ValueKind.Integer, ValueKind.Number, ValueKind.Date, ValueKind.DateTime })
            {
                if (ValueText.Reads(kind, word))
                {
                    return new ValueExpression { Kind = kind, Text = word };
                }
            }

            throw Refusal(
                text, start,
                $"'{word}' is no value. Write {ValueText.WritingOf(ValueKind.Integer)}, {ValueText.WritingOf(ValueKind.Number)}, " +
                $"{ValueText.WritingOf(ValueKind.Date)}, or {ValueText.WritingOf(ValueKind.DateTime)}, and a text between double quotes.");
        }

        var path = word.Split('.');
        if (path.FirstOrDefault(step => !IsId(step)) is { } other)
        {
            throw Refusal(
                text, start,
                other.Length == 0
                    ? $"'{word}' is no way to a field: a step is missing beside a dot."
                    : $"'{other}' cannot be the ID of a field. A text is written between double quotes.");
        }

        return new FieldExpression { Path = path };
    }

    /// <summary>What a function is applied to, from after its opening bracket to after its closing one.</summary>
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
                    return new ValueExpression { Kind = ValueKind.Text, Text = value.ToString() };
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
