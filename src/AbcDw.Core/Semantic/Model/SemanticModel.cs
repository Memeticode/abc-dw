namespace AbcDw.Semantic;

/// <summary>
/// The populations of the semantic layer together: the one place where an ID can be looked
/// up, and where what one definition says of another is checked.
/// </summary>
/// <remarks>
/// <para>
/// A population checks what it can tell alone. What takes more than one of them is checked
/// here: that an ID names one population, that what a field leads to is there, and that a
/// field which leads to many entities is truly the other side of a relation field.
/// </para>
/// <para>
/// A population is found by either of its IDs: <see cref="FindByPlural"/> where all of its
/// entities are meant, as a query and a field that leads to many say it, and
/// <see cref="FindBySingular"/> where one of them is, as a relation field says it.
/// </para>
/// <para>
/// It is also what an <see cref="Expression"/> is read against: <see cref="ResultOf"/> follows
/// the fields an expression names and tells what it gives.
/// </para>
/// </remarks>
public sealed class SemanticModel
{
    /// <summary>The populations.</summary>
    public IReadOnlyList<Population> Populations { get; init; } = [];

    /// <summary>The population with a plural ID, such as <c>sales_orders</c>, or null when the model has none.</summary>
    public Population? FindByPlural(string pluralId) => Populations.FirstOrDefault(population => population.PluralId == pluralId);

    /// <summary>The population whose entities go by a singular ID, such as <c>sales_order</c>, or null when the model has none.</summary>
    public Population? FindBySingular(string singularId) => Populations.FirstOrDefault(population => population.SingularId == singularId);

    /// <summary>The population a reference names.</summary>
    /// <exception cref="ArgumentException">The reference names nothing, or the model has no such population.</exception>
    public Population ResolvePopulation(PopulationRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        reference.Check();
        return FindByPlural(reference.Population!)
            ?? throw new ArgumentException($"A reference names {reference.InWords}, which the model does not have.");
    }

    /// <summary>Checks every population, alone and against the others.</summary>
    /// <exception cref="ArgumentException">
    /// A population breaks a rule of its own, an ID of one is an ID of another, a field leads
    /// to a population the model does not have, a field that leads to many entities names a
    /// relation field that the population it leads to does not have or that leads somewhere
    /// else, an expression cannot be read or does not give what it stands for, or something is
    /// worked out from itself.
    /// </exception>
    public void Check()
    {
        // An ID names one population, whether it names all of its entities or one of them. The two IDs of one
        // population can be the same word, as with a series.
        var named = new Dictionary<string, Population>(StringComparer.Ordinal);
        foreach (var population in Populations)
        {
            population.Check();
            foreach (var id in new[] { population.PluralId, population.SingularId }.Distinct(StringComparer.Ordinal))
            {
                if (named.TryGetValue(id, out var other))
                {
                    throw new ArgumentException(
                        id == population.PluralId && id == other.PluralId
                            ? $"The model has more than one population with the ID '{id}'. An ID names one of them."
                            : $"'{id}' is an ID of population '{other.PluralId}' and of population '{population.PluralId}'. An ID names " +
                              "one population, whether it names all of its entities or one of them.");
                }

                named[id] = population;
            }
        }

        foreach (var population in Populations)
        {
            CheckAgainstTheOthers(population);
        }

        CheckExpressions();
    }

    /// <summary>What an expression gives when it is about one entity of a population.</summary>
    /// <param name="about">The population whose entity the expression is about: the fields it names are looked for there first.</param>
    /// <param name="expression">The expression.</param>
    /// <exception cref="ArgumentException">
    /// A path cannot be followed, a stated value does not read as its kind, there is no such
    /// function, or a function does not take what it is given.
    /// </exception>
    public ExpressionResult ResultOf(Population about, Expression expression) => Read(about, expression, reads: null);

    /// <summary>
    /// Something an expression reads of the entities a field leads to: the filter of the field
    /// the path goes through, by the words a message names it with, the field the path ends
    /// at, and the population that declares that field.
    /// </summary>
    private sealed record PopulationRead(string Filter, PopulationRef DeclaredBy, string Field);

    /// <summary>
    /// What an expression reads that is itself worked out: what is said of the entities a field
    /// leads to, the fields of entities that an expression works out, and what else a
    /// population says of all its entities, each by the words a message names it with.
    /// </summary>
    private sealed record Noted(List<PopulationRead> OfPopulations, List<string> WorkedOutFields);

    /// <summary>The filter of a field that leads to many entities, as a message names it.</summary>
    private static string FilterOf(Population population, string field) => $"the filter of field '{field}' of entity '{population.SingularId}'";

    /// <summary>A field of an entity, as a message names it.</summary>
    private static string FieldOfEntity(Population population, string field) => $"field '{field}' of entity '{population.SingularId}'";

    /// <summary>Something a population says of all its entities, as a message names it.</summary>
    private static string FieldOfPopulation(PopulationRef population, string field) => $"field '{field}' of {population.InWords}";

    /// <summary>Works out what an expression gives, and notes what it reads that is worked out too.</summary>
    /// <param name="ofAll">
    /// The ID of the attribute whose expression it is, where the expression says something of
    /// all the entities of the population together. A name that stands outside every function
    /// that makes one of many is then another attribute of the population, where it has one of
    /// that ID (<see cref="Population.FindAttributeNamed"/>): one value for all the entities, as
    /// the expression itself gives. What such a function is applied to is about one entity,
    /// and a name there is a field of the entity, as everywhere else. Null for an expression
    /// about one entity.
    /// </param>
    private ExpressionResult Read(Population about, Expression expression, Noted? reads, string? ofAll = null)
    {
        ArgumentNullException.ThrowIfNull(about);
        ArgumentNullException.ThrowIfNull(expression);
        switch (expression)
        {
            case FieldExpression { Path: [var said] } when ofAll is not null && about.FindAttributeNamed(said, within: ofAll) is { } attribute:
                // What the other attribute is declared to be, whatever works it out.
                reads?.WorkedOutFields.Add(FieldOfPopulation(about.Reference, said));
                return new() { Level = ExpressionLevel.Set, Kind = attribute.Kind, Forms = attribute.Forms };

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
                return function.Gives(applied.Arguments.Select(argument => Read(about, argument, reads, function.IsOfMany ? null : ofAll)).ToArray());

            default:
                throw new ArgumentException("The expression holds a kind of piece that does not exist.");
        }
    }

    /// <summary>
    /// Goes from an entity through the fields a path names, and tells what is at its end. A
    /// relation field leads on to the fields of the entity it leads to. A field that leads to
    /// many entities leads on to one thing only: something their population says of all of
    /// them together, which is one value for the entity the path started from, worked out
    /// over the entities the field leads to.
    /// </summary>
    private ExpressionResult Follow(Population from, IReadOnlyList<string> path, Noted? reads)
    {
        if (path.Count == 0)
        {
            throw new ArgumentException("A path names at least one field.");
        }

        var whole = $"The path '{string.Join('.', path)}'";
        var population = from;
        for (var step = 0; step < path.Count; step++)
        {
            var id = path[step];
            var isLast = step == path.Count - 1;

            if (population.EntityAttributeFields.FirstOrDefault(field => field.Id == id) is { } attribute)
            {
                if (!isLast)
                {
                    throw new ArgumentException(
                        $"{whole} goes on after field '{id}' of entity '{population.SingularId}', which is a value and leads nowhere.");
                }

                // A field that is worked out is what it is declared to be, whatever works it out.
                if (attribute.Expression is not null)
                {
                    reads?.WorkedOutFields.Add(FieldOfEntity(population, id));
                }

                return new() { Level = ExpressionLevel.Member, Kind = attribute.Kind, Forms = attribute.Forms };
            }

            if (population.EntityRelationFields.FirstOrDefault(field => field.Id == id) is { } relation)
            {
                var target = FindBySingular(relation.Target)
                    ?? throw new ArgumentException(
                        $"{whole} cannot be followed: field '{id}' of entity '{population.SingularId}' leads to entity " +
                        $"'{relation.Target}', which the model does not have.");
                if (isLast)
                {
                    return new() { Level = ExpressionLevel.Member, Entity = target.SingularId };
                }

                population = target;
                continue;
            }

            if (population.EntityPopulationFields.FirstOrDefault(field => field.Id == id) is { } many)
            {
                var members = FindByPlural(many.Target)
                    ?? throw new ArgumentException(
                        $"{whole} cannot be followed: field '{id}' of entity '{population.SingularId}' leads to population " +
                        $"'{many.Target}', which the model does not have.");
                if (isLast)
                {
                    throw new ArgumentException(
                        $"{whole} ends at field '{id}' of entity '{population.SingularId}', which leads to a population. Go on to " +
                        $"something {members.Reference.InWords} says of all its members.");
                }

                var said = path[step + 1];
                if (step + 2 < path.Count)
                {
                    throw new ArgumentException(
                        $"{whole} goes on after field '{said}' of {members.Reference.InWords}. What a population says " +
                        "of all its members is where a path ends.");
                }

                if (members.FindAttribute(said) is { } total)
                {
                    reads?.OfPopulations.Add(new(FilterOf(population, id), members.Reference, said));
                    return new() { Level = ExpressionLevel.Member, Kind = total.Kind, Forms = total.Forms };
                }

                throw new ArgumentException(
                    members.FindSegment(said) is not null
                        ? $"{whole} cannot be followed: field '{said}' of {members.Reference.InWords} is a segment, " +
                          "which each member has, and not something the population says of all its members."
                        : $"{whole} cannot be followed: {members.Reference.InWords} has no field '{said}'.");
            }

            throw new ArgumentException($"{whole} cannot be followed: entity '{population.SingularId}' has no field '{id}'.");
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
    /// <param name="from">The population whose entity the path starts from.</param>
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
    internal UnfoldedPath Unfold(Population from, IReadOnlyList<string> path)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(path);
        var steps = new List<string>();
        var underWay = new List<string>();
        ValueKind? declared = null;
        string? circle = null;

        void Walk(Population population, IReadOnlyList<string> way)
        {
            for (var at = 0; at < way.Count; at++)
            {
                var id = way[at];
                if (at == way.Count - 1
                    && population.EntityAttributeFields.FirstOrDefault(field => field.Id == id) is { Expression: FieldExpression formula } worked)
                {
                    var what = FieldOfEntity(population, id);
                    if (underWay.Contains(what))
                    {
                        circle = $"Nothing can be worked out from itself: {string.Join(", which reads ", underWay.Skip(underWay.IndexOf(what)).Append(what))}.";
                        steps.Add(id);
                        return;
                    }

                    // The field that was asked for is what it is declared to be, whatever it comes to.
                    declared ??= worked.Kind;
                    underWay.Add(what);
                    Walk(population, formula.Path);
                    underWay.RemoveAt(underWay.Count - 1);
                    return;
                }

                steps.Add(id);
                if (population.EntityRelationFields.FirstOrDefault(field => field.Id == id) is { } relation && FindBySingular(relation.Target) is { } target)
                {
                    population = target;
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
    /// Reads every expression the definitions carry, those of the entity fields of each
    /// population, the filters of its fields that lead to many entities, and those of its
    /// population fields: that each can be read, that it gives what it stands for, and that
    /// nothing is worked out from itself.
    /// </summary>
    private void CheckExpressions()
    {
        // What each entity that is worked out reads, by the words a message names it with, and
        // the ones a definition states, in the order they are read here.
        var readBy = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var stated = new List<string>();
        static string FieldOf(PopulationRef population, string field) => FieldOfPopulation(population, field);

        // Reads one expression about the entities of a population, and tells what it reads that is worked out too.
        List<string> ReadsOf(Population about, string what, Expression? expression, Action<ExpressionResult> check, string? ofAll = null)
        {
            var reads = new Noted([], []);
            if (expression is not null)
            {
                ExpressionResult result;
                try
                {
                    result = Read(about, expression, reads, ofAll);
                }
                catch (ArgumentException refusal)
                {
                    throw new ArgumentException($"The expression of {what} cannot be read. {refusal.Message}");
                }

                check(result);
            }

            // What is said of the entities a field leads to is of the ones the filter of the field lets in.
            var read = new List<string>(reads.WorkedOutFields);
            foreach (var each in reads.OfPopulations)
            {
                read.Add(FieldOf(each.DeclaredBy, each.Field));
                read.Add(each.Filter);
            }

            return read;
        }

        // The segments and the attributes a population says of all its entities.
        void CheckFields(Population about)
        {
            var population = about.Reference;
            foreach (var field in about.PopulationSegmentFields)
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

            foreach (var field in about.PopulationAttributeFields)
            {
                var what = FieldOf(population, field.Id);
                var reads = ReadsOf(
                    about, what, field.Expression,
                    result =>
                    {
                        if (result.Level is not ExpressionLevel.Set || !Fits(field.Kind, field.Forms, result))
                        {
                            var holds = new ExpressionResult { Kind = field.Kind, Forms = field.Forms }.InWords;
                            throw new ArgumentException(
                                $"Field '{field.Id}' of {population.InWords} is {holds} for all the members together, " +
                                $"and its expression gives {InWords(result)}.");
                        }
                    },
                    ofAll: field.Id);

                readBy[what] = reads;
                stated.Add(what);
            }
        }

        // The fields of an entity that are worked out for each one. One that states a value is
        // the same for every one, which a field can be. One that is of all of them together is
        // no field of one.
        foreach (var population in Populations)
        {
            foreach (var field in population.EntityAttributeFields.Where(field => field.Expression is not null))
            {
                var what = FieldOfEntity(population, field.Id);
                readBy[what] = ReadsOf(population, what, field.Expression, result =>
                {
                    if (result.Level is ExpressionLevel.Set || !Fits(field.Kind, field.Forms, result))
                    {
                        var holds = new ExpressionResult { Kind = field.Kind, Forms = field.Forms }.InWords;
                        throw new ArgumentException(
                            $"Field '{field.Id}' of entity '{population.SingularId}' is {holds} for each one, and its expression gives " +
                            $"{InWords(result)}.");
                    }

                    if (result.RanksMembers)
                    {
                        throw new ArgumentException(
                            $"The expression of field '{field.Id}' of entity '{population.SingularId}' ranks each one among the members of a " +
                            "population, and a field of one thing is the same whichever population the thing is asked in. " +
                            "Say it as a segment of a population instead.");
                    }
                });
                stated.Add(what);
            }
        }

        // The filter of a field that leads to many entities is about one of those, and says which of them the field
        // leads to. The population's own check against the others, which ran before this one, found what it leads to.
        foreach (var population in Populations)
        {
            foreach (var field in population.EntityPopulationFields.Where(field => field.Filter is not null))
            {
                var what = FilterOf(population, field.Id);
                readBy[what] = ReadsOf(FindByPlural(field.Target)!, what, field.Filter, result =>
                {
                    if (result.Level is ExpressionLevel.Set || !result.IsOneValue || result.Kind is not ValueKind.Boolean)
                    {
                        throw new ArgumentException(
                            $"The filter of field '{field.Id}' of entity '{population.SingularId}' must be true or false for each thing the " +
                            $"field leads to, and its expression gives {InWords(result)}.");
                    }

                    if (result.RanksMembers)
                    {
                        throw new ArgumentException(
                            $"The filter of field '{field.Id}' of entity '{population.SingularId}' ranks each thing among the others, and it " +
                            "is the filter that says which things there are. A rank is what a segment tells the members apart by.");
                    }
                });
                stated.Add(what);
            }
        }

        foreach (var population in Populations)
        {
            CheckFields(population);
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

    private void CheckAgainstTheOthers(Population population)
    {
        foreach (var field in population.EntityRelationFields)
        {
            if (FindBySingular(field.Target) is null)
            {
                throw new ArgumentException(
                    $"Field '{field.Id}' of entity '{population.SingularId}' leads to entity '{field.Target}', which the model does not have.");
            }
        }

        foreach (var field in population.PopulationSegmentFields)
        {
            if (field.Target is { } target && FindBySingular(target) is null)
            {
                throw new ArgumentException(
                    $"Field '{field.Id}' of population '{population.PluralId}' leads to entity '{target}', " +
                    "which the model does not have.");
            }
        }

        foreach (var field in population.EntityPopulationFields)
        {
            var label = $"Field '{field.Id}' of entity '{population.SingularId}'";
            var members = FindByPlural(field.Target)
                ?? throw new ArgumentException($"{label} leads to population '{field.Target}', which the model does not have.");
            var back = members.EntityRelationFields.FirstOrDefault(relation => relation.Id == field.Relation)
                ?? throw new ArgumentException(
                    $"{label} names relation field '{field.Relation}', which entity '{members.SingularId}', the one it leads to, does not have.");

            if (back.Target != population.SingularId)
            {
                throw new ArgumentException(
                    $"{label} names relation field '{field.Relation}' of entity '{members.SingularId}', which leads to " +
                    $"entity '{back.Target}' and not back to entity '{population.SingularId}'.");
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
