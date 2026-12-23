namespace AbcDw.Semantic;

/// <summary>
/// The entities and the populations of the semantic layer together: the one place where an
/// ID can be looked up, and where what one definition says of another is checked.
/// </summary>
/// <remarks>
/// <para>
/// An entity and a population each check what they can tell alone. What takes more than one
/// of them is checked here: that an ID names one thing, that what a field leads to is there,
/// and that a field which leads to a population is truly the other side of a relation field.
/// </para>
/// <para>
/// It is also what an <see cref="Expression"/> is read against: <see cref="ResultOf"/> follows
/// the fields an expression names and tells what it gives.
/// </para>
/// </remarks>
public sealed class SemanticModel
{
    /// <summary>The entities.</summary>
    public IReadOnlyList<Entity> Entities { get; init; } = [];

    /// <summary>The populations.</summary>
    public IReadOnlyList<Population> Populations { get; init; } = [];

    /// <summary>The entity with an ID, or null when the model has none.</summary>
    public Entity? FindEntity(string id) => Entities.FirstOrDefault(entity => entity.Id == id);

    /// <summary>The population with an ID, or null when the model has none.</summary>
    public Population? FindPopulation(string id) => Populations.FirstOrDefault(population => population.Id == id);

    /// <summary>Checks every entity and population, alone and against the others.</summary>
    /// <exception cref="ArgumentException">
    /// An entity or a population breaks a rule of its own, two of them have the same ID, a
    /// population is comprised of an entity the model does not have, a field leads to an
    /// entity or a population the model does not have, a field that leads to a population
    /// names a relation field that the population's entity does not have or that leads
    /// somewhere else, an expression cannot be read or does not give what it stands for, or
    /// something is worked out from itself.
    /// </exception>
    public void Check()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in Entities)
        {
            entity.Check();
            CheckIsNew(ids, entity.Id);
        }

        foreach (var population in Populations)
        {
            population.Check();
            CheckIsNew(ids, population.Id);
        }

        foreach (var population in Populations)
        {
            CheckAgainstTheOthers(population);
        }

        foreach (var entity in Entities)
        {
            CheckAgainstTheOthers(entity);
        }

        CheckExpressions();
    }

    /// <summary>What an expression gives when it is about one of an entity.</summary>
    /// <param name="about">The entity the expression is about: the fields it names are looked for there first.</param>
    /// <param name="expression">The expression.</param>
    /// <exception cref="ArgumentException">
    /// A path cannot be followed, a stated value does not read as its kind, there is no such
    /// function, or a function does not take what it is given.
    /// </exception>
    public ExpressionResult ResultOf(Entity about, Expression expression) => Read(about, expression, reads: null);

    /// <summary>
    /// Works out what an expression gives, and notes what it reads of populations: for each
    /// path that goes through a population, the population and the field of it the path ends at.
    /// </summary>
    private ExpressionResult Read(Entity about, Expression expression, List<(string Population, string Field)>? reads)
    {
        ArgumentNullException.ThrowIfNull(about);
        ArgumentNullException.ThrowIfNull(expression);
        switch (expression)
        {
            case FieldExpression field:
                return Follow(about, field.Path, reads);

            case ValueExpression value:
                if (!Enum.IsDefined(value.Kind) || !ValueText.Reads(value.Kind, value.Text))
                {
                    throw new ArgumentException(
                        $"'{value.Text}' does not read as a value of kind {value.Kind}. Write {ValueText.WritingOf(value.Kind)}.");
                }

                return new() { Kind = value.Kind };

            case FunctionExpression applied:
                var function = ExpressionFunction.Find(applied.Function)
                    ?? throw new ArgumentException($"There is no function '{applied.Function}'.");
                return function.Gives(applied.Arguments.Select(argument => Read(about, argument, reads)).ToArray());

            default:
                throw new ArgumentException("The expression holds a kind of piece that does not exist.");
        }
    }

    /// <summary>
    /// Goes from an entity through the fields a path names, and tells what is at its end. A
    /// relation field leads on to the fields of the entity it leads to. A field that leads to
    /// a population leads on to one thing only: something that population says of all its
    /// members, which is one value for the thing the path started from.
    /// </summary>
    private ExpressionResult Follow(Entity from, IReadOnlyList<string> path, List<(string Population, string Field)>? reads)
    {
        if (path.Count == 0)
        {
            throw new ArgumentException("A path names at least one field.");
        }

        var whole = $"The path '{string.Join('.', path)}'";
        var entity = from;
        for (var step = 0; step < path.Count; step++)
        {
            var id = path[step];
            var isLast = step == path.Count - 1;

            if (entity.AttributeFields.FirstOrDefault(field => field.Id == id) is { } attribute)
            {
                return isLast
                    ? new() { Level = ExpressionLevel.Member, Kind = attribute.Kind, Forms = attribute.Forms }
                    : throw new ArgumentException(
                        $"{whole} goes on after field '{id}' of entity '{entity.Id}', which is a value and leads nowhere.");
            }

            if (entity.RelationFields.FirstOrDefault(field => field.Id == id) is { } relation)
            {
                var target = FindEntity(relation.Target)
                    ?? throw new ArgumentException(
                        $"{whole} cannot be followed: field '{id}' of entity '{entity.Id}' leads to entity " +
                        $"'{relation.Target}', which the model does not have.");
                if (isLast)
                {
                    return new() { Level = ExpressionLevel.Member, Entity = target.Id };
                }

                entity = target;
                continue;
            }

            if (entity.PopulationFields.FirstOrDefault(field => field.Id == id) is { } many)
            {
                var population = FindPopulation(many.Target)
                    ?? throw new ArgumentException(
                        $"{whole} cannot be followed: field '{id}' of entity '{entity.Id}' leads to population " +
                        $"'{many.Target}', which the model does not have.");
                if (isLast)
                {
                    throw new ArgumentException(
                        $"{whole} ends at field '{id}' of entity '{entity.Id}', which leads to a population. Go on to " +
                        $"something population '{population.Id}' says of all its members.");
                }

                var said = path[step + 1];
                if (step + 2 < path.Count)
                {
                    throw new ArgumentException(
                        $"{whole} goes on after field '{said}' of population '{population.Id}'. What a population says " +
                        "of all its members is where a path ends.");
                }

                reads?.Add((population.Id, said));
                if (population.AttributeFields.FirstOrDefault(field => field.Id == said) is { } total)
                {
                    return new() { Level = ExpressionLevel.Member, Kind = total.Kind, Forms = total.Forms };
                }

                if (population.RelationFields.FirstOrDefault(field => field.Id == said) is { } thing)
                {
                    return new() { Level = ExpressionLevel.Member, Entity = thing.Target, Forms = thing.Forms };
                }

                throw new ArgumentException(
                    population.SegmentFields.Any(field => field.Id == said)
                        ? $"{whole} cannot be followed: field '{said}' of population '{population.Id}' is a segment, " +
                          "which each member has, and not something the population says of all its members."
                        : $"{whole} cannot be followed: population '{population.Id}' has no field '{said}'.");
            }

            throw new ArgumentException($"{whole} cannot be followed: entity '{entity.Id}' has no field '{id}'.");
        }

        throw new InvalidOperationException("A path that is not empty ends in one of the cases above.");
    }

    /// <summary>
    /// Reads every expression the populations carry: that each can be read, that it gives what
    /// it stands for, and that nothing is worked out from itself.
    /// </summary>
    private void CheckExpressions()
    {
        // What each thing that is worked out reads, by the words a message names it with.
        var readBy = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        static string ConditionOf(string population) => $"the condition of population '{population}'";
        static string FieldOf(string population, string field) => $"field '{field}' of population '{population}'";

        foreach (var population in Populations)
        {
            // The population's own check, which ran before this one, found its entity.
            var about = FindEntity(population.ComprisedOf)!;

            List<string> ReadsOf(string what, Expression? expression, Action<ExpressionResult> check)
            {
                var reads = new List<(string Population, string Field)>();
                if (expression is not null)
                {
                    ExpressionResult result;
                    try
                    {
                        result = Read(about, expression, reads);
                    }
                    catch (ArgumentException refusal)
                    {
                        throw new ArgumentException($"The expression of {what} cannot be read. {refusal.Message}");
                    }

                    check(result);
                }

                return reads.SelectMany(read => new[] { FieldOf(read.Population, read.Field), ConditionOf(read.Population) }).ToList();
            }

            var condition = ConditionOf(population.Id);
            readBy[condition] = ReadsOf(condition, population.Condition, result =>
            {
                if (result.Level is ExpressionLevel.Set || !result.IsOneValue || result.Kind is not ValueKind.Boolean)
                {
                    throw new ArgumentException(
                        $"The condition of population '{population.Id}' must be true or false for each member, and its " +
                        $"expression gives {InWords(result)}.");
                }
            });

            foreach (var field in population.SegmentFields)
            {
                var what = FieldOf(population.Id, field.Id);
                ReadsOf(what, field.Expression, result =>
                {
                    var fits = field.Kind is { } kind ? Fits(kind, [], result) : result.Entity == field.Target && result.Forms.Count == 0;
                    if (result.Level is not ExpressionLevel.Member || !fits)
                    {
                        throw new ArgumentException(
                            $"Field '{field.Id}' of population '{population.Id}' is " +
                            $"{field.Kind?.ToString() ?? $"entity '{field.Target}'"} for each member, and its expression gives " +
                            $"{InWords(result)}.");
                    }
                });
            }

            foreach (var field in population.AttributeFields)
            {
                var what = FieldOf(population.Id, field.Id);
                var reads = ReadsOf(what, field.Expression, result =>
                {
                    if (result.Level is not ExpressionLevel.Set || !Fits(field.Kind, field.Forms, result))
                    {
                        var holds = new ExpressionResult { Kind = field.Kind, Forms = field.Forms }.InWords;
                        throw new ArgumentException(
                            $"Field '{field.Id}' of population '{population.Id}' is {holds} for all the members together, " +
                            $"and its expression gives {InWords(result)}.");
                    }
                });

                // What a population says of its members is of the ones its condition lets in.
                reads.Add(condition);
                readBy[what] = reads;
            }
        }

        var done = new HashSet<string>(StringComparer.Ordinal);
        var underWay = new List<string>();
        void Visit(string what)
        {
            var at = underWay.IndexOf(what);
            if (at >= 0)
            {
                var circle = underWay.Skip(at).Append(what).ToArray();
                throw new ArgumentException(
                    $"Nothing can be worked out from itself: {string.Join(", which reads ", circle)}.");
            }

            if (!done.Add(what) || !readBy.TryGetValue(what, out var reads))
            {
                return;
            }

            underWay.Add(what);
            foreach (var read in reads)
            {
                Visit(read);
            }

            underWay.RemoveAt(underWay.Count - 1);
        }

        foreach (var what in readBy.Keys)
        {
            Visit(what);
        }
    }

    /// <summary>What an expression gives, with its level, as a message says it.</summary>
    private static string InWords(ExpressionResult result) => result.Level switch
    {
        ExpressionLevel.Member => $"{result.InWords} for each member",
        ExpressionLevel.Set => $"{result.InWords} for all the members together",
        _ => $"{result.InWords}, the same whatever the member",
    };

    /// <summary>Whether what an expression gives can stand for a field of a kind in a row of forms. A whole number is a number too.</summary>
    private static bool Fits(ValueKind kind, IReadOnlyList<ValueForm> forms, ExpressionResult result) =>
        (result.Kind == kind || (kind is ValueKind.Number && result.Kind is ValueKind.WholeNumber))
        && result.Forms.SequenceEqual(forms);

    private static void CheckIsNew(HashSet<string> ids, string id)
    {
        if (!ids.Add(id))
        {
            throw new ArgumentException(
                $"The model has more than one entity or population with the ID '{id}'. An ID names one of them.");
        }
    }

    private void CheckAgainstTheOthers(Population population)
    {
        if (FindEntity(population.ComprisedOf) is null)
        {
            throw new ArgumentException(
                $"Population '{population.Id}' is comprised of entity '{population.ComprisedOf}', which the model does not have.");
        }

        foreach (var field in population.SegmentFields)
        {
            if (field.Target is { } target && FindEntity(target) is null)
            {
                throw new ArgumentException(
                    $"Field '{field.Id}' of population '{population.Id}' leads to entity '{target}', which the model does not have.");
            }
        }

        foreach (var field in population.RelationFields)
        {
            if (FindEntity(field.Target) is null)
            {
                throw new ArgumentException(
                    $"Field '{field.Id}' of population '{population.Id}' leads to entity '{field.Target}', which the model does not have.");
            }
        }
    }

    private void CheckAgainstTheOthers(Entity entity)
    {
        foreach (var field in entity.RelationFields)
        {
            if (FindEntity(field.Target) is null)
            {
                throw new ArgumentException(
                    $"Field '{field.Id}' of entity '{entity.Id}' leads to entity '{field.Target}', which the model does not have.");
            }
        }

        foreach (var field in entity.PopulationFields)
        {
            var label = $"Field '{field.Id}' of entity '{entity.Id}'";
            var population = FindPopulation(field.Target)
                ?? throw new ArgumentException($"{label} leads to population '{field.Target}', which the model does not have.");

            // The population's own check, which ran before this one, found its entity.
            var members = FindEntity(population.ComprisedOf)!;
            var back = members.RelationFields.FirstOrDefault(relation => relation.Id == field.Relation)
                ?? throw new ArgumentException(
                    $"{label} names relation field '{field.Relation}', which entity '{members.Id}', the one " +
                    $"population '{population.Id}' is comprised of, does not have.");

            if (back.Target != entity.Id)
            {
                throw new ArgumentException(
                    $"{label} names relation field '{field.Relation}' of entity '{members.Id}', which leads to " +
                    $"entity '{back.Target}' and not back to entity '{entity.Id}'.");
            }
        }
    }
}
