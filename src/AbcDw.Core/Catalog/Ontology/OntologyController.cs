namespace AbcDw;

/// <summary>
/// Registers, changes, and removes the objects of the ontology and its knowledge domains,
/// reads what is registered and what was done to each object, and reads what the definitions
/// say of each other as a graph.
/// </summary>
/// <remarks>
/// <para>
/// The ontology is kept in the database, in the <c>ontology</c> schema, and that is the one
/// place where a definition is changed. Every change is one <see cref="BatchCommand"/>, so a
/// definition is never left half made. The <c>Plan</c> methods return that batch without
/// running it, for use with <see cref="PreviewBatchQuery"/>.
/// </para>
/// <para>
/// A definition is checked before it is registered: that it is written as
/// <see cref="OntologyObjectDefinition.Check"/> asks, that what it names is there and of the
/// right kind, and that no population becomes a subset of itself. An object is removed only
/// when no other definition names it. Nothing is removed along with something else.
/// </para>
/// <para>
/// What is done to an object is kept in the same batch as an <see cref="OntologyRevision"/>,
/// with who did it and why as the <see cref="SqlContext"/> given with the change says. An
/// object that is removed keeps its record and its ID. Registering the ID again brings the
/// same object back, and its history goes on.
/// </para>
/// <para>
/// The changes to the ontology are counted, and every change moves the count on from what it
/// was when the change was checked. So of two changes that were checked against the same
/// state only one is made, and the other is refused and can be asked again.
/// </para>
/// </remarks>
public sealed class OntologyController(ISqlDbController sql)
{
    /// <summary>
    /// How many times something is read before giving up, when the ontology keeps being changed
    /// while it is read.
    /// </summary>
    private const int MaxReads = 5;

    /// <summary>
    /// How many of the things that stand in the way of a removal a message names before it only
    /// counts the rest.
    /// </summary>
    private const int MostNamed = 10;

    /// <summary>Whether this controller has seen that the database has the tables of the ontology.</summary>
    private bool _hasTables;

    // Reading what is registered

    /// <summary>
    /// The objects of the ontology, in order of their IDs, each with what it is filed under
    /// and its tags, and without what its definition says.
    /// </summary>
    /// <param name="kind">The kind of object to list, or null for every kind.</param>
    /// <param name="includeRemoved">True to list the objects that were removed as well.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="DatabaseNotSetUpException">The tables that hold the ontology do not exist.</exception>
    public async Task<IReadOnlyList<OntologyObjectSummary>> ListAsync(
        OntologyObjectKind? kind = null,
        bool includeRemoved = false,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        if (kind is { } asked && !Enum.IsDefined(asked))
        {
            throw new ArgumentException($"'{asked}' is not a kind of object of the ontology.");
        }

        await RequireTablesAsync(context, cancellationToken);
        SqlFilter[] which =
        [
            .. kind is { } only ? OntologyRegistry.OfKind(only) : [],
            .. includeRemoved ? [] : OntologyRegistry.NotRemoved,
        ];
        var (_, read) = await ReadSteadyAsync(
            async () => (
                Objects: await RegistryRow.ReadAllAsync(
                    sql, OntologyRegistry.Objects, OntologyRegistry.ListedColumns, which, [], context, cancellationToken),
                Domains: await ReadAllAsync(OntologyRegistry.ObjectDomains, [], [], context, cancellationToken),
                Tags: await ReadAllAsync(OntologyRegistry.ObjectTags, [], [], context, cancellationToken)),
            context,
            cancellationToken);

        var domains = read.Domains.ToLookup(OntologyRegistry.ObjectOf, OntologyRegistry.DomainOf, StringComparer.Ordinal);
        var tags = read.Tags.ToLookup(OntologyRegistry.ObjectOf, OntologyRegistry.TagOf, StringComparer.Ordinal);
        return read.Objects
            .OrderBy(OntologyRegistry.IdOf, StringComparer.Ordinal)
            .Select(row => OntologyRegistry.ToSummary(
                row, InOrder(domains[OntologyRegistry.IdOf(row)]), InOrder(tags[OntologyRegistry.IdOf(row)])))
            .ToArray();
    }

    /// <summary>
    /// Reads one object as it is registered. One that was removed is returned too, says that
    /// it was, and has the definition it had when it went. Null when no object ever had the ID.
    /// </summary>
    /// <exception cref="ArgumentException">The ID is not written as one of an object of the ontology.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that hold the ontology do not exist.</exception>
    public async Task<OntologyObjectState?> GetAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        CheckId(id);
        await RequireTablesAsync(context, cancellationToken);
        return (await ReadSteadyAsync(() => ReadStateAsync(id, context, cancellationToken), context, cancellationToken)).Read;
    }

    /// <summary>
    /// Reads what was done to one object, the latest first: that it was registered, each
    /// change to it, that it was removed, and that it was registered again, each with who did
    /// it, when, and why, and with the whole definition as it was from then on.
    /// </summary>
    /// <returns>The entries. None when no object ever had the ID.</returns>
    /// <exception cref="ArgumentException">The ID is not written as one of an object of the ontology.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that hold the ontology do not exist.</exception>
    public async Task<IReadOnlyList<OntologyRevision>> ListRevisionsAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        CheckId(id);
        await RequireTablesAsync(context, cancellationToken);
        var rows = await ReadAllAsync(
            OntologyRegistry.Revisions,
            OntologyRegistry.OfObject(id),
            OntologyRegistry.LatestRevisionFirst,
            context,
            cancellationToken);
        return rows.Select(OntologyRegistry.ToRevision).ToArray();
    }

    /// <summary>
    /// Reads what was done to the rules about one population or relation, the latest first:
    /// each time a rule about it was registered, changed, removed, or registered again. The
    /// rules of an object are no part of its definition, so its own entries say nothing of
    /// them. These are the entries of the rules themselves, of every rule that was ever about
    /// it, also of the ones that were removed since.
    /// </summary>
    /// <param name="subjectId">The ID of the population or the relation.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>
    /// The entries, in the order the changes were made in, the latest first. An entry is among
    /// them when the definition it holds is of a rule about the object. So of a rule that was
    /// removed and then registered again about something else, the entries up to its removal
    /// are, and the ones after it are not. None when no rule was ever about the object.
    /// </returns>
    /// <exception cref="ArgumentException">The ID is not written as one of an object of the ontology.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that hold the ontology do not exist.</exception>
    public async Task<IReadOnlyList<OntologyRevision>> ListRuleRevisionsAsync(
        string subjectId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        CheckId(subjectId);
        await RequireTablesAsync(context, cancellationToken);
        var rows = await ReadAllAsync(
            OntologyRegistry.Revisions,
            OntologyRegistry.OfRulesAbout(subjectId),
            OntologyRegistry.LatestChangeFirst,
            context,
            cancellationToken);

        // The filter finds by text, so each entry is read before it is believed.
        return rows
            .Select(OntologyRegistry.ToRevision)
            .Where(entry => entry.Definition is OntologyRuleDefinition rule && rule.Subject == subjectId)
            .ToArray();
    }

    /// <summary>
    /// Reads what the definitions of the objects that are there say of each other, as a graph.
    /// It is what was registered at one moment: a change that is made while it is read is
    /// either in it whole or not at all.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The tables that hold the ontology do not exist.</exception>
    public async Task<OntologyGraph> GetGraphAsync(SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireTablesAsync(context, cancellationToken);
        return (await ReadSteadyAsync(() => ReadGraphAsync(context, cancellationToken), context, cancellationToken)).Read;
    }

    /// <summary>
    /// Finds objects by words and by what they are, as <see cref="OntologySearch"/> describes:
    /// by words in their IDs, their names, the singular names of populations, the statements
    /// of rules, their tags, their knowledge domains, and their documentation, and by their
    /// kind, a knowledge domain, and a tag.
    /// </summary>
    /// <param name="query">
    /// What to look for. Without words it lists what its filters let through, in order of the IDs.
    /// </param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>What was found, the plainest finds first.</returns>
    /// <exception cref="ArgumentException">
    /// The query breaks a rule that <see cref="OntologySearchQuery.Check"/> checks.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that hold the ontology do not exist.</exception>
    public async Task<IReadOnlyList<OntologySearchResult>> SearchAsync(
        OntologySearchQuery query, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        query.Check();
        await RequireTablesAsync(context, cancellationToken);

        // The documentation is read only when there are words to look for in it.
        var withTexts = query.Words.Count > 0;
        var (_, read) = await ReadSteadyAsync(
            async () => (
                Objects: await RegistryRow.ReadAllAsync(
                    sql,
                    OntologyRegistry.Objects,
                    withTexts ? [] : OntologyRegistry.ListedColumns,
                    query.IncludeRemoved ? [] : OntologyRegistry.NotRemoved,
                    [],
                    context,
                    cancellationToken),
                Populations: await ReadAllAsync(OntologyRegistry.Populations, [], [], context, cancellationToken),
                Rules: await ReadAllAsync(OntologyRegistry.Rules, [], [], context, cancellationToken),
                Filed: await ReadAllAsync(OntologyRegistry.ObjectDomains, [], [], context, cancellationToken),
                Tags: await ReadAllAsync(OntologyRegistry.ObjectTags, [], [], context, cancellationToken),
                Domains: await ReadAllAsync(OntologyRegistry.Domains, [], [], context, cancellationToken)),
            context,
            cancellationToken);

        var singularNames = read.Populations.ToDictionary(
            OntologyRegistry.IdOf, OntologyRegistry.SingularNameOf, StringComparer.Ordinal);
        var rules = read.Rules.ToDictionary(OntologyRegistry.IdOf, StringComparer.Ordinal);
        var filed = read.Filed.ToLookup(OntologyRegistry.ObjectOf, OntologyRegistry.DomainOf, StringComparer.Ordinal);
        var tags = read.Tags.ToLookup(OntologyRegistry.ObjectOf, OntologyRegistry.TagOf, StringComparer.Ordinal);
        var names = read.Domains.ToDictionary(OntologyRegistry.IdOf, OntologyRegistry.NameOf, StringComparer.Ordinal);
        return OntologySearch.Find(
            read.Objects.Select(row =>
            {
                var id = OntologyRegistry.IdOf(row);
                var domains = InOrder(filed[id]);
                var rule = rules.GetValueOrDefault(id);
                return new OntologySearchEntry(
                    OntologyRegistry.ToSummary(row, domains, InOrder(tags[id])),
                    singularNames.GetValueOrDefault(id),
                    rule is null ? null : OntologyRegistry.SubjectOf(rule),
                    rule is null ? null : OntologyRegistry.StatementOf(rule),
                    withTexts ? OntologyRegistry.DocumentationOf(row) : null,
                    domains.Select(domain => names.GetValueOrDefault(domain, domain)).ToArray());
            }),
            query);
    }

    /// <summary>
    /// How many changes have been made to the ontology: 0 for one nothing was ever registered
    /// in, and one more for each object or knowledge domain that was added, changed, or
    /// removed. While it stays the same, everything that was read of the ontology still holds.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The tables that hold the ontology do not exist.</exception>
    public async Task<long> GetChangeNumberAsync(SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireTablesAsync(context, cancellationToken);
        return await ReadChangeNumberAsync(context, cancellationToken);
    }

    // Registering, changing, and removing objects

    /// <summary>
    /// Registers an object: records its definition and that it was registered, all of it or
    /// none. An object that was removed is registered again the same way, under its ID and as
    /// the kind of object it was, and its history goes on from there.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The definition breaks a rule that <see cref="OntologyObjectDefinition.Check"/> checks.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// An object has that ID, an object of another kind had it, something the definition names
    /// is not there or is of the wrong kind, a knowledge domain it is filed under does not
    /// exist, or the ontology was changed while this was being done.
    /// </exception>
    /// <exception cref="SqlBatchException">The database refused a step.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that hold the ontology do not exist.</exception>
    public async Task RegisterAsync(
        OntologyObjectDefinition definition, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await ExecuteAsync(await PlanRegisterAsync(definition, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that register the object, as the ontology is now.</summary>
    /// <remarks>
    /// Every check that registering makes is made here, and nothing is recorded. So this is
    /// also how a definition is checked before it is registered: it throws what
    /// <see cref="RegisterAsync"/> would throw, and what it returns can be given to
    /// <see cref="PreviewBatchQuery"/> to see each step. The first command counts the change:
    /// run after another change was made, it fails, and the batch with it.
    /// </remarks>
    public async Task<BatchCommand> PlanRegisterAsync(
        OntologyObjectDefinition definition, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        definition.Check();
        await RequireTablesAsync(context, cancellationToken);
        var registered = definition.AsRegistered();
        var id = registered.Id;

        var (changes, read) = await ReadSteadyAsync(
            async () => (
                Row: await ReadObjectRowAsync(id, context, cancellationToken),
                Graph: await ReadGraphAsync(context, cancellationToken),
                Domains: await ReadDomainIdsAsync(context, cancellationToken)),
            context,
            cancellationToken);

        if (read.Row is { } row)
        {
            var kind = OntologyRegistry.KindOf(row);
            if (!OntologyRegistry.IsRemoved(row))
            {
                throw new InvalidOperationException(kind == registered.Kind
                    ? $"{kind} '{id}' is already registered."
                    : $"'{id}' cannot be registered as a {Word(registered.Kind)}: {OntologyObjectDefinition.LabelOf(kind, id)} " +
                      "has that ID, and no two objects of the ontology have the same ID, whatever their kinds.");
            }

            if (kind != registered.Kind)
            {
                throw new InvalidOperationException(
                    $"'{id}' cannot be registered as a {Word(registered.Kind)}: it was a {Word(kind)} until it was removed, " +
                    $"and an ID names one object for good. Register it as a {Word(kind)}, or under another ID.");
            }
        }

        CheckNamed(registered, read.Graph, read.Domains);

        var now = DateTimeOffset.UtcNow;
        var revision = read.Row is null ? 1 : OntologyRegistry.RevisionOf(read.Row) + 1;
        return new BatchCommand(
        [
            OntologyRegistry.Advance(changes, now, context),
            .. read.Row is null
                ? OntologyRegistry.Register(registered, now, context)
                : OntologyRegistry.RegisterAgain(registered, revision, now, context),
            OntologyRegistry.Record(new OntologyRevision(
                id,
                revision,
                read.Row is null ? OntologyRevisionKind.Registered : OntologyRevisionKind.RegisteredAgain,
                registered,
                changes + 1,
                now,
                context?.User,
                context?.Comment)),
        ]);
    }

    /// <summary>
    /// Changes an object, all of it or none: what it is called, its documentation, its
    /// knowledge domains and tags, and what its kind lets it say otherwise, which is the
    /// singular name, the parents, and the membership of a population and the statement and
    /// the references of a rule. The change is recorded as the object's next revision.
    /// </summary>
    /// <param name="definition">The definition as it is to be, under the ID the object is registered with.</param>
    /// <param name="fromRevision">
    /// The revision the change was made from: the one the object was at when it was read to be
    /// changed. The change is refused when the object is at another revision by now, so that
    /// what someone else did meanwhile is not undone unseen. Null to change the object
    /// whatever revision it is at.
    /// </param>
    /// <param name="context">Who is changing it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">
    /// The definition breaks a rule that <see cref="OntologyObjectDefinition.Check"/> checks.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// There is no such object, it was removed, it is of another kind, it is at another
    /// revision than the one given, the definition is of a rule and is about something else
    /// than the rule is, something it names is not there or is of the wrong kind, populations
    /// would be subsets of each other in a circle, a knowledge domain does not exist, or the
    /// ontology was changed while this was being done.
    /// </exception>
    /// <exception cref="SqlBatchException">The database refused a step.</exception>
    /// <remarks>
    /// What an ID says cannot be changed: not the ID, and so not the two populations a
    /// relation runs between. A definition that is what the object already is changes nothing
    /// and is not recorded.
    /// </remarks>
    public async Task ChangeAsync(
        OntologyObjectDefinition definition,
        int? fromRevision = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await ExecuteAsync(
            await PlanChangeAsync(definition, fromRevision, context, cancellationToken), context, cancellationToken);

    /// <summary>
    /// The commands that change the object, as the ontology is now. None when the definition is
    /// what the object already is.
    /// </summary>
    /// <remarks>Every check that changing makes is made here, and nothing is changed, as for <see cref="PlanRegisterAsync"/>.</remarks>
    public async Task<BatchCommand> PlanChangeAsync(
        OntologyObjectDefinition definition,
        int? fromRevision = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        definition.Check();
        await RequireTablesAsync(context, cancellationToken);
        var changed = definition.AsRegistered();
        var id = changed.Id;

        var (changes, read) = await ReadSteadyAsync(
            async () => (
                State: await ReadStateAsync(id, context, cancellationToken),
                Graph: await ReadGraphAsync(context, cancellationToken),
                Domains: await ReadDomainIdsAsync(context, cancellationToken)),
            context,
            cancellationToken);

        var state = RequireThere(read.State, id);
        var current = state.Definition;
        if (current.Kind != changed.Kind)
        {
            throw new InvalidOperationException(
                $"'{id}' is a {Word(current.Kind)} and cannot be changed into a {Word(changed.Kind)}. An ID names one " +
                "object for good.");
        }

        RequireRevision(state, fromRevision);
        if (current is OntologyRuleDefinition was && changed is OntologyRuleDefinition rule && was.Subject != rule.Subject)
        {
            throw new InvalidOperationException(
                $"Rule '{id}' is about '{was.Subject}', and what a rule is about cannot be changed. Remove the rule and " +
                $"register another about '{rule.Subject}'.");
        }

        // What is saved as it already is leaves the record alone, so that when it was last changed stays true.
        if (OntologyDocument.Write(current) == OntologyDocument.Write(changed))
        {
            return new BatchCommand([]);
        }

        CheckNamed(changed, read.Graph, read.Domains);

        var now = DateTimeOffset.UtcNow;
        var revision = state.Revision + 1;
        return new BatchCommand(
        [
            OntologyRegistry.Advance(changes, now, context),
            .. OntologyRegistry.Change(current, changed, revision, now, context),
            OntologyRegistry.Record(new OntologyRevision(
                id, revision, OntologyRevisionKind.Changed, changed, changes + 1, now, context?.User, context?.Comment)),
        ]);
    }

    /// <summary>
    /// Removes an object: what its definition said goes, and it is recorded that the object
    /// was removed, by whom, and why. The record of it stays, with every revision, and its ID
    /// is not given to another object.
    /// </summary>
    /// <param name="id">The object's ID.</param>
    /// <param name="fromRevision">
    /// The revision the object was at when it was looked at to be removed. The removal is
    /// refused when the object is at another revision by now. Null to remove it whatever
    /// revision it is at.
    /// </param>
    /// <param name="context">Who is removing it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the removal.</param>
    /// <exception cref="ArgumentException">The ID is not written as one of an object of the ontology.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is no such object, it was removed already, it is at another revision than the one
    /// given, another definition names it, as <see cref="OntologyGraph.GetDependents"/> tells,
    /// or the ontology was changed while this was being done.
    /// </exception>
    /// <exception cref="SqlBatchException">The database refused a step.</exception>
    /// <remarks>
    /// Nothing is removed along with the object. A population that has rules, subsets, or
    /// relations is removed once those are, each by itself.
    /// </remarks>
    public async Task RemoveAsync(
        string id, int? fromRevision = null, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await ExecuteAsync(await PlanRemoveAsync(id, fromRevision, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that remove the object, as the ontology is now.</summary>
    /// <remarks>Every check that removing makes is made here, and nothing is removed, as for <see cref="PlanRegisterAsync"/>.</remarks>
    public async Task<BatchCommand> PlanRemoveAsync(
        string id, int? fromRevision = null, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        CheckId(id);
        await RequireTablesAsync(context, cancellationToken);
        var (changes, read) = await ReadSteadyAsync(
            async () => (
                State: await ReadStateAsync(id, context, cancellationToken),
                Graph: await ReadGraphAsync(context, cancellationToken)),
            context,
            cancellationToken);

        var state = RequireThere(read.State, id);
        RequireRevision(state, fromRevision);
        var definition = state.Definition;
        var dependents = read.Graph.GetDependents(id);
        if (dependents.Count > 0)
        {
            throw new InvalidOperationException(
                $"{definition.Kind} '{id}' cannot be removed because " +
                Listed(dependents.Select(edge => edge.DescribeFor(id)).ToArray()) +
                $". {(dependents.Count == 1 ? "That has" : "Those have")} to be removed or changed first.");
        }

        var now = DateTimeOffset.UtcNow;
        var revision = state.Revision + 1;
        return new BatchCommand(
        [
            OntologyRegistry.Advance(changes, now, context),
            .. OntologyRegistry.Remove(definition, revision, now, context),
            OntologyRegistry.Record(new OntologyRevision(
                id, revision, OntologyRevisionKind.Removed, definition, changes + 1, now, context?.User, context?.Comment)),
        ]);
    }

    // Knowledge domains

    /// <summary>The knowledge domains, in order of their IDs.</summary>
    /// <exception cref="DatabaseNotSetUpException">The tables that hold the ontology do not exist.</exception>
    public async Task<IReadOnlyList<OntologyDomainState>> ListDomainsAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireTablesAsync(context, cancellationToken);
        var rows = await ReadAllAsync(OntologyRegistry.Domains, [], [], context, cancellationToken);
        return rows.Select(OntologyRegistry.ToDomain).OrderBy(domain => domain.Domain.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Reads one knowledge domain. Null when there is none of that ID.</summary>
    /// <exception cref="ArgumentException">The ID is not a plain one.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that hold the ontology do not exist.</exception>
    public async Task<OntologyDomainState?> GetDomainAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        OntologyDomain.CheckId(id);
        await RequireTablesAsync(context, cancellationToken);
        return await ReadDomainAsync(id, context, cancellationToken);
    }

    /// <summary>Adds a knowledge domain, under which objects can then be filed.</summary>
    /// <exception cref="ArgumentException">The domain breaks a rule that <see cref="OntologyDomain.Check"/> checks.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is a domain of that ID already, or the ontology was changed while this was being done.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that hold the ontology do not exist.</exception>
    public async Task AddDomainAsync(
        OntologyDomain domain, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await ExecuteAsync(await PlanAddDomainAsync(domain, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that add the knowledge domain, as the ontology is now.</summary>
    public async Task<BatchCommand> PlanAddDomainAsync(
        OntologyDomain domain, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var added = await CheckedAsync(domain, context, cancellationToken);
        var (changes, existing) = await ReadSteadyAsync(
            () => ReadDomainAsync(added.Id, context, cancellationToken), context, cancellationToken);
        if (existing is not null)
        {
            throw new InvalidOperationException($"Knowledge domain '{added.Id}' already exists.");
        }

        var now = DateTimeOffset.UtcNow;
        return new BatchCommand(
            [OntologyRegistry.Advance(changes, now, context), OntologyRegistry.Insert(added, now, context)]);
    }

    /// <summary>
    /// Changes what a knowledge domain is called and described as. Its ID stays, and so does
    /// what is filed under it.
    /// </summary>
    /// <exception cref="ArgumentException">The domain breaks a rule that <see cref="OntologyDomain.Check"/> checks.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is no domain of that ID, or the ontology was changed while this was being done.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that hold the ontology do not exist.</exception>
    public async Task ChangeDomainAsync(
        OntologyDomain domain, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await ExecuteAsync(await PlanChangeDomainAsync(domain, context, cancellationToken), context, cancellationToken);

    /// <summary>
    /// The commands that change the knowledge domain, as the ontology is now. None when it is as
    /// given already.
    /// </summary>
    public async Task<BatchCommand> PlanChangeDomainAsync(
        OntologyDomain domain, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var changed = await CheckedAsync(domain, context, cancellationToken);
        var (changes, existing) = await ReadSteadyAsync(
            () => ReadDomainAsync(changed.Id, context, cancellationToken), context, cancellationToken);
        if (existing is null)
        {
            throw new InvalidOperationException($"There is no knowledge domain '{changed.Id}'.");
        }

        if (existing.Domain.Name == changed.Name && existing.Domain.Description == changed.Description)
        {
            return new BatchCommand([]);
        }

        var now = DateTimeOffset.UtcNow;
        return new BatchCommand(
            [OntologyRegistry.Advance(changes, now, context), OntologyRegistry.Change(changed, now, context)]);
    }

    /// <summary>Removes a knowledge domain that nothing is filed under.</summary>
    /// <exception cref="ArgumentException">The ID is not a plain one.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is no domain of that ID, objects are filed under it, or the ontology was changed
    /// while this was being done.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that hold the ontology do not exist.</exception>
    public async Task RemoveDomainAsync(string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await ExecuteAsync(await PlanRemoveDomainAsync(id, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that remove the knowledge domain, as the ontology is now.</summary>
    public async Task<BatchCommand> PlanRemoveDomainAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        OntologyDomain.CheckId(id);
        await RequireTablesAsync(context, cancellationToken);
        var (changes, read) = await ReadSteadyAsync(
            async () => (
                Domain: await ReadDomainAsync(id, context, cancellationToken),
                Filed: await ReadAllAsync(
                    OntologyRegistry.ObjectDomains, OntologyRegistry.UnderDomain(id), [], context, cancellationToken)),
            context,
            cancellationToken);
        if (read.Domain is null)
        {
            throw new InvalidOperationException($"There is no knowledge domain '{id}'.");
        }

        if (read.Filed.Count > 0)
        {
            var filed = InOrder(read.Filed.Select(OntologyRegistry.ObjectOf)).Select(objectId => $"'{objectId}'").ToArray();
            var (howMany, those) = filed.Length == 1 ? ("1 object is", "it") : ($"{filed.Length} objects are", "them");
            throw new InvalidOperationException(
                $"Knowledge domain '{id}' cannot be removed because {howMany} filed under it: {Listed(filed)}. " +
                $"Take {those} out of the domain first.");
        }

        return new BatchCommand(
            [OntologyRegistry.Advance(changes, DateTimeOffset.UtcNow, context), OntologyRegistry.DeleteDomain(id)]);
    }

    // What everything goes through

    /// <summary>
    /// Checks that the database has the tables of the ontology, which setting it up creates.
    /// Once they were seen they are not looked for again: they do not go while this is used.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">One of the tables is missing.</exception>
    private async Task RequireTablesAsync(SqlContext? context, CancellationToken cancellationToken)
    {
        if (!_hasTables)
        {
            await OntologyRegistry.RequireAsync(sql, context, cancellationToken);
            _hasTables = true;
        }
    }

    /// <summary>
    /// Runs a batch that changes the ontology, and says in words of the ontology when it was
    /// refused because another change was made first.
    /// </summary>
    private async Task ExecuteAsync(BatchCommand plan, SqlContext? context, CancellationToken cancellationToken)
    {
        try
        {
            await sql.ExecuteAsync(plan, context, cancellationToken);
        }
        catch (SqlBatchException refused) when (OntologyRegistry.IsAdvance(refused.Failure.Command))
        {
            throw new InvalidOperationException(
                "The ontology was changed by someone else while this change was being made. Nothing was changed. " +
                "Look at it as it is now and make the change again.",
                refused);
        }
    }

    /// <summary>
    /// Reads something of the ontology as it is at one moment, with the count of the changes
    /// at that moment. What takes more than one read is read again when a change was made in
    /// between, so that it never holds half of a change.
    /// </summary>
    /// <exception cref="InvalidOperationException">The ontology kept being changed for as long as it was read.</exception>
    private async Task<(long Changes, T Read)> ReadSteadyAsync<T>(
        Func<Task<T>> read, SqlContext? context, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var before = await ReadChangeNumberAsync(context, cancellationToken);
            var result = await read();
            if (await ReadChangeNumberAsync(context, cancellationToken) == before)
            {
                return (before, result);
            }

            if (attempt == MaxReads)
            {
                throw new InvalidOperationException(
                    "The ontology kept being changed while it was read. Try again in a moment.");
            }
        }
    }

    private async Task<long> ReadChangeNumberAsync(SqlContext? context, CancellationToken cancellationToken)
    {
        var rows = await ReadAllAsync(OntologyRegistry.State, [], [], context, cancellationToken);
        return rows.Count == 0 ? 0 : OntologyRegistry.ChangeNumberOf(rows[0]);
    }

    /// <summary>The row of the object table an ID has, with its documentation, or null when no object ever had the ID.</summary>
    private async Task<RegistryRow?> ReadObjectRowAsync(string id, SqlContext? context, CancellationToken cancellationToken)
    {
        var rows = await ReadAllAsync(OntologyRegistry.Objects, OntologyRegistry.IdIs(id), [], context, cancellationToken);
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>
    /// An object as it is registered, or null when no object ever had the ID. Also null when
    /// what was read of it does not fit together, which is how it reads while it is being
    /// changed: whoever reads it then reads it again.
    /// </summary>
    private async Task<OntologyObjectState?> ReadStateAsync(string id, SqlContext? context, CancellationToken cancellationToken)
    {
        if (await ReadObjectRowAsync(id, context, cancellationToken) is not { } row)
        {
            return null;
        }

        var definition = OntologyRegistry.IsRemoved(row)
            ? await ReadDefinitionAtAsync(id, OntologyRegistry.RevisionOf(row), context, cancellationToken)
            : await ReadDefinitionAsync(row, context, cancellationToken);
        return definition is null ? null : OntologyRegistry.ToState(row, definition);
    }

    /// <summary>
    /// The definition one revision of an object holds: for an object that was removed, what it was
    /// when it went.
    /// </summary>
    private async Task<OntologyObjectDefinition?> ReadDefinitionAtAsync(
        string id, int revision, SqlContext? context, CancellationToken cancellationToken)
    {
        var rows = await ReadAllAsync(
            OntologyRegistry.Revisions, OntologyRegistry.RevisionIs(id, revision), [], context, cancellationToken);
        return rows.Count == 0 ? null : OntologyRegistry.ToRevision(rows[0]).Definition;
    }

    /// <summary>The definition of an object that is there, put together from its row and the rows beside it.</summary>
    private async Task<OntologyObjectDefinition?> ReadDefinitionAsync(
        RegistryRow row, SqlContext? context, CancellationToken cancellationToken)
    {
        var id = OntologyRegistry.IdOf(row);
        var name = OntologyRegistry.NameOf(row);
        var documentation = OntologyRegistry.DocumentationOf(row);
        var domains = InOrder((await ReadAllAsync(
            OntologyRegistry.ObjectDomains, OntologyRegistry.OfObject(id), [], context, cancellationToken))
            .Select(OntologyRegistry.DomainOf));
        var tags = InOrder((await ReadAllAsync(
            OntologyRegistry.ObjectTags, OntologyRegistry.OfObject(id), [], context, cancellationToken))
            .Select(OntologyRegistry.TagOf));

        switch (OntologyRegistry.KindOf(row))
        {
            case OntologyObjectKind.Population:
                var populations = await ReadAllAsync(
                    OntologyRegistry.Populations, OntologyRegistry.IdIs(id), [], context, cancellationToken);
                if (populations.Count == 0)
                {
                    return null;
                }

                var parents = await ReadAllAsync(
                    OntologyRegistry.PopulationParents,
                    OntologyRegistry.OfPopulation(id),
                    OntologyRegistry.ParentOrder,
                    context,
                    cancellationToken);
                return new OntologyPopulationDefinition
                {
                    Id = id,
                    Name = name,
                    SingularName = OntologyRegistry.SingularNameOf(populations[0]),
                    Documentation = documentation,
                    Domains = domains,
                    Tags = tags,
                    SubsetOf = parents.Select(OntologyRegistry.ParentOf).ToArray(),
                    Membership = OntologyRegistry.MembershipOf(populations[0]),
                };

            case OntologyObjectKind.Relation:
                return new OntologyRelationDefinition
                {
                    Id = id,
                    Name = name,
                    Documentation = documentation,
                    Domains = domains,
                    Tags = tags,
                };

            default:
                var rules = await ReadAllAsync(OntologyRegistry.Rules, OntologyRegistry.IdIs(id), [], context, cancellationToken);
                if (rules.Count == 0)
                {
                    return null;
                }

                var references = await ReadAllAsync(
                    OntologyRegistry.RuleReferences,
                    OntologyRegistry.OfRule(id),
                    OntologyRegistry.ReferenceOrder,
                    context,
                    cancellationToken);
                return new OntologyRuleDefinition
                {
                    Id = id,
                    Name = name,
                    Documentation = documentation,
                    Domains = domains,
                    Tags = tags,
                    Subject = OntologyRegistry.SubjectOf(rules[0]),
                    Statement = OntologyRegistry.StatementOf(rules[0]),
                    References = references.Select(OntologyRegistry.ReferencedOf).ToArray(),
                };
        }
    }

    /// <summary>
    /// The graph of the objects that are there. An object whose rows do not fit together, as
    /// while it is being changed, is left out: whoever reads the graph then reads it again.
    /// </summary>
    private async Task<OntologyGraph> ReadGraphAsync(SqlContext? context, CancellationToken cancellationToken)
    {
        var objects = await RegistryRow.ReadAllAsync(
            sql,
            OntologyRegistry.Objects,
            OntologyRegistry.ListedColumns,
            OntologyRegistry.NotRemoved,
            [],
            context,
            cancellationToken);
        var memberships = (await ReadAllAsync(OntologyRegistry.Populations, [], [], context, cancellationToken))
            .ToDictionary(OntologyRegistry.IdOf, OntologyRegistry.MembershipOf, StringComparer.Ordinal);
        var parents = (await ReadAllAsync(
                OntologyRegistry.PopulationParents, [], OntologyRegistry.ParentOrder, context, cancellationToken))
            .ToLookup(OntologyRegistry.PopulationOf, OntologyRegistry.ParentOf, StringComparer.Ordinal);
        var subjects = (await RegistryRow.ReadAllAsync(
                sql, OntologyRegistry.Rules, OntologyRegistry.SubjectColumns, [], [], context, cancellationToken))
            .ToDictionary(OntologyRegistry.IdOf, OntologyRegistry.SubjectOf, StringComparer.Ordinal);
        var references = (await ReadAllAsync(
                OntologyRegistry.RuleReferences, [], OntologyRegistry.ReferenceOrder, context, cancellationToken))
            .ToLookup(OntologyRegistry.RuleOf, OntologyRegistry.ReferencedOf, StringComparer.Ordinal);

        var nodes = new List<OntologyGraph.Node>();
        foreach (var row in objects)
        {
            var id = OntologyRegistry.IdOf(row);
            switch (OntologyRegistry.KindOf(row))
            {
                case OntologyObjectKind.Population when memberships.TryGetValue(id, out var membership):
                    nodes.Add(OntologyGraph.Node.Population(id, parents[id].ToArray(), membership));
                    break;
                case OntologyObjectKind.Relation when OntologyId.SplitRelation(id) is { } ends:
                    nodes.Add(OntologyGraph.Node.Relation(id, ends.Source, ends.Target));
                    break;
                case OntologyObjectKind.Rule when subjects.TryGetValue(id, out var subject):
                    nodes.Add(OntologyGraph.Node.Rule(id, subject, references[id].ToArray()));
                    break;
            }
        }

        return new OntologyGraph(nodes);
    }

    private async Task<HashSet<string>> ReadDomainIdsAsync(SqlContext? context, CancellationToken cancellationToken) =>
        (await RegistryRow.ReadAllAsync(
            sql, OntologyRegistry.Domains, OntologyRegistry.IdColumns, [], [], context, cancellationToken))
        .Select(OntologyRegistry.IdOf)
        .ToHashSet(StringComparer.Ordinal);

    private async Task<OntologyDomainState?> ReadDomainAsync(string id, SqlContext? context, CancellationToken cancellationToken)
    {
        var rows = await ReadAllAsync(OntologyRegistry.Domains, OntologyRegistry.IdIs(id), [], context, cancellationToken);
        return rows.Count == 0 ? null : OntologyRegistry.ToDomain(rows[0]);
    }

    /// <summary>A knowledge domain as it is kept, once it has passed its rules and the database has the tables.</summary>
    private async Task<OntologyDomain> CheckedAsync(OntologyDomain domain, SqlContext? context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domain);
        domain.Check();
        await RequireTablesAsync(context, cancellationToken);
        return new OntologyDomain
        {
            Id = domain.Id,
            Name = domain.Name.Trim(),
            Description = string.IsNullOrWhiteSpace(domain.Description) ? null : domain.Description.Trim(),
        };
    }

    // What a definition names

    /// <summary>
    /// Checks that everything a definition names is there and is the kind of thing it has to
    /// be, and that the population it defines would not be a subset of itself.
    /// </summary>
    /// <param name="definition">The definition as it is to be registered.</param>
    /// <param name="graph">The objects that are there.</param>
    /// <param name="domains">The IDs of the knowledge domains that are there.</param>
    /// <exception cref="InvalidOperationException">
    /// Something it names is not there or is of the wrong kind, or there would be a circle of
    /// subsets.
    /// </exception>
    private static void CheckNamed(OntologyObjectDefinition definition, OntologyGraph graph, HashSet<string> domains)
    {
        var id = definition.Id;
        switch (definition)
        {
            case OntologyPopulationDefinition population:
                foreach (var parent in population.SubsetOf)
                {
                    RequirePopulation(graph, parent, $"Population '{id}' cannot be a subset of '{parent}'");
                }

                if (graph.With(population).GetSubsetCycle(id) is { Count: > 0 } circle)
                {
                    throw new InvalidOperationException(
                        $"Population '{id}' cannot be a subset of what it lists, because populations would then be subsets " +
                        $"of each other in a circle: {OntologyGraph.DescribeSubsetCycle(circle)}.");
                }

                break;

            case OntologyRelationDefinition relation:
                RequirePopulation(graph, relation.Source, $"Relation '{id}' cannot run from '{relation.Source}'");
                RequirePopulation(graph, relation.Target, $"Relation '{id}' cannot run to '{relation.Target}'");
                break;

            case OntologyRuleDefinition rule:
                if (!graph.Contains(rule.Subject))
                {
                    throw new InvalidOperationException(
                        $"Rule '{id}' cannot be about '{rule.Subject}': the ontology has no such object.");
                }

                if (graph.KindOf(rule.Subject) is OntologyObjectKind.Rule)
                {
                    throw new InvalidOperationException(
                        $"Rule '{id}' cannot be about '{rule.Subject}', which is a rule. A rule is about a population or a relation.");
                }

                if (rule.References.FirstOrDefault(referenced => !graph.Contains(referenced)) is { } missing)
                {
                    throw new InvalidOperationException(
                        $"Rule '{id}' cannot refer to '{missing}': the ontology has no such object.");
                }

                break;
        }

        if (definition.Domains.FirstOrDefault(domain => !domains.Contains(domain)) is { } unknown)
        {
            throw new InvalidOperationException(
                $"{definition.Kind} '{id}' cannot be filed under '{unknown}': there is no such knowledge domain.");
        }
    }

    /// <summary>Checks that an ID a definition names is the ID of a population that is there.</summary>
    /// <param name="graph">The objects that are there.</param>
    /// <param name="id">The ID that is named.</param>
    /// <param name="refusal">What cannot be, for a message, such as <c>Population 'a' cannot be a subset of 'b'</c>.</param>
    private static void RequirePopulation(OntologyGraph graph, string id, string refusal)
    {
        if (!graph.Contains(id))
        {
            throw new InvalidOperationException($"{refusal}: the ontology has no such population.");
        }

        if (graph.KindOf(id) is var kind and not OntologyObjectKind.Population)
        {
            throw new InvalidOperationException($"{refusal}, which is a {Word(kind)} and not a population.");
        }
    }

    /// <summary>An object that is there, to change or remove.</summary>
    /// <exception cref="InvalidOperationException">No object ever had the ID, or it was removed.</exception>
    private static OntologyObjectState RequireThere(OntologyObjectState? state, string id)
    {
        if (state is null)
        {
            throw new InvalidOperationException($"The ontology has no object '{id}'.");
        }

        return state.IsRemoved
            ? throw new InvalidOperationException(
                $"{state.Definition.Kind} '{id}' was removed. Register it again to bring it back.")
            : state;
    }

    /// <summary>Checks that an object is at the revision a change to it was made from.</summary>
    /// <exception cref="InvalidOperationException">It is at another revision.</exception>
    private static void RequireRevision(OntologyObjectState state, int? fromRevision)
    {
        if (fromRevision is { } from && from != state.Revision)
        {
            throw new InvalidOperationException(
                $"{state.Definition.Kind} '{state.Definition.Id}' was changed since revision {from}: it is at revision " +
                $"{state.Revision} now{(state.ChangedBy is null ? "" : $", last changed by {state.ChangedBy}")}. " +
                "Read it again and make the change to what it says now.");
        }
    }

    /// <summary>
    /// Some things in a row for a message: the first ones by what they are, and the rest as how
    /// many more there are.
    /// </summary>
    private static string Listed(IReadOnlyList<string> things) => things.Count <= MostNamed
        ? string.Join(", ", things)
        : $"{string.Join(", ", things.Take(MostNamed))}, and {things.Count - MostNamed} more";

    private static void CheckId(string id)
    {
        if (!OntologyId.IsValid(id))
        {
            throw new ArgumentException($"'{id}' is not written as the ID of an object of the ontology.");
        }
    }

    /// <summary>How a kind of object is written in the middle of a sentence, such as <c>population</c>.</summary>
    private static string Word(OntologyObjectKind kind) => kind.ToString().ToLowerInvariant();

    private static string[] InOrder(IEnumerable<string> items) => items.Order(StringComparer.Ordinal).ToArray();

    private Task<List<RegistryRow>> ReadAllAsync(
        SqlObjectName table,
        IReadOnlyList<SqlFilter> filters,
        IReadOnlyList<SqlSort> sorts,
        SqlContext? context,
        CancellationToken cancellationToken) =>
        RegistryRow.ReadAllAsync(sql, table, filters, sorts, context, cancellationToken);
}
