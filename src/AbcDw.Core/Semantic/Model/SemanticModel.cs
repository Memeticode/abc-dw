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
/// It is also where a population is put together. Every entity has its universal population,
/// and every named population has the fields of the universal population of its entity beside
/// its own. <see cref="ResolvePopulation"/> gives a population with all of them, and
/// <see cref="PopulationRefs"/> names every population there is. <see cref="Populations"/>
/// and <see cref="FindPopulation"/> are of the named ones alone.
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

    /// <summary>
    /// The populations that were defined under an ID of their own. The universal population
    /// of an entity is not among them: it is part of its entity.
    /// </summary>
    public IReadOnlyList<Population> Populations { get; init; } = [];

    /// <summary>The entity with an ID, or null when the model has none.</summary>
    public Entity? FindEntity(string id) => Entities.FirstOrDefault(entity => entity.Id == id);

    /// <summary>The named population with an ID, or null when the model has none.</summary>
    public Population? FindPopulation(string id) => Populations.FirstOrDefault(population => population.Id == id);

    /// <summary>
    /// The reference to every population there is: the universal population of each entity,
    /// and then the named populations.
    /// </summary>
    public IEnumerable<PopulationRef> PopulationRefs =>
        Entities.Select(entity => PopulationRef.Universal(entity.Id))
            .Concat(Populations.Select(population => PopulationRef.Named(population.Id)));

    /// <summary>
    /// Puts together the population a reference names: its entity, which of the entity's
    /// things are members, and every field it has, its own and the ones it inherits, with
    /// where each was declared.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The reference names nothing or names both kinds of population, the model has no such
    /// entity or population, or the population is comprised of an entity the model does not have.
    /// </exception>
    public ResolvedPopulation ResolvePopulation(PopulationRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        reference.Check();
        if (reference.UniversalOf is { } entity)
        {
            return new(
                FindEntity(entity)
                    ?? throw new ArgumentException(
                        $"A reference names the universal population of entity '{entity}', which the model does not have."),
                named: null);
        }

        var population = FindPopulation(reference.Population!)
            ?? throw new ArgumentException($"A reference names population '{reference.Population}', which the model does not have.");
        return new(
            FindEntity(population.ComprisedOf)
                ?? throw new ArgumentException(
                    $"Population '{population.Id}' is comprised of entity '{population.ComprisedOf}', which the model does not have."),
            population);
    }

    /// <summary>Checks every entity and population, alone and against the others.</summary>
    /// <exception cref="ArgumentException">
    /// An entity or a population breaks a rule of its own, two of them have the same ID, a
    /// population is comprised of an entity the model does not have, a population has a field
    /// with the ID of one it inherits from the universal population of its entity, a field
    /// leads to an entity or a population the model does not have, a field that leads to a
    /// population names a relation field that the population's entity does not have or that
    /// leads somewhere else, an expression cannot be read or does not give what it stands
    /// for, or something is worked out from itself.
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
    /// Something an expression reads of a population: the population a path goes through, the
    /// field of it the path ends at, and the population that declares that field.
    /// </summary>
    private sealed record PopulationRead(string Population, PopulationRef DeclaredBy, string Field);

    /// <summary>
    /// What an expression reads that is itself worked out: what populations say, and the
    /// fields of entities that an expression works out, each by the words a message names it with.
    /// </summary>
    private sealed record Noted(List<PopulationRead> OfPopulations, List<string> WorkedOutFields);

    /// <summary>A field of an entity, as a message names it.</summary>
    private static string FieldOfEntity(Entity entity, string field) => $"field '{field}' of entity '{entity.Id}'";

    /// <summary>Works out what an expression gives, and notes what it reads that is worked out too.</summary>
    private ExpressionResult Read(Entity about, Expression expression, Noted? reads)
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

                return new() { Kind = value.Kind, Stated = value.Text };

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
    /// members, which is one value for the thing the path started from. What a population
    /// says is what it declares and what it has from the universal population of its entity.
    /// </summary>
    private ExpressionResult Follow(Entity from, IReadOnlyList<string> path, Noted? reads)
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
                if (!isLast)
                {
                    throw new ArgumentException(
                        $"{whole} goes on after field '{id}' of entity '{entity.Id}', which is a value and leads nowhere.");
                }

                // A field that is worked out is what it is declared to be, whatever works it out.
                if (attribute.Expression is not null)
                {
                    reads?.WorkedOutFields.Add(FieldOfEntity(entity, id));
                }

                return new() { Level = ExpressionLevel.Member, Kind = attribute.Kind, Forms = attribute.Forms };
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

                var members = FindEntity(population.ComprisedOf)
                    ?? throw new ArgumentException(
                        $"{whole} cannot be followed: population '{population.Id}' is comprised of entity " +
                        $"'{population.ComprisedOf}', which the model does not have.");
                var resolved = new ResolvedPopulation(members, population);
                if (resolved.FindAttribute(said) is { } total)
                {
                    reads?.OfPopulations.Add(new(population.Id, total.DeclaredBy, said));
                    return new() { Level = ExpressionLevel.Member, Kind = total.Field.Kind, Forms = total.Field.Forms };
                }

                if (resolved.FindRelation(said) is { } thing)
                {
                    reads?.OfPopulations.Add(new(population.Id, thing.DeclaredBy, said));
                    return new() { Level = ExpressionLevel.Member, Entity = thing.Field.Target, Forms = thing.Field.Forms };
                }

                throw new ArgumentException(
                    resolved.FindSegment(said) is not null
                        ? $"{whole} cannot be followed: field '{said}' of population '{population.Id}' is a segment, " +
                          "which each member has, and not something the population says of all its members."
                        : $"{whole} cannot be followed: population '{population.Id}' has no field '{said}'.");
            }

            throw new ArgumentException($"{whole} cannot be followed: entity '{entity.Id}' has no field '{id}'.");
        }

        throw new InvalidOperationException("A path that is not empty ends in one of the cases above.");
    }

    /// <summary>
    /// The way a path comes to in the data: the path with every field on it that an expression
    /// works out as the way to another field put back to that way, however many such fields
    /// follow one another. The country of a line that is worked out as <c>customer.country</c>
    /// is the path <c>customer.country</c>, and the spend of a customer that is worked out as
    /// <c>orders.total-amount</c> is that path.
    /// </summary>
    /// <param name="from">The entity the path starts from.</param>
    /// <param name="path">The path, as it is asked.</param>
    /// <returns>
    /// The way, the kind the field that was asked for is declared to be when an expression
    /// works it out, and the circle when a field is worked out from itself.
    /// </returns>
    /// <remarks>
    /// Only an expression that is a path and nothing else is followed: one that calculates or
    /// compares stays the field it is, which is for whatever reads the way to deal with. What
    /// a population says is where a way ends, so nothing of a population is looked into.
    /// Nothing is checked here: a path that cannot be followed comes back as far as it could
    /// be, with the rest as it was written.
    /// </remarks>
    internal UnfoldedPath Unfold(Entity from, IReadOnlyList<string> path)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(path);
        var steps = new List<string>();
        var underWay = new List<string>();
        ValueKind? declared = null;
        string? circle = null;

        void Walk(Entity entity, IReadOnlyList<string> way)
        {
            for (var at = 0; at < way.Count; at++)
            {
                var id = way[at];
                if (at == way.Count - 1
                    && entity.AttributeFields.FirstOrDefault(field => field.Id == id) is { Expression: FieldExpression formula } worked)
                {
                    var what = FieldOfEntity(entity, id);
                    if (underWay.Contains(what))
                    {
                        circle = $"Nothing can be worked out from itself: {string.Join(", which reads ", underWay.Skip(underWay.IndexOf(what)).Append(what))}.";
                        steps.Add(id);
                        return;
                    }

                    // The field that was asked for is what it is declared to be, whatever it comes to.
                    declared ??= worked.Kind;
                    underWay.Add(what);
                    Walk(entity, formula.Path);
                    underWay.RemoveAt(underWay.Count - 1);
                    return;
                }

                steps.Add(id);
                if (entity.RelationFields.FirstOrDefault(field => field.Id == id) is { } relation && FindEntity(relation.Target) is { } target)
                {
                    entity = target;
                    continue;
                }

                // A value, a field that leads to a population, or no field at all: the rest is as it was written.
                steps.AddRange(way.Skip(at + 1));
                return;
            }
        }

        Walk(from, path);
        return new(steps, declared, circle);
    }

    /// <summary>
    /// Reads every expression the definitions carry, those of the fields of each entity,
    /// those of its universal population, and those of each named population: that each can
    /// be read, that it gives what it stands for, and that nothing is worked out from itself.
    /// </summary>
    private void CheckExpressions()
    {
        // What each thing that is worked out reads, by the words a message names it with, and
        // the ones a definition states, in the order they are read here.
        var readBy = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var stated = new List<string>();
        static string ConditionOf(string population) => $"the condition of population '{population}'";
        static string FieldOf(PopulationRef population, string field) => $"field '{field}' of {population.InWords}";

        // Reads one expression about the things of an entity, and tells what it reads that is worked out too.
        List<string> ReadsOf(Entity about, string what, Expression? expression, Action<ExpressionResult> check)
        {
            var reads = new Noted([], []);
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

            // What a population says of its members is of the ones its condition lets in.
            var read = new List<string>(reads.WorkedOutFields);
            foreach (var each in reads.OfPopulations)
            {
                var asked = FieldOf(PopulationRef.Named(each.Population), each.Field);
                var condition = ConditionOf(each.Population);
                if (each.DeclaredBy.IsUniversal)
                {
                    // A field the population inherits is the one its entity declares, worked
                    // out over the population's members: asked of the population, it reads both.
                    readBy[asked] = [FieldOf(each.DeclaredBy, each.Field), condition];
                }

                read.Add(asked);
                read.Add(condition);
            }

            return read;
        }

        // The segments and the attributes one population declares. Its attributes read its
        // condition too, when it has one to read: a universal population lets every thing in.
        void CheckFields(
            Entity about,
            PopulationRef population,
            IReadOnlyList<PopulationSegmentField> segments,
            IReadOnlyList<PopulationAttributeField> attributes,
            string? condition)
        {
            foreach (var field in segments)
            {
                // A segment may rank the members: it is where it is settled which members there are.
                ReadsOf(about, FieldOf(population, field.Id), field.Expression, result =>
                {
                    var fits = field.Kind is { } kind ? Fits(kind, [], result) : result.Entity == field.Target && result.Forms.Count == 0;
                    if (result.Level is not ExpressionLevel.Member || !fits)
                    {
                        throw new ArgumentException(
                            $"Field '{field.Id}' of {population.InWords} is " +
                            $"{field.Kind?.ToString() ?? $"entity '{field.Target}'"} for each member, and its expression gives " +
                            $"{InWords(result)}.");
                    }
                });
            }

            foreach (var field in attributes)
            {
                var what = FieldOf(population, field.Id);
                var reads = ReadsOf(about, what, field.Expression, result =>
                {
                    if (result.Level is not ExpressionLevel.Set || !Fits(field.Kind, field.Forms, result))
                    {
                        var holds = new ExpressionResult { Kind = field.Kind, Forms = field.Forms }.InWords;
                        throw new ArgumentException(
                            $"Field '{field.Id}' of {population.InWords} is {holds} for all the members together, " +
                            $"and its expression gives {InWords(result)}.");
                    }
                });

                if (condition is not null)
                {
                    reads.Add(condition);
                }

                readBy[what] = reads;
                stated.Add(what);
            }
        }

        // The fields of an entity that are worked out for each one of it. One that states a
        // value is the same for every one, which a field can be. One that is of all of them
        // together is no field of one.
        foreach (var entity in Entities)
        {
            foreach (var field in entity.AttributeFields.Where(field => field.Expression is not null))
            {
                var what = FieldOfEntity(entity, field.Id);
                readBy[what] = ReadsOf(entity, what, field.Expression, result =>
                {
                    if (result.Level is ExpressionLevel.Set || !Fits(field.Kind, field.Forms, result))
                    {
                        var holds = new ExpressionResult { Kind = field.Kind, Forms = field.Forms }.InWords;
                        throw new ArgumentException(
                            $"Field '{field.Id}' of entity '{entity.Id}' is {holds} for each one, and its expression gives " +
                            $"{InWords(result)}.");
                    }

                    if (result.RanksMembers)
                    {
                        throw new ArgumentException(
                            $"The expression of field '{field.Id}' of entity '{entity.Id}' ranks each one among the members of a " +
                            "population, and a field of one thing is the same whichever population the thing is asked in. " +
                            "Say it as a segment of a population instead.");
                    }
                });
                stated.Add(what);
            }
        }

        foreach (var entity in Entities)
        {
            if (entity.UniversalPopulation is { } universal)
            {
                CheckFields(entity, PopulationRef.Universal(entity.Id), universal.SegmentFields, universal.AttributeFields, condition: null);
            }
        }

        foreach (var population in Populations)
        {
            // The population's own check, which ran before this one, found its entity.
            var about = FindEntity(population.ComprisedOf)!;

            var condition = ConditionOf(population.Id);
            readBy[condition] = ReadsOf(about, condition, population.Condition, result =>
            {
                if (result.Level is ExpressionLevel.Set || !result.IsOneValue || result.Kind is not ValueKind.Boolean)
                {
                    throw new ArgumentException(
                        $"The condition of population '{population.Id}' must be true or false for each member, and its " +
                        $"expression gives {InWords(result)}.");
                }

                if (result.RanksMembers)
                {
                    throw new ArgumentException(
                        $"The condition of population '{population.Id}' ranks each member among the others, and it is the " +
                        "condition that says which members there are. A rank is what a segment tells the members apart by.");
                }
            });
            stated.Add(condition);

            CheckFields(about, PopulationRef.Named(population.Id), population.SegmentFields, population.AttributeFields, condition);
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

        // Each circle is told from something a definition states, which is what can be changed.
        foreach (var what in stated)
        {
            Visit(what);
        }
    }

    /// <summary>What an expression gives, with its level, as a message says it.</summary>
    internal static string InWords(ExpressionResult result) => result.Level switch
    {
        ExpressionLevel.Member => $"{result.InWords} for each member",
        ExpressionLevel.Set => $"{result.InWords} for all the members together",
        _ => $"{result.InWords}, the same whatever the member",
    };

    /// <summary>Whether what an expression gives can stand for a field of a kind in a row of forms. An integer is a number too.</summary>
    private static bool Fits(ValueKind kind, IReadOnlyList<ValueForm> forms, ExpressionResult result) =>
        (result.Kind == kind || (kind is ValueKind.Number && result.Kind is ValueKind.Integer))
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
        var entity = FindEntity(population.ComprisedOf)
            ?? throw new ArgumentException(
                $"Population '{population.Id}' is comprised of entity '{population.ComprisedOf}', which the model does not have.");

        // A population has the fields of the universal population of its entity already. It
        // adds to them, and replaces none: all the fields of a population share their IDs.
        if (entity.UniversalPopulation is { } universal)
        {
            var inherited = universal.SegmentFields.Select(field => field.Id)
                .Concat(universal.AttributeFields.Select(field => field.Id))
                .ToHashSet(StringComparer.Ordinal);
            var own = population.SegmentFields.Select(field => field.Id)
                .Concat(population.AttributeFields.Select(field => field.Id))
                .Concat(population.RelationFields.Select(field => field.Id));
            if (own.FirstOrDefault(inherited.Contains) is { } twice)
            {
                throw new ArgumentException(
                    $"Field '{twice}' of population '{population.Id}' has the ID of a field that the universal population " +
                    $"of entity '{entity.Id}' gives every population of that entity. A population adds fields and cannot " +
                    "replace one it inherits: give one of the two another ID.");
            }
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

        foreach (var field in entity.UniversalPopulation?.SegmentFields ?? [])
        {
            if (field.Target is { } target && FindEntity(target) is null)
            {
                throw new ArgumentException(
                    $"Field '{field.Id}' of the universal population of entity '{entity.Id}' leads to entity '{target}', " +
                    "which the model does not have.");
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

/// <summary>A path as the data is reached by it, which <see cref="SemanticModel.Unfold"/> gives.</summary>
/// <param name="Steps">
/// The IDs of the fields to go through, with no field among them that an expression works out
/// as the way to another field: each such field is put back to that way.
/// </param>
/// <param name="DeclaredKind">
/// The kind the field that was asked for is declared to be, when an expression works it out as
/// a way. What is shown for it is of that kind, whatever the way ends at. Null when the path
/// was already the way.
/// </param>
/// <param name="Circle">Why the path has no way, when a field on it is worked out from itself. Null otherwise.</param>
internal sealed record UnfoldedPath(IReadOnlyList<string> Steps, ValueKind? DeclaredKind, string? Circle);
