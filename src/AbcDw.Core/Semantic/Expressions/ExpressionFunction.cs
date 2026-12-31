namespace AbcDw.Semantic;

/// <summary>
/// A function an expression can apply: what it takes, what it gives, and whether it makes
/// one of many.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="All"/> is every function there is. Adding one there is how expressions come to
/// say more of values: the tree keeps its kinds of piece.
/// </para>
/// <para>
/// A function of many, such as <c>sum</c>, takes one step from many to one each time it is
/// applied to a list or a map. It works on the innermost one: the sum of a list of numbers is
/// a number, and the sum of a list of lists is a list, of the sum of each.
/// </para>
/// <para>
/// It is not what makes one of many entities. That is an <see cref="ExpressionOperation"/>,
/// written after the entities: <c>members().sum(amount)</c>, <c>orders.count()</c>. Before a
/// population was something an expression gives, a function of many that was applied to
/// nothing, or to one value each member has, was of the members at hand, as <c>count()</c>
/// and <c>sum(amount)</c> were. What that would give is still told here, at the level of all
/// the members, so that <see cref="SemanticModel"/> refuses it as what it is, with what to
/// write in its place.
/// </para>
/// <para>
/// Every other function gives something of the level it was given.
/// </para>
/// <para>
/// A function that ranks the members, such as <c>decile</c>, gives a value for each member
/// that takes all of them to tell. What it gives, and whatever is worked out from that, is
/// marked so (<see cref="ExpressionResult.RanksMembers"/>), and nothing is made one of it.
/// </para>
/// </remarks>
public sealed class ExpressionFunction
{
    private readonly Func<ExpressionFunction, IReadOnlyList<ExpressionResult>, ExpressionResult> _gives;

    private ExpressionFunction(
        string id,
        string does,
        bool isOfMany,
        Func<ExpressionFunction, IReadOnlyList<ExpressionResult>, ExpressionResult> gives)
    {
        Id = id;
        Does = does;
        IsOfMany = isOfMany;
        _gives = gives;
    }

    /// <summary>The ID by which a <see cref="FunctionExpression"/> names the function.</summary>
    public string Id { get; }

    /// <summary>What the function does, in a sentence.</summary>
    public string Does { get; }

    /// <summary>Whether it makes one of many: of the values a list or a map holds.</summary>
    public bool IsOfMany { get; }

    /// <summary>What the function gives when it is applied to arguments that give these.</summary>
    /// <exception cref="ArgumentException">The function does not take these arguments.</exception>
    public ExpressionResult Gives(IReadOnlyList<ExpressionResult> arguments)
    {
        var ranks = arguments.Any(argument => argument.RanksMembers);
        if (ranks && IsOfMany)
        {
            throw Refusal(
                this,
                "was given the rank of each member among the others, and nothing is made one of that. A rank is what a " +
                "segment tells the members apart by.");
        }

        // What is worked out from a rank takes the members to tell too.
        var gives = _gives(this, arguments);
        return ranks && !gives.RanksMembers
            ? new() { Level = gives.Level, Kind = gives.Kind, Entity = gives.Entity, Forms = gives.Forms, RanksMembers = true }
            : gives;
    }

    /// <summary>The most groups <c>ntile</c> puts the members in.</summary>
    public const int MaxGroups = 1000;

    /// <summary>
    /// How many groups a function that ranks the members puts them in: ten
    /// for <c>decile</c>, four for <c>quartile</c>, and the number <c>ntile</c> states. Null
    /// for any other function, and for an <c>ntile</c> that states no such number.
    /// </summary>
    public static int? GroupsOf(FunctionExpression applied)
    {
        ArgumentNullException.ThrowIfNull(applied);
        return applied.Function switch
        {
            "decile" => 10,
            "quartile" => 4,
            "ntile" when applied.Arguments is [_, ValueExpression { Kind: ValueKind.Integer } stated] => GroupsOf(stated.Text),
            _ => null,
        };
    }

    private static int? GroupsOf(string? stated) =>
        int.TryParse(stated, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var groups)
        && groups is >= 2 and <= MaxGroups
            ? groups
            : null;

    /// <summary>Every function there is.</summary>
    public static IReadOnlyList<ExpressionFunction> All { get; } =
    [
        new("equals", "Whether two values are the same.", false, (f, a) => Compare(f, a, inOrder: false)),
        new("not-equals", "Whether two values differ.", false, (f, a) => Compare(f, a, inOrder: false)),
        new("less-than", "Whether the first value comes before the second.", false, (f, a) => Compare(f, a, inOrder: true)),
        new("less-than-or-equals", "Whether the first value comes before the second or is the same.", false,
            (f, a) => Compare(f, a, inOrder: true)),
        new("greater-than", "Whether the first value comes after the second.", false, (f, a) => Compare(f, a, inOrder: true)),
        new("greater-than-or-equals", "Whether the first value comes after the second or is the same.", false,
            (f, a) => Compare(f, a, inOrder: true)),
        new("contains", "Whether a text holds another, whatever its capitals.", false, Search),
        new("starts-with", "Whether a text begins with another, whatever its capitals.", false, Search),
        new("is-empty", "Whether there is nothing there: no value, or no thing that is led to.", false, IsEmpty),
        new("and", "Whether every one of two or more conditions holds.", false, (f, a) => Combine(f, a, atLeast: 2)),
        new("or", "Whether at least one of two or more conditions holds.", false, (f, a) => Combine(f, a, atLeast: 2)),
        new("not", "Whether a condition does not hold.", false, (f, a) => Combine(f, a, atLeast: 1)),
        new("add", "What two or more numbers come to added up.", false, (f, a) => Calculate(f, a, exactlyTwo: false, mayHaveAFraction: false)),
        new("subtract", "The first number less the second.", false, (f, a) => Calculate(f, a, exactlyTwo: true, mayHaveAFraction: false)),
        new("multiply", "Two or more numbers multiplied.", false, (f, a) => Calculate(f, a, exactlyTwo: false, mayHaveAFraction: false)),
        new("divide", "The first number divided by the second: nothing when the second is zero or nothing.", false,
            (f, a) => Calculate(f, a, exactlyTwo: true, mayHaveAFraction: true)),
        new("year", "The year of a date, such as 2026.", false, PartOfDate),
        new("month", "The month of a date, from 1 for January to 12 for December.", false, PartOfDate),
        new("count",
            "How many values a list or a map holds. The entities of a population are counted by the operation of the same " +
            "name, written after them: members().count().",
            true, Count),
        new("sum",
            "What the numbers of a list or a map come to added up. A number each entity of a population has is added up by " +
            "the operation of the same name: members().sum(amount).",
            true, (f, a) => Aggregate(f, a, numbers: true)),
        new("average",
            "The average of the numbers of a list or a map. That of a number each entity of a population has is the " +
            "operation of the same name: members().average(amount).",
            true, Average),
        new("minimum",
            "The smallest or earliest of the values of a list or a map. That of a value each entity of a population has is " +
            "the operation of the same name: members().minimum(amount).",
            true, (f, a) => Aggregate(f, a, numbers: false)),
        new("maximum",
            "The largest or latest of the values of a list or a map. That of a value each entity of a population has is " +
            "the operation of the same name: members().maximum(amount).",
            true, (f, a) => Aggregate(f, a, numbers: false)),
        new("ntile",
            "Which of so many groups of equal size a member falls in when the members are put in the order of a number " +
            "or a date each has: 1 for the smallest. The number of groups is stated, as in ntile(amount, 5). Fewer members " +
            "than groups are one to a group from 1 on, and the groups after them have none. For a segment.",
            false, (f, a) => Rank(f, a, groups: null)),
        new("decile",
            "Which tenth of the members a member falls in by a number or a date each has: 1 for the smallest, and 10 for the " +
            "largest where there are ten members or more. Fewer are one to a group from 1 on. For a segment.",
            false, (f, a) => Rank(f, a, groups: 10)),
        new("quartile",
            "Which quarter of the members a member falls in by a number or a date each has: 1 for the smallest, and 4 for the " +
            "largest where there are four members or more. Fewer are one to a group from 1 on. For a segment.",
            false, (f, a) => Rank(f, a, groups: 4)),
    ];

    /// <summary>The function with an ID, or null when there is none.</summary>
    public static ExpressionFunction? Find(string id) => All.FirstOrDefault(function => function.Id == id);

    private static ArgumentException Refusal(ExpressionFunction function, string why) =>
        new($"The function '{function.Id}' {why}");

    private static bool IsNumber(ValueKind? kind) => kind is ValueKind.Integer or ValueKind.Number;

    /// <summary>The level several arguments share. A stated value has none and goes with either.</summary>
    private static ExpressionLevel? LevelOf(ExpressionFunction function, IReadOnlyList<ExpressionResult> arguments)
    {
        var levels = arguments.Where(argument => argument.Level is not null).Select(argument => argument.Level).Distinct().ToArray();
        return levels.Length > 1
            ? throw Refusal(function, "cannot set something each member has beside something of all the members together.")
            : levels.FirstOrDefault();
    }

    private static ExpressionResult Compare(ExpressionFunction function, IReadOnlyList<ExpressionResult> arguments, bool inOrder)
    {
        if (arguments.Count != 2)
        {
            throw Refusal(function, $"takes two values, and was given {arguments.Count}.");
        }

        if (arguments.FirstOrDefault(argument => !argument.IsOneValue) is { } other)
        {
            throw Refusal(function, $"takes plain values, and was given {other.InWords}.");
        }

        var (first, second) = (arguments[0], arguments[1]);
        if (first.Kind != second.Kind && !(IsNumber(first.Kind) && IsNumber(second.Kind)))
        {
            throw Refusal(function, $"cannot set {first.InWords} beside {second.InWords}.");
        }

        if (inOrder && first.Kind is ValueKind.Boolean)
        {
            throw Refusal(function, "cannot put values that are true or false in an order.");
        }

        return new() { Level = LevelOf(function, arguments), Kind = ValueKind.Boolean };
    }

    /// <summary>A search of a text for another gives a condition of the level the texts are at.</summary>
    private static ExpressionResult Search(ExpressionFunction function, IReadOnlyList<ExpressionResult> arguments)
    {
        if (arguments.Count != 2)
        {
            throw Refusal(function, $"takes a text and the text to look for in it, and was given {arguments.Count}.");
        }

        if (arguments.FirstOrDefault(argument => !argument.IsOneValue || argument.Kind is not ValueKind.Text) is { } other)
        {
            throw Refusal(function, $"takes texts, and was given {other.InWords}.");
        }

        return new() { Level = LevelOf(function, arguments), Kind = ValueKind.Boolean };
    }

    /// <summary>Whether there is nothing is asked of one value or of one entity, and is a condition of its level.</summary>
    private static ExpressionResult IsEmpty(ExpressionFunction function, IReadOnlyList<ExpressionResult> arguments)
    {
        if (arguments.Count != 1)
        {
            throw Refusal(function, $"takes one value or one thing, and was given {arguments.Count}.");
        }

        var asked = arguments[0];
        if (asked.Forms.Count > 0 || asked.Population is not null)
        {
            throw Refusal(function, $"takes one value or one thing, and was given {asked.InWords}.");
        }

        return asked.Level is null
            ? throw Refusal(function, "was given a stated value, which is never nothing.")
            : new() { Level = asked.Level, Kind = ValueKind.Boolean };
    }

    private static ExpressionResult Combine(ExpressionFunction function, IReadOnlyList<ExpressionResult> arguments, int atLeast)
    {
        if (atLeast == 1 ? arguments.Count != 1 : arguments.Count < atLeast)
        {
            throw Refusal(
                function,
                $"takes {(atLeast == 1 ? "one condition" : "two or more conditions")}, and was given {arguments.Count}.");
        }

        if (arguments.FirstOrDefault(argument => !argument.IsOneValue || argument.Kind is not ValueKind.Boolean) is { } other)
        {
            throw Refusal(function, $"takes conditions, which are true or false, and was given {other.InWords}.");
        }

        return new() { Level = LevelOf(function, arguments), Kind = ValueKind.Boolean };
    }

    /// <summary>
    /// What a calculation gives: a number of the level its numbers are at. It is an integer
    /// when every number is one and nothing is divided, and a number that may have a fraction
    /// otherwise.
    /// </summary>
    private static ExpressionResult Calculate(
        ExpressionFunction function, IReadOnlyList<ExpressionResult> arguments, bool exactlyTwo, bool mayHaveAFraction)
    {
        if (exactlyTwo ? arguments.Count != 2 : arguments.Count < 2)
        {
            throw Refusal(function, $"takes {(exactlyTwo ? "two numbers" : "two or more numbers")}, and was given {arguments.Count}.");
        }

        if (arguments.FirstOrDefault(argument => !argument.IsOneValue || !IsNumber(argument.Kind)) is { } other)
        {
            throw Refusal(function, $"takes numbers, and was given {other.InWords}.");
        }

        return new()
        {
            Level = LevelOf(function, arguments),
            Kind = mayHaveAFraction || arguments.Any(argument => argument.Kind is ValueKind.Number) ? ValueKind.Number : ValueKind.Integer,
        };
    }

    /// <summary>What is left of a list or a map when its innermost form is made into one.</summary>
    private static IReadOnlyList<ValueForm> WithoutInnermost(ExpressionResult many) => many.Forms.Take(many.Forms.Count - 1).ToArray();

    private static ExpressionResult Count(ExpressionFunction function, IReadOnlyList<ExpressionResult> arguments)
    {
        // Given nothing, it was how the members at hand were counted before a formula said which entities it is of.
        // What that came to is still told, and the model refuses it with what to write instead.
        if (arguments.Count == 0)
        {
            return new() { Level = ExpressionLevel.Set, Kind = ValueKind.Integer };
        }

        if (arguments.Count > 1)
        {
            throw Refusal(function, $"takes one list or map, and was given {arguments.Count}.");
        }

        var many = arguments[0];
        return many.Forms.Count > 0
            ? new() { Level = many.Level, Kind = ValueKind.Integer, Forms = WithoutInnermost(many) }
            : throw Refusal(function, $"counts the values of a list or a map, and was given {many.InWords}.");
    }

    /// <summary>A part of a date is a whole number of the level the date is at.</summary>
    private static ExpressionResult PartOfDate(ExpressionFunction function, IReadOnlyList<ExpressionResult> arguments)
    {
        if (arguments.Count != 1)
        {
            throw Refusal(function, $"takes one date, and was given {arguments.Count}.");
        }

        var date = arguments[0];
        return date.IsOneValue && date.Kind is ValueKind.Date or ValueKind.DateTime
            ? new() { Level = date.Level, Kind = ValueKind.Integer }
            : throw Refusal(function, $"takes a date, with or without a time of day, and was given {date.InWords}.");
    }

    /// <summary>
    /// The rank of each member among the members: which of so many groups of equal size it
    /// falls in when they are put in the order of a value each has. It is a whole number for
    /// each member, which takes all of them to tell.
    /// </summary>
    /// <param name="groups">How many groups the function itself says, or null when it takes the number as its second argument.</param>
    private static ExpressionResult Rank(ExpressionFunction function, IReadOnlyList<ExpressionResult> arguments, int? groups)
    {
        if (arguments.Count != (groups is null ? 2 : 1))
        {
            throw Refusal(
                function,
                groups is null
                    ? $"takes a value each member has and the number of groups, and was given {arguments.Count}."
                    : $"takes one value each member has, and was given {arguments.Count}.");
        }

        var value = arguments[0];
        if (!value.IsOneValue || !(IsNumber(value.Kind) || value.Kind is ValueKind.Date or ValueKind.DateTime))
        {
            throw Refusal(function, $"puts the members in the order of a number or a date, and was given {value.InWords}.");
        }

        if (value.RanksMembers)
        {
            throw Refusal(function, "was given the rank of each member among the others, and takes a value each member has by itself.");
        }

        if (value.Level is not ExpressionLevel.Member)
        {
            throw Refusal(
                function,
                value.Level is ExpressionLevel.Set
                    ? "was given one value that is of all the members together, and takes a value each member has."
                    : "was given a stated value, which is the same for every member and puts none before another.");
        }

        if (groups is null && GroupsOf(arguments[1].Kind is ValueKind.Integer ? arguments[1].Stated : null) is null)
        {
            throw Refusal(
                function,
                $"takes the number of groups as a whole number from 2 to {MaxGroups} that is written out, as in ntile(amount, 5).");
        }

        return new() { Level = ExpressionLevel.Member, Kind = ValueKind.Integer, RanksMembers = true };
    }

    private static ExpressionResult Aggregate(ExpressionFunction function, IReadOnlyList<ExpressionResult> arguments, bool numbers)
    {
        if (arguments.Count != 1)
        {
            throw Refusal(function, $"takes one list or map, and was given {arguments.Count}.");
        }

        var many = arguments[0];
        if (many.Kind is null || many.Kind is ValueKind.JSON || (numbers ? !IsNumber(many.Kind) : many.Kind is ValueKind.Boolean))
        {
            throw Refusal(
                function,
                $"takes {(numbers ? "numbers" : "values that can be put in an order")}, and was given {many.InWords}.");
        }

        // A list or a map: the innermost one is made into one value, at the level it is at.
        if (many.Forms.Count > 0)
        {
            return new() { Level = many.Level, Kind = many.Kind, Forms = WithoutInnermost(many) };
        }

        // One value each member has: what was made one of over the members at hand before a formula said which
        // entities it is of. What that came to is still told, and the model refuses it with what to write instead.
        return many.Level switch
        {
            ExpressionLevel.Member => new() { Level = ExpressionLevel.Set, Kind = many.Kind },
            ExpressionLevel.Set => throw Refusal(
                function, "was given one value that is already of all the members together, and there is nothing more to make one of."),
            _ => throw Refusal(function, "takes a list or a map, and was given a stated value."),
        };
    }

    /// <summary>An average takes what a sum takes, and may have a fraction whatever it was given.</summary>
    private static ExpressionResult Average(ExpressionFunction function, IReadOnlyList<ExpressionResult> arguments)
    {
        var sum = Aggregate(function, arguments, numbers: true);
        return new() { Level = sum.Level, Kind = ValueKind.Number, Forms = sum.Forms };
    }
}
