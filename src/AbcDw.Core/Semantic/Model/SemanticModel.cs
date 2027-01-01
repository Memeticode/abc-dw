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
    /// function or operation, or one does not take what it is given. Where what is wrong has
    /// a place in the expression, it is an <see cref="ExpressionException"/>, which says the
    /// place and what to write there instead.
    /// </exception>
    public ExpressionResult ResultOf(Population about, Expression expression)
    {
        ArgumentNullException.ThrowIfNull(about);
        ArgumentNullException.ThrowIfNull(expression);
        return Read(new(about, IsOfAll: false, Field: null, Within: null, Reads: null, Whole: expression), expression);
    }

    /// <summary>
    /// What an expression gives when it is about all the members of a population at hand, as
    /// the expression of an attribute or of a subset is. There <c>members()</c> stands for
    /// those members, and a name that stands outside every pair of brackets that is about one
    /// entity is another attribute of the population.
    /// </summary>
    /// <param name="about">The population whose members the expression is about.</param>
    /// <param name="expression">The expression.</param>
    /// <exception cref="ArgumentException">As <see cref="ResultOf"/> refuses.</exception>
    public ExpressionResult ResultOfAll(Population about, Expression expression)
    {
        ArgumentNullException.ThrowIfNull(about);
        ArgumentNullException.ThrowIfNull(expression);
        return Read(new(about, IsOfAll: true, Field: null, Within: null, Reads: null, Whole: expression), expression, mayBeMany: true);
    }

    /// <summary>
    /// Something an expression reads of many entities: what says which entities a field leads
    /// to, where a field leads to them, and what their population says of all its members,
    /// where something is read of that, each by the words a message names it with.
    /// </summary>
    /// <param name="Led">The field that leads to them, where an expression works it out. Null where a relation field leads back, or no field leads to them.</param>
    /// <param name="Said">What their population says of all its members that is read. Null where the entities themselves are all that is read.</param>
    private sealed record PopulationRead(string? Led, string? Said);

    /// <summary>
    /// What an expression reads that is itself worked out: what is said of the entities a field
    /// leads to, the fields of entities that an expression works out, and what else a
    /// population says of all its entities, each by the words a message names it with.
    /// </summary>
    private sealed record Noted(List<PopulationRead> OfPopulations, List<string> WorkedOutFields);

    /// <summary>
    /// How an expression is read: against which population, and whether it is about one of its
    /// entities or about all its members at hand.
    /// </summary>
    /// <param name="About">The population.</param>
    /// <param name="IsOfAll">
    /// Whether the expression says something of all the members at hand, as the expression of
    /// an attribute or of a subset does. There <c>members()</c> is those members, and a name
    /// that stands alone is another attribute of the population, where it has one of that ID
    /// (<see cref="Population.FindAttributeNamed"/>). Otherwise it is about one entity, and a
    /// name is a field of the entity.
    /// </param>
    /// <param name="Field">The ID of the population field whose expression it is, when it is the expression of one.</param>
    /// <param name="Within">The operation between whose brackets it stands, when that is what makes it about one entity.</param>
    /// <param name="Reads">Where what it reads that is itself worked out is noted, or null when nobody asks.</param>
    /// <param name="Whole">The whole expression, in which a refusal says where it is.</param>
    private sealed record Reading(Population About, bool IsOfAll, string? Field, string? Within, Noted? Reads, Expression Whole);

    /// <summary>A field of an entity, as a message names it.</summary>
    private static string FieldOfEntity(Population population, string field) => $"field '{field}' of entity '{population.SingularId}'";

    /// <summary>Something a population says of all its entities, as a message names it.</summary>
    private static string FieldOfPopulation(PopulationRef population, string field) => $"field '{field}' of {population.InWords}";

    /// <summary>A piece as it is written, for a message. Null when it cannot be written.</summary>
    private static string? Written(Expression piece)
    {
        try
        {
            return ExpressionText.Write(piece);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// A refusal that says where in the expression it is, and what to write there instead
    /// when one thing would put it right.
    /// </summary>
    /// <param name="from">The piece the place starts at.</param>
    /// <param name="through">The piece the place ends with, when that is another one.</param>
    /// <param name="suggestion">What to write in place of those characters, or null.</param>
    private static ExpressionException Refuse(
        Reading reading, string code, string why, Expression from, Expression? through = null, string? suggestion = null)
    {
        var first = ExpressionText.Locate(reading.Whole, from);
        var last = through is null ? first : ExpressionText.Locate(reading.Whole, through);
        ExpressionSpan? place = first is { } start && last is { } end
            ? new ExpressionSpan(start.Start, end.Start + end.Length - start.Start)
            : null;
        return Refuse(code, why, place, suggestion);
    }

    /// <summary>A refusal with its place, or with none where no place can be told: a correction is of a place, so there is none then either.</summary>
    private static ExpressionException Refuse(string code, string why, ExpressionSpan? at, string? suggestion) =>
        at is { } place
            ? new(new(code, $"{why} (At character {place.Start + 1}.)", place.Start, place.Length, suggestion))
            : new(new(code, why));

    /// <summary>
    /// Where one step of a way of fields stands in the expression: the step itself, or the
    /// whole way where its steps were not written right after one another.
    /// </summary>
    private static ExpressionSpan? StepOf(Reading reading, FieldExpression field, int step)
    {
        if (ExpressionText.Locate(reading.Whole, field) is not { } way)
        {
            return null;
        }

        return way.Length == field.Path.Sum(each => each.Length) + field.Path.Count - 1
            ? new(way.Start + field.Path.Take(step).Sum(each => each.Length + 1), field.Path[step].Length)
            : way;
    }

    /// <summary>What a row of operations and of fields read off many entities starts from: the piece that stands first.</summary>
    private static Expression StartOf(Expression expression) => expression switch
    {
        OperationExpression done => StartOf(done.Receiver),
        FieldExpression { Receiver: { } of } => StartOf(of),
        _ => expression,
    };

    /// <summary>The population a result gives many entities of.</summary>
    private Population ManyOf(ExpressionResult many, Population about) =>
        about.PluralId == many.Population
            ? about
            : FindByPlural(many.Population!) ?? throw new ArgumentException($"The model has no population '{many.Population}'.");

    /// <summary>Works out what an expression gives, and notes what it reads that is worked out too.</summary>
    /// <param name="reading">Which population it is read against, and whether it is about one of its entities or all its members at hand.</param>
    /// <param name="expression">The expression, or a piece of one.</param>
    /// <param name="mayBeMany">
    /// Whether a way of fields may end at many entities: it may where an operation is done
    /// with them, where something is read off them, and where the expression says which
    /// entities a subset holds. Everywhere else a way ends at a value or at one entity, and
    /// one that ends at many is told how to go on.
    /// </param>
    private ExpressionResult Read(Reading reading, Expression expression, bool mayBeMany = false)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var about = reading.About;
        switch (expression)
        {
            case FieldExpression { Receiver: null } field:
                if (reading.IsOfAll && field.Path is [var said] && about.FindAttributeNamed(said, within: reading.Field ?? "") is { } attribute)
                {
                    // What the other attribute is declared to be, whatever works it out.
                    reading.Reads?.WorkedOutFields.Add(FieldOfPopulation(about.Reference, said));
                    return new() { Level = ExpressionLevel.Set, Kind = attribute.Kind, Forms = attribute.Forms };
                }

                // Some of the members are taken of members that are written out: nothing else stands for the members at hand.
                if (reading.IsOfAll && field.Path is [var subset, ..] && about.FindSubset(subset) is not null)
                {
                    var way = string.Join('.', field.Path);
                    throw Refuse(
                        reading, ExpressionDiagnosticCode.SubsetWithoutMembers,
                        $"'{subset}' is a subset of {about.Reference.InWords}: some of its members. Say which members it is taken of, " +
                        $"as in members().{way}.",
                        field, suggestion: $"members().{way}");
                }

                return Follow(reading, field, mayBeMany);

            case FieldExpression field:
                return ReadOff(reading, field, mayBeMany);

            case ValueExpression value:
                if (!Enum.IsDefined(value.Kind) || !ValueText.Reads(value.Kind, value.Text))
                {
                    throw new ArgumentException(
                        $"'{value.Text}' does not read as a value of kind {value.Kind}. Write {ValueText.WritingOf(value.Kind)}.");
                }

                return new() { Kind = value.Kind, Stated = value.Text };

            case MembersExpression members:
                if (!reading.IsOfAll)
                {
                    var leads = about.EntityPopulationFields.FirstOrDefault()?.Id;
                    var instead = leads is null ? "" : $" What that entity leads to is written by the field that leads there, as in {leads}.count().";
                    throw Refuse(
                        reading, ExpressionDiagnosticCode.MembersOutOfPlace,
                        reading.Within is { } within
                            ? $"members() cannot stand between the brackets of '{within}': what stands there is about one entity of " +
                              $"{about.Reference.InWords}, and not about the members at hand.{instead}"
                            : "members() stands for the members a population says something of, in the expression of an attribute or of a " +
                              $"subset. This expression is about one entity of {about.Reference.InWords}.{instead}",
                        members);
                }

                return new() { Level = ExpressionLevel.Set, Population = about.PluralId };

            case OperationExpression done:
                return Done(reading, done);

            case FunctionExpression applied:
                return Applied(reading, applied);

            default:
                throw new ArgumentException("The expression holds a kind of piece that does not exist.");
        }
    }

    /// <summary>What a function gives for what it is applied to.</summary>
    private ExpressionResult Applied(Reading reading, FunctionExpression applied)
    {
        if (ExpressionFunction.Find(applied.Function) is not { } function)
        {
            // What is done with many entities is no function: it is written after them.
            throw ExpressionOperation.Find(applied.Function) is null
                ? new ArgumentException($"There is no function '{applied.Function}'.")
                : ImplicitMembers(reading, applied);
        }

        // The brackets of a function change nothing about what a name is: only those of an operation are about one entity.
        var arguments = applied.Arguments.Select(argument => Read(reading, argument, mayBeMany: function.IsOfMany)).ToArray();
        if (function.IsOfMany && arguments is [{ Population: not null } many, ..])
        {
            var given = Written(applied.Arguments[0]);
            var counts = applied.Function is "count" && applied.Arguments.Count == 1 && given is not null;
            throw Refuse(
                reading, ExpressionDiagnosticCode.ManyEntitiesInAFunction,
                $"The function '{applied.Function}' is applied to a list or a map, and was given {many.InWords}. What is done " +
                "with many entities is written after them" +
                (given is null
                    ? "."
                    : counts
                        ? $": {given}.count()."
                        : $", with what each of them has between its brackets: {given}.{applied.Function}(...)."),
                applied, suggestion: counts ? $"{given}.count()" : null);
        }

        // A function that makes one of many is of the values a list or a map holds. Applied to nothing, or to one value
        // of each entity, it was how the members at hand were counted and added up before a formula said which
        // entities it is of: that is refused, with what to write instead.
        var gives = function.Gives(arguments);
        return function.IsOfMany && (arguments.Length == 0 || arguments[0].Forms.Count == 0)
            ? throw ImplicitMembers(reading, applied)
            : gives;
    }

    /// <summary>
    /// The refusal of an aggregate that does not say which members it is of, with what to
    /// write instead where the members at hand are what it means.
    /// </summary>
    private static ExpressionException ImplicitMembers(Reading reading, FunctionExpression applied)
    {
        var written = Written(applied);
        var named = written ?? $"'{applied.Function}'";
        var taken = written?[applied.Function.Length..];
        if (reading.IsOfAll && taken is not null)
        {
            var explicitly = $"members().{applied.Function}{taken}";
            return Refuse(
                reading, ExpressionDiagnosticCode.ImplicitMembers,
                $"{named} does not say which members it is of. The members at hand are written out, as in {explicitly}.",
                applied, suggestion: explicitly);
        }

        var leads = reading.About.EntityPopulationFields.FirstOrDefault()?.Id;
        return Refuse(
            reading, ExpressionDiagnosticCode.ImplicitMembers,
            $"{named} does not say which entities it is of. What stands here is about one entity of " +
            $"{reading.About.Reference.InWords}, so they are the entities a field of it leads to" +
            (leads is null || taken is null ? "." : $", as in {leads}.{applied.Function}{taken}."),
            applied);
    }

    /// <summary>What an operation gives for the entities it is done with and what it takes.</summary>
    private ExpressionResult Done(Reading reading, OperationExpression done)
    {
        var many = Read(reading, done.Receiver, mayBeMany: true);
        if (many.Population is null)
        {
            throw Refuse(
                reading, ExpressionDiagnosticCode.NotManyEntities,
                $"'{done.Operation}' is done with many entities, and {Written(done.Receiver) ?? "what stands before it"} gives " +
                $"{InWords(many)}.",
                done);
        }

        var members = ManyOf(many, reading.About);
        if (ExpressionOperation.Find(done.Operation) is not { } operation)
        {
            // Something the population says of its members is written without brackets.
            if (done.Arguments.Count == 0 && (members.FindAttribute(done.Operation) is not null || members.FindSubset(done.Operation) is not null))
            {
                throw Refuse(
                    reading, ExpressionDiagnosticCode.UnknownOperation,
                    $"'{done.Operation}' is something {members.Reference.InWords} says of all its members, and no operation: it is " +
                    "written without brackets.",
                    done, suggestion: done.Operation);
            }

            throw Refuse(
                reading, ExpressionDiagnosticCode.UnknownOperation,
                $"There is no operation '{done.Operation}'. What is done with many entities is " +
                $"{string.Join(", ", ExpressionOperation.All.Select(each => each.Id))}." +
                (ExpressionFunction.Find(done.Operation) is null
                    ? ""
                    : $" '{done.Operation}' is a function, which is written before its brackets, with everything it takes between them."),
                done);
        }

        // What an operation takes is about one of the entities it is done with: a name there is a field of that one.
        var one = reading with { About = members, IsOfAll = false, Field = null, Within = done.Operation };
        var arguments = done.Arguments.Select(argument => Read(one, argument)).ToArray();
        try
        {
            return operation.Gives(many, arguments);
        }
        catch (ArgumentException refusal) when (refusal is not ExpressionException)
        {
            throw Refuse(reading, ExpressionDiagnosticCode.InvalidOperation, refusal.Message, done.Arguments is [var only] ? only : done);
        }
    }

    /// <summary>
    /// Reads a field that is read off many entities an expression gives: something their
    /// population says of all its members.
    /// </summary>
    private ExpressionResult ReadOff(Reading reading, FieldExpression field, bool mayBeMany)
    {
        if (field.Path.Count == 0)
        {
            throw new ArgumentException("A path names at least one field.");
        }

        var receiver = field.Receiver!;
        if (receiver is FieldExpression)
        {
            throw Refuse(
                reading, ExpressionDiagnosticCode.FieldOfAField,
                "A field that is read off another field is one way of fields: it is said as one field, with every step in its path.",
                field);
        }

        var many = Read(reading, receiver, mayBeMany: true);
        if (many.Population is null)
        {
            throw Refuse(
                reading, ExpressionDiagnosticCode.NotManyEntities,
                $"'{field.Path[0]}' is read off many entities, as something their population says of all its members, and " +
                $"{Written(receiver) ?? "what stands before it"} gives {InWords(many)}.",
                field);
        }

        // One spelling: what is said of the members at hand is said by its name alone.
        var members = ManyOf(many, reading.About);
        if (receiver is MembersExpression && field.Path is [var only] && members.FindAttribute(only) is not null)
        {
            throw Refuse(
                reading, ExpressionDiagnosticCode.AttributeOfMembers,
                $"'{only}' is said of the members at hand as it stands: members().{only} is {only}, and is written that way.",
                receiver, field, suggestion: only);
        }

        return Said(reading, field, members, many.Level, from: 0, led: null, mayBeMany);
    }

    /// <summary>
    /// Goes on from many entities through what their population says of all its members: any
    /// number of its subsets, each of which takes some of the entities, and then at most one
    /// attribute, which is one value worked out over the entities that are left, and where
    /// the way ends.
    /// </summary>
    /// <param name="field">The field whose way it is.</param>
    /// <param name="members">The population of the entities.</param>
    /// <param name="level">The level the entities are at: each member's, or the members at hand.</param>
    /// <param name="from">The step of the way to go on from.</param>
    /// <param name="led">The field that led to them, as a message names it, where an expression works out which entities it leads to. Null where a relation field leads back, or no field led to them.</param>
    /// <param name="mayBeMany">Whether the way may end at many entities.</param>
    private ExpressionResult Said(
        Reading reading, FieldExpression field, Population members, ExpressionLevel? level, int from, string? led, bool mayBeMany)
    {
        var whole = $"The path '{(field.Receiver is null ? string.Join('.', field.Path) : Written(field) ?? string.Join('.', field.Path))}'";
        var all = members.Reference.InWords;
        for (var step = from; step < field.Path.Count; step++)
        {
            var id = field.Path[step];
            if (members.FindSubset(id) is not null)
            {
                // Some of the same entities: what comes next is said of those.
                reading.Reads?.OfPopulations.Add(new(led, FieldOfPopulation(members.Reference, id)));
                continue;
            }

            if (members.FindAttribute(id) is { } total)
            {
                if (step < field.Path.Count - 1)
                {
                    throw new ArgumentException(
                        $"{whole} goes on after field '{id}' of {all}. What a population says " +
                        "of all its members is where a path ends.");
                }

                reading.Reads?.OfPopulations.Add(new(led, FieldOfPopulation(members.Reference, id)));
                return new() { Level = level, Kind = total.Kind, Forms = total.Forms };
            }

            if (members.FindSegment(id) is not null)
            {
                throw new ArgumentException(
                    $"{whole} cannot be followed: field '{id}' of {all} is a segment, " +
                    "which each member has, and not something the population says of all its members.");
            }

            // A field of each entity has no one value for many of them.
            var each = members.EntityAttributeFields.FirstOrDefault(found => found.Id == id);
            var leadsOn = members.EntityRelationFields.Any(found => found.Id == id) || members.EntityPopulationFields.Any(found => found.Id == id);
            if (each is not null || leadsOn)
            {
                var before = step > 0
                    ? Written(new FieldExpression { Receiver = field.Receiver, Path = [.. field.Path.Take(step)] })
                    : Written(field.Receiver!);
                var reduce = each is { IsSingle: true, Kind: ValueKind.Integer or ValueKind.Number } ? $"sum({id})" : null;
                throw Refuse(
                    ExpressionDiagnosticCode.ManyValues,
                    $"'{id}' is a field of each entity of {all}, and what stands before it gives many of them, so it has no one " +
                    $"value there. Go on to something {all} says of all its members" +
                    (leadsOn
                        ? ". Going on from many entities to what each of them leads to is not something an expression does yet."
                        : reduce is null || before is null
                            ? ", or make one value of what each has with an operation."
                            : $", or make one value of what each has, as in {before}.{reduce}."),
                    StepOf(reading, field, step), reduce);
            }

            throw new ArgumentException($"{whole} cannot be followed: {all} has no field '{id}'.");
        }

        // The way ends at many entities: those a field leads to, or some of them.
        if (!mayBeMany)
        {
            throw new ArgumentException(
                $"{whole} ends at field '{field.Path[^1]}' of {all}, which is some of its members. Go on to " +
                $"something {all} says of all its members.");
        }

        if (from == field.Path.Count && led is not null)
        {
            reading.Reads?.OfPopulations.Add(new(led, null));
        }

        return new() { Level = level, Population = members.PluralId };
    }

    /// <summary>
    /// Goes from an entity through the fields a path names, and tells what is at its end. A
    /// relation field leads on to the fields of the entity it leads to. A field that leads to
    /// many entities leads on to what their population says of all of them together: some of
    /// them, and then one value for the entity the path started from, worked out over the
    /// entities the field leads to.
    /// </summary>
    private ExpressionResult Follow(Reading reading, FieldExpression field, bool mayBeMany)
    {
        var path = field.Path;
        if (path.Count == 0)
        {
            throw new ArgumentException("A path names at least one field.");
        }

        var whole = $"The path '{string.Join('.', path)}'";
        var population = reading.About;
        for (var step = 0; step < path.Count; step++)
        {
            var id = path[step];
            var isLast = step == path.Count - 1;

            if (population.EntityAttributeFields.FirstOrDefault(each => each.Id == id) is { } attribute)
            {
                if (!isLast)
                {
                    throw new ArgumentException(
                        $"{whole} goes on after field '{id}' of entity '{population.SingularId}', which is a value and leads nowhere.");
                }

                // A field that is worked out is what it is declared to be, whatever works it out.
                if (attribute.Expression is not null)
                {
                    reading.Reads?.WorkedOutFields.Add(FieldOfEntity(population, id));
                }

                return new() { Level = ExpressionLevel.Member, Kind = attribute.Kind, Forms = attribute.Forms };
            }

            if (population.EntityRelationFields.FirstOrDefault(each => each.Id == id) is { } relation)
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

            if (population.EntityPopulationFields.FirstOrDefault(each => each.Id == id) is { } many)
            {
                var members = FindByPlural(many.Target)
                    ?? throw new ArgumentException(
                        $"{whole} cannot be followed: field '{id}' of entity '{population.SingularId}' leads to population " +
                        $"'{many.Target}', which the model does not have.");
                if (isLast && !mayBeMany)
                {
                    throw new ArgumentException(
                        $"{whole} ends at field '{id}' of entity '{population.SingularId}', which leads to a population. Go on to " +
                        $"something {members.Reference.InWords} says of all its members.");
                }

                // What is read of the entities is of all that lead back, where a relation field leads back, which reads
                // nothing that is worked out, and of those its expression gives, where one works the field out.
                var led = many.Expression is null ? null : FieldOfEntity(population, id);
                return Said(reading, field, members, ExpressionLevel.Member, step + 1, led, mayBeMany);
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
                    && population.EntityAttributeFields.FirstOrDefault(field => field.Id == id) is { Expression: FieldExpression { Receiver: null } formula } worked)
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
    /// A field that leads to many with every field it is worked out from, the nearest first:
    /// the field itself, the field of the same entity its expression starts from, the field
    /// that one starts from, and so on to the one that leads back by a relation field. The
    /// open orders of a customer, worked out as <c>orders.open-orders</c>, are followed by
    /// its orders.
    /// </summary>
    /// <remarks>
    /// A field that leads back by a relation field is alone. So is one whose expression
    /// starts from no such field of its own entity, which a model that was checked does not
    /// hold, and a field that is worked out from itself is followed once round and no further.
    /// </remarks>
    /// <param name="owner">The population whose entity has the field.</param>
    /// <param name="many">The field.</param>
    internal static IReadOnlyList<EntityPopulationField> ChainOf(Population owner, EntityPopulationField many)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(many);
        var chain = new List<EntityPopulationField> { many };
        while (chain[^1].Expression is { } formula
               && StartOf(formula) is FieldExpression { Receiver: null, Path: [var first, ..] }
               && owner.EntityPopulationFields.FirstOrDefault(each => each.Id == first) is { } source
               && chain.All(each => each.Id != source.Id))
        {
            chain.Add(source);
        }

        return chain;
    }

    /// <summary>
    /// Whether what a population says of all its members is how many there are, of all of
    /// them or of those an expression takes: a number whichever members are asked, zero where
    /// there are none. A count that is written out is one, and so is what stands for one:
    /// another attribute of the population that is a count, by its name alone or read off
    /// some of the members.
    /// </summary>
    /// <param name="members">The population that says it.</param>
    /// <param name="attribute">What it says.</param>
    internal static bool IsCount(Population members, PopulationAttributeField attribute)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(attribute);
        var followed = new HashSet<string>(StringComparer.Ordinal);
        return Counts(attribute);

        // An attribute that is worked out from itself, which a model that was checked does not hold, is followed once.
        bool Counts(PopulationAttributeField said) => followed.Add(said.Id) && said.Expression switch
        {
            OperationExpression { Operation: "count" } => true,
            FieldExpression { Receiver: null, Path: [var name] } => members.FindAttributeNamed(name, within: said.Id) is { } named && Counts(named),
            FieldExpression { Receiver: not null, Path: [.., var last] } => members.FindAttribute(last) is { } read && Counts(read),
            _ => false,
        };
    }

    /// <summary>
    /// Whether a field of an entity, by the way to it, is how many entities the entity itself
    /// leads to: all that a field of it leads to, or those of them an expression takes. Such
    /// a field is a number for every entity, zero for one that leads to none. It is the way
    /// through a field that leads to many to a count their population says, as
    /// <c>orders.order-count</c> and <c>orders.open-orders.order-count</c> are, or a field
    /// that an expression works out as such a way or as a count of its own, as
    /// <c>orders.count()</c> and <c>orders.where(is-open).count()</c> are.
    /// </summary>
    /// <remarks>
    /// A way that first goes to another entity is none: the customer of an order has so many
    /// orders, and an order that leads to no customer has nothing there. Neither is a
    /// calculation with a count in it: only what is a count and nothing else is told here.
    /// </remarks>
    /// <param name="entity">The population whose entity has the field.</param>
    /// <param name="path">The way to the field, as it is asked.</param>
    internal bool CountsOwn(Population entity, IReadOnlyList<string> path)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(path);
        var followed = new HashSet<string>(StringComparer.Ordinal);
        return ByWay(path);

        // What their population says of the entities a field of the entity leads to, or of some of them.
        bool Said(EntityPopulationField many, IEnumerable<string> rest)
        {
            if (FindByPlural(many.Target) is not { } members)
            {
                return false;
            }

            var steps = rest.ToArray();
            return steps.Length > 0
                && steps[..^1].All(subset => members.FindSubset(subset) is not null)
                && members.FindAttribute(steps[^1]) is { } attribute
                && IsCount(members, attribute);
        }

        bool ByWay(IReadOnlyList<string> asked)
        {
            var way = Unfold(entity, asked);
            if (way.Circle is not null || way.Steps.Count == 0)
            {
                return false;
            }

            // Through a field of the entity itself that leads to many, to what is said of them.
            if (entity.EntityPopulationFields.FirstOrDefault(each => each.Id == way.Steps[0]) is { } many)
            {
                return Said(many, way.Steps.Skip(1));
            }

            // A field of the entity that an expression works out, which is no way by itself: a count of what a field
            // of the entity leads to, or what their population says read off them.
            return way.Steps is [var field]
                && entity.EntityAttributeFields.FirstOrDefault(each => each.Id == field) is { Expression: { } formula }
                && followed.Add(field)
                && formula switch
                {
                    OperationExpression { Operation: "count" } counted => OfItsOwn(counted.Receiver) is not null,
                    FieldExpression { Receiver: { } all } read => OfItsOwn(all) is { } led && Said(led, read.Path),
                    _ => false,
                };
        }

        // The field of the entity itself that many entities an expression gives start from, where they do.
        EntityPopulationField? OfItsOwn(Expression manyOf) =>
            StartOf(manyOf) is FieldExpression { Receiver: null, Path: [var first, ..] }
                ? entity.EntityPopulationFields.FirstOrDefault(each => each.Id == first)
                : null;
    }

    /// <summary>
    /// The first field that leads to many entities that an expression about one entity reads,
    /// by whatever way: named in it, behind a field that leads to one entity, or in the
    /// expression of a field it reads. Null when it reads none: everything it reads is of
    /// the entity itself, or of an entity it leads to one of.
    /// </summary>
    /// <remarks>Nothing is checked here: a name the model does not have is passed over, and is for what reads the expression to tell.</remarks>
    /// <param name="about">The population whose entity the expression is about.</param>
    /// <param name="expression">The expression.</param>
    /// <returns>
    /// The population whose entity has the field, the ID of the field, and the field of an
    /// entity whose expression it is read in, as a message names it, where the expression
    /// itself does not name it.
    /// </returns>
    internal (Population Owner, string Field, string? By)? ManyReadBy(Population about, Expression expression)
    {
        ArgumentNullException.ThrowIfNull(about);
        ArgumentNullException.ThrowIfNull(expression);
        var followed = new HashSet<string>(StringComparer.Ordinal);
        return Walk(about, expression, by: null);

        (Population, string, string?)? Walk(Population population, Expression piece, string? by)
        {
            switch (piece)
            {
                case FieldExpression { Receiver: null } way:
                    var at = population;
                    foreach (var id in way.Path)
                    {
                        if (at.EntityPopulationFields.Any(each => each.Id == id))
                        {
                            return (at, id, by);
                        }

                        if (at.EntityRelationFields.FirstOrDefault(each => each.Id == id) is { } relation && FindBySingular(relation.Target) is { } target)
                        {
                            at = target;
                            continue;
                        }

                        // A value is where a way ends. What works it out is read with it, each field once.
                        var worked = FieldOfEntity(at, id);
                        return at.EntityAttributeFields.FirstOrDefault(each => each.Id == id) is { Expression: { } formula } && followed.Add(worked)
                            ? Walk(at, formula, by ?? worked)
                            : null;
                    }

                    return null;

                // What is read off many entities, and what is made of them, starts from the field that leads to them.
                case FieldExpression { Receiver: { } all }:
                    return Walk(population, all, by);

                case OperationExpression done:
                    return Walk(population, done.Receiver, by);

                case FunctionExpression applied:
                    return applied.Arguments.Select(argument => Walk(population, argument, by)).FirstOrDefault(found => found is not null);

                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// Reads every expression the definitions carry, those of the entity fields of each
    /// population, of its fields that lead to many entities, and of its population fields:
    /// that each can be read, that it gives what it stands for, and that nothing is worked
    /// out from itself.
    /// </summary>
    private void CheckExpressions()
    {
        // What each entity that is worked out reads, by the words a message names it with, and
        // the ones a definition states, in the order they are read here.
        var readBy = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var stated = new List<string>();
        static string FieldOf(PopulationRef population, string field) => FieldOfPopulation(population, field);

        // Reads one expression about the entities of a population, and tells what it reads that is worked out too.
        // ofAll is the ID of the population field whose expression it is, where it says something of all the members
        // at hand, and mayBeMany whether it may give many entities, as the expression of a subset does.
        List<string> ReadsOf(
            Population about, string what, Expression? expression, Action<ExpressionResult> check, string? ofAll = null, bool mayBeMany = false)
        {
            var reads = new Noted([], []);
            if (expression is not null)
            {
                ExpressionResult result;
                try
                {
                    result = Read(new(about, IsOfAll: ofAll is not null, Field: ofAll, Within: null, reads, expression), expression, mayBeMany);
                }
                catch (ExpressionException refusal)
                {
                    // The place and the correction stay with it, and it says which definition the expression is of.
                    throw new ExpressionException(
                        refusal.Diagnostic with { Message = $"The expression of {what} cannot be read. {refusal.Message}", Reference = what });
                }
                catch (ArgumentException refusal)
                {
                    throw new ArgumentException($"The expression of {what} cannot be read. {refusal.Message}");
                }

                check(result);
            }

            // What is said of the entities a field leads to is of the ones its expression gives, where one works the
            // field out: then the field is read too.
            var read = new List<string>(reads.WorkedOutFields);
            foreach (var each in reads.OfPopulations)
            {
                if (each.Said is { } said)
                {
                    read.Add(said);
                }

                if (each.Led is { } led)
                {
                    read.Add(led);
                }
            }

            return read;
        }

        // The segments, the subsets, and the attributes a population says of all its entities.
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

            // A subset holds some of the members at hand: what its expression gives is many entities of the population itself.
            foreach (var field in about.PopulationSubsetFields)
            {
                var what = FieldOf(population, field.Id);
                readBy[what] = ReadsOf(
                    about, what, field.Expression,
                    result =>
                    {
                        if (result.Level is not ExpressionLevel.Set || result.Population != about.PluralId)
                        {
                            throw new ArgumentException(
                                $"Field '{field.Id}' of {population.InWords} is some of its members, and its expression gives " +
                                $"{InWords(result)}. A subset starts from the members at hand, as members().where(...) does.");
                        }
                    },
                    ofAll: field.Id,
                    mayBeMany: true);
                stated.Add(what);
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

        // The expression of a field that leads to many entities is about one entity, and gives the many it leads to:
        // entities of the population the field names, for each one. It starts from another field of the entity that
        // leads to many, of which it takes all or some.
        foreach (var population in Populations)
        {
            foreach (var field in population.EntityPopulationFields.Where(field => field.Expression is not null))
            {
                var what = FieldOfEntity(population, field.Id);
                readBy[what] = ReadsOf(
                    population, what, field.Expression,
                    result =>
                    {
                        if (result.Level is not ExpressionLevel.Member || result.Population != field.Target)
                        {
                            throw new ArgumentException(
                                $"Field '{field.Id}' of entity '{population.SingularId}' leads to many entities of population " +
                                $"'{field.Target}' for each one, and its expression gives {InWords(result)}.");
                        }

                        if (StartOf(field.Expression!) is FieldExpression { Receiver: null, Path: [var first, ..] } start
                            && population.EntityPopulationFields.All(each => each.Id != first))
                        {
                            var why =
                                $"Field '{field.Id}' of entity '{population.SingularId}' reaches the entities it leads to by way of " +
                                $"field '{first}', which leads to one entity first. A field that leads to many starts from a field of " +
                                "its own entity that leads to many, for now.";
                            throw new ExpressionException(
                                ExpressionText.Locate(field.Expression!, start) is { } at
                                    ? new(ExpressionDiagnosticCode.UnsupportedShape, $"{why} (At character {at.Start + 1}.)", at.Start, first.Length, Reference: what)
                                    : new(ExpressionDiagnosticCode.UnsupportedShape, why, Reference: what));
                        }
                    },
                    mayBeMany: true);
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

            // What an expression works out names no relation field: what it gives is told with the expressions.
            if (field.Relation is null)
            {
                continue;
            }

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
