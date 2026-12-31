namespace AbcDw.Semantic;

/// <summary>
/// Why an expression is refused, where in its line of text, and what to write there instead
/// when that can be told.
/// </summary>
/// <param name="Code">What kind of thing is wrong: one of <see cref="ExpressionDiagnosticCode"/>, which stays the same whatever the message comes to say.</param>
/// <param name="Message">Why, and what to do about it, in a sentence or two that end with the place.</param>
/// <param name="At">
/// The place of the first character it is about, counted from nothing, in the text the
/// expression was read from, or in the text <see cref="ExpressionText.Write"/> gives for an
/// expression that was not read from text. Null when no place can be told.
/// </param>
/// <param name="Length">How many characters it is about, from <paramref name="At"/> on. Null when no place can be told.</param>
/// <param name="Suggestion">What to write in place of those characters, when one thing would put it right. Null otherwise.</param>
/// <param name="Reference">What of the semantic layer carries the expression, in its own terms, such as <c>field 'open-count' of entity 'customer'</c>. Null where the expression stands alone.</param>
public sealed record ExpressionDiagnostic(string Code, string Message, int? At = null, int? Length = null, string? Suggestion = null, string? Reference = null);

/// <summary>The codes of what an expression is refused for.</summary>
public static class ExpressionDiagnosticCode
{
    /// <summary>The text is no expression: it stops being one at the place told.</summary>
    public const string NotAnExpression = "NotAnExpression";

    /// <summary><c>members()</c> stands where no population says something of its members: in what is said of one entity, or between the brackets of an operation.</summary>
    public const string MembersOutOfPlace = "MembersOutOfPlace";

    /// <summary>An aggregate does not say which members it is of, as <c>count()</c> and <c>sum(amount)</c> do not, or <c>where</c> is written with nothing before it.</summary>
    public const string ImplicitMembers = "ImplicitMembers";

    /// <summary>A subset is named with nothing before it, where the members it is taken of have to be written.</summary>
    public const string SubsetWithoutMembers = "SubsetWithoutMembers";

    /// <summary>An attribute is read off <c>members()</c> itself, where its name alone says the same.</summary>
    public const string AttributeOfMembers = "AttributeOfMembers";

    /// <summary>An operation, or something a population says of its members, is written after what does not give many entities.</summary>
    public const string NotManyEntities = "NotManyEntities";

    /// <summary>Many entities are handed to a function, where an operation is done with them.</summary>
    public const string ManyEntitiesInAFunction = "ManyEntitiesInAFunction";

    /// <summary>A field of each entity is read off many of them, where it has no one value.</summary>
    public const string ManyValues = "ManyValues";

    /// <summary>There is no such operation.</summary>
    public const string UnknownOperation = "UnknownOperation";

    /// <summary>An operation does not take what stands between its brackets.</summary>
    public const string InvalidOperation = "InvalidOperation";

    /// <summary>A way of fields is written as a field read off another field, where it is one field.</summary>
    public const string FieldOfAField = "FieldOfAField";

    /// <summary>The expression holds together and says something that is not taken yet, such as many entities reached by way of one.</summary>
    public const string UnsupportedShape = "UnsupportedShape";
}

/// <summary>An expression that is refused, with where and what to write instead.</summary>
/// <remarks>
/// It is an <see cref="ArgumentException"/> like every other refusal of a definition, so
/// whatever tells a person that a definition does not hold tells this too. What it adds is
/// for whoever shows the expression: the place, and the correction.
/// </remarks>
public sealed class ExpressionException(ExpressionDiagnostic diagnostic) : ArgumentException(diagnostic.Message)
{
    /// <summary>Why the expression is refused, where, and what to write instead.</summary>
    public ExpressionDiagnostic Diagnostic { get; } = diagnostic;
}
