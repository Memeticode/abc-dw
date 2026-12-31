namespace AbcDw.Semantic;

/// <summary>
/// Something an expression can do with many entities of a population: take some of them,
/// count them, or make one value of what each has.
/// </summary>
/// <remarks>
/// <para>
/// An operation is written after what gives the entities, with a dot:
/// <c>members().count()</c>, <c>orders.where(is-open).sum(amount)</c>. What gives them is
/// always written: the members at hand as <c>members()</c>, the entities a field leads to by
/// the field. <see cref="All"/> is every operation there is.
/// </para>
/// <para>
/// What an operation takes between its brackets is about one of the entities, never about
/// them together: the condition one of them meets, the amount one of them has. What it gives
/// is of the level the entities were at. The count of the orders of a customer is a number
/// for each customer, and the count of the members at hand is one number for all of them.
/// </para>
/// </remarks>
public sealed class ExpressionOperation
{
    private readonly Func<ExpressionOperation, ExpressionResult, IReadOnlyList<ExpressionResult>, ExpressionResult> _gives;

    private ExpressionOperation(
        string id,
        string takes,
        string does,
        Func<ExpressionOperation, ExpressionResult, IReadOnlyList<ExpressionResult>, ExpressionResult> gives)
    {
        Id = id;
        Written = $"{id}({takes})";
        Does = does;
        _gives = gives;
    }

    /// <summary>The ID by which an <see cref="OperationExpression"/> names the operation.</summary>
    public string Id { get; }

    /// <summary>
    /// How the operation is written after the dot, with a word for what stands between its
    /// brackets: <c>where(condition)</c>, <c>count()</c>, <c>sum(number)</c>. It is for whoever
    /// is shown what there is to write.
    /// </summary>
    public string Written { get; }

    /// <summary>What the operation does, in a sentence.</summary>
    public string Does { get; }

    /// <summary>What the operation gives when it is done with entities and takes these between its brackets.</summary>
    /// <param name="many">What gives the entities: many entities of one population.</param>
    /// <param name="arguments">What it takes between its brackets, each read as being about one of those entities.</param>
    /// <exception cref="ArgumentException">The operation does not take these.</exception>
    public ExpressionResult Gives(ExpressionResult many, IReadOnlyList<ExpressionResult> arguments)
    {
        ArgumentNullException.ThrowIfNull(many);
        ArgumentNullException.ThrowIfNull(arguments);
        return many.Population is null
            ? throw Refusal(this, $"is done with many entities, and was given {many.InWords}.")
            : _gives(this, many, arguments);
    }

    /// <summary>Every operation there is.</summary>
    public static IReadOnlyList<ExpressionOperation> All { get; } =
    [
        new("where", "condition",
            "Those of the entities for which a condition holds. One it does not hold for, or cannot be told for, is left out.", Where),
        new("count", "", "How many of the entities there are: zero when there are none.", Count),
        new("sum", "number", "What a number each of the entities has comes to added up. Nothing when none of them has one.",
            (o, many, a) => Reduce(o, many, a, numbers: true, toNumber: false)),
        new("average", "number", "The average of a number each of the entities has, over those that have one. Nothing when none has.",
            (o, many, a) => Reduce(o, many, a, numbers: true, toNumber: true)),
        new("minimum", "value", "The smallest or earliest of a value each of the entities has. Nothing when none has one.",
            (o, many, a) => Reduce(o, many, a, numbers: false, toNumber: false)),
        new("maximum", "value", "The largest or latest of a value each of the entities has. Nothing when none has one.",
            (o, many, a) => Reduce(o, many, a, numbers: false, toNumber: false)),
    ];

    /// <summary>The operation with an ID, or null when there is none.</summary>
    public static ExpressionOperation? Find(string id) => All.FirstOrDefault(operation => operation.Id == id);

    private static ArgumentException Refusal(ExpressionOperation operation, string why) =>
        new($"The operation '{operation.Id}' {why}");

    private static bool IsNumber(ValueKind? kind) => kind is ValueKind.Integer or ValueKind.Number;

    /// <summary>Some of the entities: those a condition holds for, at the level they were at.</summary>
    private static ExpressionResult Where(ExpressionOperation operation, ExpressionResult many, IReadOnlyList<ExpressionResult> arguments)
    {
        if (arguments.Count != 1)
        {
            throw Refusal(operation, $"takes one condition, which says which of the entities are taken, and was given {arguments.Count}.");
        }

        var condition = arguments[0];
        if (!condition.IsOneValue || condition.Kind is not ValueKind.Boolean)
        {
            throw Refusal(operation, $"takes a condition, which is true or false for one of the entities, and was given {condition.InWords}.");
        }

        if (condition.Level is ExpressionLevel.Set)
        {
            throw Refusal(operation, "takes a condition about one of the entities, and was given one that is of all the members together.");
        }

        if (condition.RanksMembers)
        {
            throw Refusal(
                operation,
                "was given the rank of each member among the others, and it is the condition that says which entities there " +
                "are. A rank is what a segment tells the members apart by.");
        }

        return new() { Level = many.Level, Population = many.Population };
    }

    /// <summary>How many of the entities there are, which is a whole number at the level they were at.</summary>
    private static ExpressionResult Count(ExpressionOperation operation, ExpressionResult many, IReadOnlyList<ExpressionResult> arguments) =>
        arguments.Count == 0
            ? new() { Level = many.Level, Kind = ValueKind.Integer }
            : throw Refusal(
                operation,
                $"takes nothing between its brackets, and was given {arguments.Count}. It counts the entities it is done with: " +
                "to count some of them, take those first with 'where'.");

    /// <summary>One value made of what each of the entities has, at the level they were at.</summary>
    /// <param name="numbers">Whether it takes numbers only. Otherwise anything that can be put in an order.</param>
    /// <param name="toNumber">Whether what it gives may have a fraction whatever it was given, as an average may.</param>
    private static ExpressionResult Reduce(
        ExpressionOperation operation, ExpressionResult many, IReadOnlyList<ExpressionResult> arguments, bool numbers, bool toNumber)
    {
        if (arguments.Count != 1)
        {
            throw Refusal(operation, $"takes one thing each of the entities has, and was given {arguments.Count}.");
        }

        var each = arguments[0];
        if (each.RanksMembers)
        {
            throw Refusal(
                operation,
                "was given the rank of each member among the others, and nothing is made one of that. A rank is what a " +
                "segment tells the members apart by.");
        }

        if (each.Kind is null || each.Kind is ValueKind.JSON || (numbers ? !IsNumber(each.Kind) : each.Kind is ValueKind.Boolean))
        {
            throw Refusal(
                operation, $"takes {(numbers ? "numbers" : "values that can be put in an order")}, and was given {each.InWords}.");
        }

        if (each.Forms.Count > 0)
        {
            throw Refusal(
                operation,
                $"takes one value each of the entities has, and was given {each.InWords}. Make one value of each list or map " +
                $"first, with a function, as in {operation.Id}(...).");
        }

        return each.Level switch
        {
            ExpressionLevel.Member => new() { Level = many.Level, Kind = toNumber ? ValueKind.Number : each.Kind },
            ExpressionLevel.Set => throw Refusal(
                operation, "was given one value that is already of all the members together, and there is nothing more to make one of."),
            _ => throw Refusal(operation, "takes something each of the entities has, and was given a stated value."),
        };
    }
}
