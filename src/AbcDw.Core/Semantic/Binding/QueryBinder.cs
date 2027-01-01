using System.Security.Cryptography;
using System.Text;

namespace AbcDw.Semantic;

/// <summary>
/// Finds everything a described query asks for in the data: walks the description and the
/// query together, and for each node puts the IDs of the description back to the conditions
/// they name, and every field to its column.
/// </summary>
/// <remarks>
/// <para>
/// The description is made here, from the same model and context the plan is made from, and
/// is never taken from the caller. It says which members each row and each measure is made
/// from, and that is followed as it stands: nothing here decides again what a total is.
/// </para>
/// <para>
/// Like the description, binding goes on to the end, so that everything in the way is told at
/// once. A plan is given only when nothing was.
/// </para>
/// </remarks>
internal sealed class QueryBinder(SemanticLayer layer, BindingCatalog catalog, QueryContext? context)
{
    private readonly SemanticModel _model = layer.Model;
    private readonly List<BindingDiagnostic> _diagnostics = [];
    private readonly HashSet<string> _told = new(StringComparer.Ordinal);
    private readonly List<PlannedConstantValue> _constants = [];
    private readonly Dictionary<string, QueryNode> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (QueryNodeDescription Description, string Path)> _described = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, PlanDependency> _dependencies = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, SortedDictionary<string, SqlDataKind>> _columnsRead = new(StringComparer.Ordinal);

    public QueryBinding Bind(SemanticQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var description = query.Describe(_model, context);
        if (description.Root is not { } root || !description.IsValid)
        {
            return new() { Description = description };
        }

        Index(query.Root);
        Index(root, "$.root");
        var planned = BindNode(root, "$.root");
        if (planned is null || _diagnostics.Count > 0)
        {
            return new() { Description = description, Diagnostics = [.. _diagnostics] };
        }

        foreach (var (relation, columns) in _columnsRead)
        {
            _dependencies[$"relation {relation}"] = new(
                "relation", relation, string.Join(", ", columns.Select(column => $"{column.Key} {column.Value}")));
        }

        return new()
        {
            Description = description,
            Plan = new() { Root = planned, Constants = [.. _constants], Dependencies = [.. _dependencies.Values] },
        };
    }

    private void Index(QueryNode node)
    {
        _nodes[node.Id] = node;
        foreach (var child in node.Children)
        {
            Index(child.Node);
        }
    }

    private void Index(QueryNodeDescription node, string path)
    {
        _described[node.Id] = (node, path);
        for (var at = 0; at < node.Children.Count; at++)
        {
            Index(node.Children[at].Node, $"{path}.children[{at}].node");
        }
    }

    /// <summary>
    /// What is in the way of something that is tried and can be done without: while this is
    /// set, what is told goes here, and is in the way of nothing else.
    /// </summary>
    private List<BindingDiagnostic>? _tried;

    private void Tell(string code, string path, string? node, string reference, string message, string? physical = null)
    {
        if (_tried is { } tried)
        {
            tried.Add(new(code, path, node, reference, message, physical));
            return;
        }

        if (_told.Add($"{code}\n{path}\n{reference}\n{message}"))
        {
            _diagnostics.Add(new(code, path, node, reference, message, physical));
        }
    }

    /// <summary>
    /// The definitions whose expressions are being found in the data now, from the outermost
    /// in: what a population says of its members, a subset of them, and a field that leads to
    /// many entities by an expression, each in the words a message names it by.
    /// </summary>
    private readonly List<string> _underWay = [];

    /// <summary>
    /// Finds the expression of a definition in the data, unless that is what is being done
    /// already further out. What a population says can be worked out from what another says
    /// of the members each member leads to, level upon level, so a definition that comes
    /// back to itself would be followed without end: it is told, and not followed. A model
    /// that was checked holds none, so this is for one that never was.
    /// </summary>
    /// <param name="what">The definition, in the words a message names it by.</param>
    /// <param name="find">Finds its expression in the data.</param>
    private TFound? Following<TFound>(string what, string where, string? node, Func<TFound?> find)
        where TFound : class
    {
        var at = _underWay.IndexOf(what);
        if (at >= 0)
        {
            Tell(
                BindingDiagnosticCode.CircularDefinition, where, node, what,
                $"{char.ToUpperInvariant(what[0])}{what[1..]} cannot be read. Nothing can be worked out from itself: " +
                $"{string.Join(", which reads ", _underWay.Skip(at).Append(what))}. Change the expression of one of them.");
            return null;
        }

        _underWay.Add(what);
        try
        {
            return find();
        }
        finally
        {
            _underWay.RemoveAt(_underWay.Count - 1);
        }
    }

    private void Depend(string kind, string id, string text)
    {
        var signature = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
        _dependencies[$"{kind} {id}"] = new(kind, id, signature);
    }

    private static string Named(SqlObjectName relation) => $"{relation.Schema}.{relation.Name}";

    // An entity as the data has it

    /// <summary>The population of an entity with its mapping and the relation it is mapped to, as the catalog has it.</summary>
    private sealed record BoundEntity(Population Entity, PopulationMapping Mapping, CatalogRelation Relation);

    /// <summary>The population whose entities go by a singular ID, as the data has it.</summary>
    private BoundEntity? EntityOf(string id, string where, string? node)
    {
        var entity = _model.FindBySingular(id)!;
        var reference = entity.Reference.InWords;
        var named = $"Population '{entity.PluralId}'";
        if (layer.PopulationMappings.FirstOrDefault(each => each.Population == entity.PluralId) is not { } mapping)
        {
            Tell(
                BindingDiagnosticCode.PopulationNotMapped, where, node, reference,
                $"{named} has no mapping, so its entities cannot be read. Map the population to a dataset.");
            return null;
        }

        var physical = Named(mapping.Core.Dataset);
        if (catalog.Find(mapping.Core.Dataset) is not { } relation)
        {
            Tell(
                BindingDiagnosticCode.DatasetNotEligible, where, node, reference,
                $"{named} is mapped to a dataset that a query does not read. A query reads the tables of " +
                "transformations, the references, and the datasets of data sources, as AbcDw has them registered. Map the " +
                "population to one of those.",
                physical);
            return null;
        }

        if (!relation.IsReadable)
        {
            Tell(
                BindingDiagnosticCode.DatasetNotReadable, where, node, reference,
                $"{named} is mapped to a dataset that the role queries are read as cannot read. Give that role leave " +
                "to read it, or map the population to a dataset it can read.",
                physical);
            return null;
        }

        Depend("population", entity.PluralId, SemanticDocument.Write(entity));
        Depend("mapping", entity.PluralId, SemanticDocument.Write(mapping));
        return new(entity, mapping, relation);
    }

    /// <summary>The column a field of an entity is read from, when it is there and holds what the field is.</summary>
    private CatalogColumn? ColumnOf(BoundEntity of, string field, ValueKind kind, string where, string? node)
    {
        var reference = $"field '{field}' of entity '{of.Entity.SingularId}'";
        if (of.Mapping.Core.Fields.FirstOrDefault(each => each.Field == field) is not { } mapped)
        {
            Tell(
                BindingDiagnosticCode.FieldNotMapped, where, node, reference,
                $"Field '{field}' of entity '{of.Entity.SingularId}' is not read from the dataset of population " +
                $"'{of.Entity.PluralId}'. Add the field to the mapping of the population.");
            return null;
        }

        var physical = $"{Named(of.Relation.Name)}.{mapped.Column.Name}";
        if (of.Relation.Columns.FirstOrDefault(each => each.Name == mapped.Column.Name) is not { } column)
        {
            Tell(
                BindingDiagnosticCode.ColumnMissing, where, node, reference,
                $"The column that field '{field}' of entity '{of.Entity.SingularId}' is read from is not in the dataset of " +
                $"population '{of.Entity.PluralId}' as it is now. Map the field to a column the dataset has.",
                physical);
            return null;
        }

        if (!MappingRules.CanHold(column.DataKind, kind))
        {
            Tell(
                BindingDiagnosticCode.IncompatibleColumnType, where, node, reference,
                $"Field '{field}' of entity '{of.Entity.SingularId}' is {kind}, and the column it is read from holds another kind " +
                $"of data. Map the field to a column that holds {kind} values, or change what the field is.",
                $"{physical} holds {column.DataKind}");
            return null;
        }

        if (!_columnsRead.TryGetValue(Named(of.Relation.Name), out var read))
        {
            _columnsRead[Named(of.Relation.Name)] = read = new(StringComparer.Ordinal);
        }

        read[column.Name] = column.DataKind;
        return column;
    }

    /// <summary>The kind of the one value that tells the entities of a population apart, when one value does.</summary>
    private ValueKind? KeyKindOf(Population target, string field, string of, string where, string? node)
    {
        if (MappingRules.KeyKindOf(target) is { } kind)
        {
            return kind;
        }

        Tell(
            BindingDiagnosticCode.CompositeRelationTarget, where, node, $"field '{field}' of {of}",
            $"Field '{field}' of {of} leads to entity '{target.SingularId}', which more than one field tells apart, or a field that " +
            "leads to another entity does. A query follows a field only to an entity that one value tells apart, for now.");
        return null;
    }

    /// <summary>
    /// How a relation is known to hold one row for each value of some of its columns, with
    /// none of those columns empty in any row.
    /// </summary>
    private KeyProof? ProofOf(BoundEntity of, IReadOnlyList<SqlColumnName> columns, string where, string? node)
    {
        var names = columns.Select(column => column.Name).ToHashSet(StringComparer.Ordinal);

        // A key of the database over some of the columns holds the relation to one row for
        // each value of all of them. It says nothing of the others being filled: a table
        // with a key on one column and a second that may be empty has rows whose key of
        // both is empty in part. So each column also has to be one that cannot be empty.
        var isOneRowForEach = of.Relation.Keys.Any(key => key.Count > 0 && key.All(names.Contains));
        var isFilled = names.All(name => of.Relation.Columns.Any(column => column.Name == name && !column.IsNullable));
        if (isOneRowForEach && isFilled)
        {
            return KeyProof.EnforcedByDatabase;
        }

        if (of.Relation.CanCheckKeys)
        {
            return KeyProof.CheckedAtExecution;
        }

        Tell(
            BindingDiagnosticCode.UnprovenKey, where, node, of.Entity.Reference.InWords,
            $"Nothing holds the dataset of population '{of.Entity.PluralId}' to one row for each entity, and it cannot be checked as " +
            "the query is asked, since the dataset cannot be read twice the same, as one that is read from another server " +
            "cannot. So an entity could be counted twice. Load the dataset into a table of the warehouse with a " +
            "transformation whose key is on these columns, none of which may be empty, and map the population to that table.",
            $"{Named(of.Relation.Name)} ({string.Join(", ", names.Order(StringComparer.Ordinal))})");
        return null;
    }

    // The source of one node: its relation, and what is joined to it as fields are found

    private sealed class Join
    {
        public required IReadOnlyList<string> Path { get; init; }

        public required string Alias { get; init; }

        public required string FromAlias { get; init; }

        public required SqlColumnName FromColumn { get; init; }

        public required BoundEntity Target { get; init; }

        public required SqlColumnName KeyColumn { get; init; }

        public SortedSet<string> Columns { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// The members a row leads to through one field that leads to many entities, as they are
    /// found while a node is bound: their relation under names of its own, what sets them
    /// against the row, the conditions they meet, and what is worked out from them so far.
    /// </summary>
    private sealed class RelatedInput
    {
        public required string Alias { get; init; }

        /// <summary>
        /// The way to the field that leads to the members, from the entity of the scope: the
        /// field alone where it is a field of that entity, and after the relation fields that
        /// lead to the entity that has it where it is a field of an entity a row leads to.
        /// </summary>
        public required IReadOnlyList<string> Way { get; init; }

        public required EntityPopulationField Through { get; init; }

        /// <summary>The relation of the members and what is joined to it, read under names that start with <see cref="Alias"/>.</summary>
        public required Scope Inner { get; init; }

        public required IReadOnlyList<PlannedKeyColumn> Key { get; init; }

        public required PlannedColumn Owner { get; init; }

        public required PlannedColumn Back { get; init; }

        /// <summary>
        /// The path filters of the context that narrow the members, each with how far along its
        /// path it is at them. None where the members are every entity that leads back. The
        /// same field by the same way is read once for each set of them.
        /// </summary>
        public required QueryPaths Paths { get; init; }

        /// <summary>What those path filters leave of the members: the conditions every member meets before anything is made of them.</summary>
        public required IReadOnlyList<PlannedPredicate> Conditions { get; init; }

        public List<PlannedRelatedMeasure> Measures { get; } = [];

        public PlannedRelated Planned => new()
        {
            Alias = Alias,
            Through = string.Join('.', Way),
            Relation = Through.Relation!,
            Source = new()
            {
                Entity = Inner.Root.Entity.SingularId,
                Relation = Inner.Root.Relation.Name,
                Alias = Alias,
                Key = Key,
                Columns = Inner.Columns,
                Joins = Inner.Joins,

                // What the members themselves lead to, where something asked of them is worked out from that.
                Related = Inner.Related,
            },
            KeyChecks = [.. Inner.KeyChecks],
            Owner = Owner,
            Back = Back,
            Measures = [.. Measures],
            NarrowedAlong = Paths.All.Select(each => new PlannedPathFilter(each.Path.Filter.Id, each.Path.Filter.Through)).ToArray(),
            Conditions = Conditions,
        };
    }

    /// <remarks>
    /// A scope is the same thing at every depth: a relation with one row for each entity, what
    /// is joined to it, and what is worked out beside each of its rows from the members that
    /// row leads to, which are a scope of their own. Nothing in how a scope is built takes
    /// what an aggregate adds up to be a column: it is whatever the scope binds an expression
    /// to. So the members a row leads to can lead to members of their own, and what a row has
    /// of its members can be made one of again over all the rows: each level is a scope, and
    /// is taken together at its own grain. A field that leads to a population is followed from
    /// the row of the scope itself and from any entity that row leads to alike: the members
    /// are then those of that entity, set against its key where it is joined.
    /// </remarks>
    /// <remarks>
    /// A scope knows which path filters of the context narrow what an entity of it leads to.
    /// Each field that leads to many is found with those that go through it, a step further,
    /// so the members a row leads to are a scope that knows what narrows what they lead to in
    /// turn: a selection is carried down as the expressions are followed, and what a field
    /// takes of its members, and what it makes of them, is found among those that are left.
    /// </remarks>
    /// <param name="paths">The path filters of the context that apply to what an entity of the scope leads to.</param>
    /// <param name="alias">The name the relation of the scope is read under. What is joined to it, and what is worked out beside it, is named after it, so that no two scopes of a node share a name.</param>
    private sealed class Scope(QueryBinder binder, BoundEntity root, string node, QueryPaths paths, string alias = Scope.RootAlias)
    {
        public const string RootAlias = "t0";

        private readonly SortedSet<string> _columns = new(StringComparer.Ordinal);
        private readonly List<Join> _joins = [];
        private readonly List<RelatedInput> _related = [];

        /// <summary>The path filters that apply now: those the scope was given, or none while something is found that they do not narrow.</summary>
        private QueryPaths _paths = paths;

        public BoundEntity Root => root;

        /// <summary>The path filters of the context that apply to what an entity of the scope leads to.</summary>
        public QueryPaths Paths { get; } = paths;

        /// <summary>
        /// Finds something as no path filter of the context narrows it: what the application
        /// requires is about the data as it is, whatever the person asking has chosen. What
        /// it reads of the members an entity leads to is read from all of them, beside what
        /// the rest of the node reads of those that are left.
        /// </summary>
        public TFound Unnarrowed<TFound>(Func<TFound> find)
        {
            var narrowing = _paths;
            _paths = QueryPaths.None;
            try
            {
                return find();
            }
            finally
            {
                _paths = narrowing;
            }
        }

        /// <summary>
        /// That an entity of the scope leads to at least one of the members a field leads to,
        /// as the expression of the field and the path filters of the context leave them: how
        /// many there are, set above none.
        /// </summary>
        public PlannedExpression? Match(EntityPopulationField field, string where)
        {
            var what = $"field '{field.Id}' of entity '{root.Entity.SingularId}'";
            if (Led([], root, field, where) is not { } led
                || Made(led.Input, new(null, "count", null, null, IsPart: false, what, led.Taken), $"{field.Id}.count()", where) is not { } left)
            {
                return null;
            }

            var none = $"c{binder._constants.Count}";
            binder._constants.Add(new(none, ValueKind.Integer, "0"));
            return new PlannedFunction
            {
                Kind = ValueKind.Boolean,
                Function = "greater-than",
                Arguments = [left, new PlannedConstant { Kind = ValueKind.Integer, Parameter = none }],
            };
        }

        /// <summary>
        /// Finds the members a field of the scope's entity leads to in the data, with what
        /// narrows them, whether or not anything is made of them. False, with what is in the
        /// way told, when they cannot be found.
        /// </summary>
        public bool Reaches(EntityPopulationField field, string where) => Led([], root, field, where) is not null;

        public List<PlannedKeyCheck> KeyChecks { get; } = [];

        /// <summary>Where the source stands now: what is joined to it, the keys it makes sure of, and what is worked out beside it.</summary>
        public (int Joins, int KeyChecks, int Related) Mark() => (_joins.Count, KeyChecks.Count, _related.Count);

        /// <summary>Takes back what was joined, made sure of, and worked out beside the source since a mark, for something that was tried and could not be read.</summary>
        public void Rewind((int Joins, int KeyChecks, int Related) mark)
        {
            _joins.RemoveRange(mark.Joins, _joins.Count - mark.Joins);
            KeyChecks.RemoveRange(mark.KeyChecks, KeyChecks.Count - mark.KeyChecks);
            _related.RemoveRange(mark.Related, _related.Count - mark.Related);
        }

        public IReadOnlyList<SqlColumnName> Columns => _columns.Select(name => new SqlColumnName(name)).ToArray();

        /// <summary>What is worked out for each row from the members it leads to, one for each field that leads to a population.</summary>
        public IReadOnlyList<PlannedRelated> Related => _related.Select(each => each.Planned).ToArray();

        public IReadOnlyList<PlannedJoin> Joins => _joins
            .Select(join => new PlannedJoin
            {
                Path = join.Path,
                Alias = join.Alias,
                FromAlias = join.FromAlias,
                FromColumn = join.FromColumn,
                Entity = join.Target.Entity.SingularId,
                Relation = join.Target.Relation.Name,
                KeyColumn = join.KeyColumn,
                Columns = join.Columns.Select(name => new SqlColumnName(name)).ToArray(),
            })
            .ToArray();

        /// <summary>
        /// Finds the column at the end of a path from the scope's entity, where a column is
        /// what is needed and nothing else will do: what tells a row from another, and what
        /// holds the key of an entity a row leads to. A field an expression works out is none.
        /// </summary>
        public PlannedColumn? Column(IReadOnlyList<string> steps, string where) =>
            Walk(steps, kindAs: null, where, isColumn: true) as PlannedColumn;

        /// <summary>
        /// Finds what is at the end of a path from the scope's entity, as the data gives it: a
        /// column, reached by joining what the way goes through, what a population says of the
        /// members an entity on the way leads to, or what the expression of a field comes to. A
        /// field that an expression works out as the way to another field is followed to that
        /// field, however many follow one another, and one that a calculation or a condition
        /// works out is that expression, found in the data from the entity the field is of.
        /// </summary>
        public PlannedExpression? Value(IReadOnlyList<string> steps, string where)
        {
            var asked = string.Join('.', steps);
            var way = binder._model.Unfold(root.Entity, steps);
            if (way.Circle is { } circle)
            {
                binder.Tell(
                    BindingDiagnosticCode.CircularDefinition, where, node, $"the path '{asked}' of entity '{root.Entity.SingularId}'",
                    $"The path '{asked}' cannot be read. {circle} Change the expression of one of them.");
                return null;
            }

            if (!way.Steps.SequenceEqual(steps))
            {
                // What the expressions come to is a path of its own, which a model that was never checked may not let it be.
                try
                {
                    binder._model.ResultOf(root.Entity, new FieldExpression { Path = way.Steps });
                }
                catch (ArgumentException refusal)
                {
                    binder.Tell(
                        BindingDiagnosticCode.UnsupportedExpression, where, node, $"the path '{asked}' of entity '{root.Entity.SingularId}'",
                        $"The path '{asked}' comes to '{string.Join('.', way.Steps)}' once the expressions that work its fields out " +
                        $"are followed, and that cannot be read. {refusal.Message}");
                    return null;
                }
            }

            return Walk(way.Steps, way.DeclaredKind, where, isColumn: false);
        }

        /// <summary>Goes the way a path names, joining what it goes through. The same way is joined once, however often it is gone.</summary>
        /// <param name="steps">The way, with no field on it that an expression works out as another way.</param>
        /// <param name="kindAs">The kind of what is found, when the field that was asked for declares it. Otherwise the kind of the field the way ends at.</param>
        private PlannedExpression? Walk(IReadOnlyList<string> steps, ValueKind? kindAs, string where, bool isColumn)
        {
            var at = root;
            var from = alias;
            var columns = _columns;
            var joined = false;
            var way = string.Join('.', steps);
            for (var step = 0; step < steps.Count; step++)
            {
                var id = steps[step];
                var of = $"entity '{at.Entity.SingularId}'";
                if (at.Entity.EntityAttributeFields.FirstOrDefault(each => each.Id == id) is { } attribute)
                {
                    if (!attribute.IsSingle)
                    {
                        binder.Tell(
                            BindingDiagnosticCode.UnsupportedExpression, where, node, $"field '{id}' of {of}",
                            $"Field '{id}' of {of} holds a list or a map, which a query cannot read from the data yet.");
                        return null;
                    }

                    if (attribute.Expression is { } formula)
                    {
                        var worked = $"field '{id}' of {of}";
                        if (isColumn)
                        {
                            binder.Tell(
                                BindingDiagnosticCode.UnsupportedExpression, where, node, worked,
                                $"Field '{id}' of {of} is worked out by an expression, and has no column to read. What tells one " +
                                "row from another, and what holds the key of an entity a row leads to, is read from a column.");
                            return null;
                        }

                        // The field is what its expression comes to for the entity it is of, which is where the way so far
                        // leads: every field the expression names is found from there, by the same joins. It is of the kind
                        // the field declares, whatever the expression gives. A field that names itself, by whatever way
                        // round, is told and not followed.
                        return binder.Following(
                            worked, where, node, () => Bind(formula, where, worked, from: steps.Take(step).ToArray(), kindAs: kindAs ?? attribute.Kind));
                    }

                    if (binder.ColumnOf(at, id, attribute.Kind, where, node) is not { } column)
                    {
                        return null;
                    }

                    columns.Add(column.Name);
                    return new PlannedColumn
                    {
                        Kind = kindAs ?? attribute.Kind,
                        Alias = from,
                        Column = new(column.Name),
                        DataKind = column.DataKind,
                        Path = way,
                        IsNullable = joined || column.IsNullable,
                    };
                }

                if (at.Entity.EntityRelationFields.FirstOrDefault(each => each.Id == id) is { } relation)
                {
                    var target = binder._model.FindBySingular(relation.Target)!;
                    if (binder.KeyKindOf(target, id, of, where, node) is not { } kind
                        || binder.ColumnOf(at, id, kind, where, node) is not { } column)
                    {
                        return null;
                    }

                    columns.Add(column.Name);
                    if (step == steps.Count - 1)
                    {
                        // The entity itself is asked for: it is told by its key, which this row holds.
                        return new PlannedColumn
                        {
                            Kind = kind,
                            Entity = target.SingularId,
                            Alias = from,
                            Column = new(column.Name),
                            DataKind = column.DataKind,
                            Path = way,
                            IsNullable = joined || column.IsNullable,
                        };
                    }

                    if (JoinFor(steps.Take(step + 1).ToArray(), from, new(column.Name), target, kind, where) is not { } join)
                    {
                        return null;
                    }

                    at = join.Target;
                    from = join.Alias;
                    columns = join.Columns;
                    joined = true;
                    continue;
                }

                if (at.Entity.EntityPopulationFields.FirstOrDefault(each => each.Id == id) is { } many)
                {
                    var reference = $"field '{id}' of {of}";

                    // The members are those of the entity the way has led to: the row of the scope itself, or an entity
                    // that row leads to, which is joined, and whose key they are set against. The way goes on through
                    // subsets of their population, each of which takes some of them, to the one thing it says of them.
                    var led = isColumn ? null : Led(steps.Take(step).ToArray(), at, many, where);
                    var next = step + 1;
                    while (led is not null && next < steps.Count - 1 && led.Input.Inner.Root.Entity.FindSubset(steps[next]) is not null)
                    {
                        led = Fewer(led, [steps[next++]], where);
                    }

                    if (isColumn || (led is not null && next != steps.Count - 1))
                    {
                        // Neither a model that was checked nor a query that was described asks for this.
                        binder.Tell(
                            BindingDiagnosticCode.UnsupportedExpression, where, node, reference,
                            $"The path '{way}' cannot be read at {reference}, which leads to a population: " +
                            (isColumn ? "a column is read there." : "what comes after it is one thing the population says of its members, and the path ends there."));
                        return null;
                    }

                    return led is null ? null : RelatedValue(led.Input, steps[next], led.Taken, kindAs, way, where);
                }

                // Neither a model that was checked nor a query that was described names such a way.
                binder.Tell(
                    BindingDiagnosticCode.UnsupportedExpression, where, node, $"field '{id}' of {of}",
                    $"The path '{way}' cannot be followed: {of} has no field '{id}'.");
                return null;
            }

            throw new InvalidOperationException("A path that was described ends at a field.");
        }

        /// <summary>
        /// The members an entity leads to through a field that leads to many entities, found in
        /// the data once for the node however many things are asked of them: the relation their
        /// population is mapped to, the key that keeps each from being counted twice, and the
        /// column by which a member names the entity it belongs to.
        /// </summary>
        /// <param name="to">The relation fields that lead from the entity of the scope to the entity that has the field. None where that is the entity of the scope itself.</param>
        /// <param name="owner">The entity that has the field.</param>
        /// <param name="many">The field.</param>
        /// <param name="narrowed">The path filters of the context that narrow the members, each as far along its path as the members are.</param>
        private RelatedInput? RelatedFor(IReadOnlyList<string> to, BoundEntity owner, EntityPopulationField many, QueryPaths narrowed, string where)
        {
            // The same field by the same way, narrowed alike, is the same members. By another way it is those of another
            // entity, and narrowed otherwise it is others of the same entity, which are read beside these.
            string[] byWay = [.. to, many.Id];
            if (_related.FirstOrDefault(each => each.Way.SequenceEqual(byWay) && each.Paths.Key == narrowed.Key) is { } known)
            {
                return known;
            }

            // A field that an expression works out is taken apart before this: it is what a field that leads back by
            // a relation field leads to, of which the expression takes some. So a relation field is there to find.
            if (many.Relation is not { } leadsBack)
            {
                throw new InvalidOperationException("The members a row leads to are those of a field that leads back by a relation field.");
            }

            // A model that was checked has the population the field leads to.
            if (binder._model.FindByPlural(many.Target) is not { } led)
            {
                binder.Tell(
                    BindingDiagnosticCode.UnsupportedExpression, where, node, $"field '{many.Id}' of entity '{owner.Entity.SingularId}'",
                    $"Field '{many.Id}' of entity '{owner.Entity.SingularId}' leads to population '{many.Target}', which the model does not have.");
                return null;
            }

            if (binder.EntityOf(led.SingularId, where, node) is not { } members)
            {
                return null;
            }

            // What is worked out beside the rows of a node is r1, r2, and so on. Beside the rows of another scope it is named after that scope.
            var input = alias == RootAlias ? $"r{_related.Count + 1}" : $"{alias}r{_related.Count + 1}";
            var inner = new Scope(binder, members, node, narrowed, input);
            var isWhole = true;

            // What tells one member from another, which is what keeps each from being counted twice.
            var key = new List<PlannedKeyColumn>();
            foreach (var field in members.Entity.KeyFields)
            {
                if (inner.Column([field], where) is { } column)
                {
                    key.Add(new(field, column.Column, column.Kind, column.DataKind));
                }
                else
                {
                    isWhole = false;
                }
            }

            if (isWhole && binder.ProofOf(members, key.Select(each => each.Column).ToArray(), where, node) is { } proof)
            {
                inner.KeyChecks.Insert(0, new(members.Entity.PluralId, members.Relation.Name, key.Select(each => each.Column).ToArray(), proof));
            }
            else
            {
                isWhole = false;
            }

            // A member names the entity it belongs to by the relation field that leads back to it, which holds the one
            // value that tells that entity. Where more than one value tells it, that field is not followed, and says so.
            // The entity is told by its key: a column of the scope's own relation, or of the relation it is joined by.
            var back = inner.Column([leadsBack], where);
            var holder = back is not null && owner.Entity.KeyFields is [var only] ? Column([.. to, only], where) : null;

            // What the path filters of the context leave of the members: those that meet the condition of every filter
            // whose path ends at them, and that still lead to a member of every collection a path goes on through.
            // Each is found in the members' own source, which knows what narrows the collections further on.
            var conditions = new List<PlannedPredicate>();
            foreach (var here in narrowed.Here)
            {
                var filter = here.Path.Filter;
                if (inner.Bind(filter.Condition, here.ConditionAt, $"the condition of path filter '{filter.Id}' of the context") is { } met)
                {
                    conditions.Add(new(PredicateOrigin.PathFilter, filter.Id, met));
                }
                else
                {
                    isWhole = false;
                }
            }

            foreach (var (further, _, first) in narrowed.Next())
            {
                if (inner.Match(further, first.StepAt) is { } left)
                {
                    conditions.Add(new(PredicateOrigin.PathMatch, further.Id, left));
                }
                else
                {
                    isWhole = false;
                }
            }

            // The members are every entity that leads back and is left. Which of them a total is made of is for whoever asks to say.
            if (!isWhole || back is null || holder is null)
            {
                return null;
            }

            var found = new RelatedInput
            {
                Alias = input,
                Way = byWay,
                Through = many,
                Inner = inner,
                Key = key,
                Owner = holder,
                Back = back,
                Paths = narrowed,
                Conditions = conditions,
            };
            _related.Add(found);
            return found;
        }

        /// <summary>
        /// Many entities an expression about one entity gives, as they are found in the data: the
        /// members a field leads to by a relation field, which are read once for the node, and
        /// the conditions the expression takes some of them by, each about one of them.
        /// </summary>
        private sealed record Many(RelatedInput Input, IReadOnlyList<Taking> Taken);

        /// <summary>
        /// The entities a field that leads to many leads to. Where a relation field leads back,
        /// they are the members of that field. Where an expression works the field out, they
        /// are what the field it starts from leads to, with what the expression takes of them.
        /// </summary>
        /// <param name="to">The relation fields that lead from the entity of the scope to the entity that has the field. None where that is the entity of the scope itself.</param>
        /// <param name="owner">The entity that has the field.</param>
        /// <param name="many">The field.</param>
        /// <remarks>
        /// The members are narrowed by the path filters of the context that go through the
        /// field as it is named here, which are those that name it and those that name a
        /// field it is worked out from. So the field that leads back is read once for each
        /// set of filters that reaches it by any field worked out from it. A field of an
        /// entity the row leads to is on no path: a path is followed from the row itself.
        /// </remarks>
        private Many? Led(IReadOnlyList<string> to, BoundEntity owner, EntityPopulationField many, string where) =>
            binder.BaseOf(owner.Entity, many, where, node) is { } based
            && RelatedFor(to, owner, based.Field, to.Count == 0 ? _paths.Through(owner.Entity, many) : QueryPaths.None, where) is { } input
                ? new(input, based.Taken)
                : null;

        /// <summary>Some of many entities: those that the subsets of their population take of them, one after another.</summary>
        private Many? Fewer(Many of, IEnumerable<string> subsets, string where)
        {
            var taken = of.Taken;
            foreach (var subset in subsets)
            {
                if (binder.SubsetTaken(of.Input.Inner.Root.Entity, subset, taken, where, node) is not { } fewer)
                {
                    return null;
                }

                taken = fewer;
            }

            return new(of.Input, taken);
        }

        /// <summary>
        /// The many entities an expression about one entity gives: a way of fields that ends at
        /// a field that leads to many or at a subset of what one leads to, those of them a
        /// condition holds for, or a subset read off either.
        /// </summary>
        /// <param name="from">The relation fields that lead from the entity of the scope to the entity the expression is about. None for the entity of the scope itself.</param>
        private Many? ManyOf(Expression expression, IReadOnlyList<string> from, string where, string what)
        {
            switch (expression)
            {
                case FieldExpression { Receiver: null } way:
                    string[] steps = [.. from, .. way.Path];
                    var population = root.Entity;
                    for (var step = 0; step < steps.Length; step++)
                    {
                        var id = steps[step];
                        if (population.EntityRelationFields.FirstOrDefault(each => each.Id == id) is { } relation
                            && binder._model.FindBySingular(relation.Target) is { } target)
                        {
                            population = target;
                            continue;
                        }

                        if (population.EntityPopulationFields.FirstOrDefault(each => each.Id == id) is not { } many)
                        {
                            break;
                        }

                        // The entity that has the field: the row of the scope itself, or one it leads to, which is joined for it.
                        var owner = step == 0 ? root : binder.EntityOf(population.SingularId, where, node);
                        return owner is not null && Led(steps[..step], owner, many, where) is { } led ? Fewer(led, steps[(step + 1)..], where) : null;
                    }

                    break;

                case FieldExpression { Receiver: { } all } subsets:
                    return ManyOf(all, from, where, what) is { } before ? Fewer(before, subsets.Path, where) : null;

                case OperationExpression { Operation: "where", Arguments: [var condition] } some:
                    return ManyOf(some.Receiver, from, where, what) is { } of ? new(of.Input, With(of.Taken, condition, by: null)) : null;
            }

            // Neither a model that was checked nor a query that was described gives many entities any other way.
            binder.Tell(
                BindingDiagnosticCode.UnsupportedExpression, where, node, what,
                $"{char.ToUpperInvariant(what[0])}{what[1..]} takes many entities from '{ExpressionText.Write(expression)}', which is no " +
                "field that leads to many, and nothing taken of one. A query cannot read that from the data.");
            return null;
        }

        /// <summary>
        /// One thing that is said of the members a row leads to, as a value of the row: the
        /// attribute as the members' population says it of all its entities, which is its
        /// expression found in the members' own source, over those of them that were taken.
        /// Each piece of it that makes one of many is worked out from the members once,
        /// however often and by whatever way it is asked, and whichever attributes are worked
        /// out from it.
        /// </summary>
        /// <param name="taken">The conditions some of the members were taken by, each about one of them. None for all of them.</param>
        private PlannedExpression? RelatedValue(
            RelatedInput input, string said, IReadOnlyList<Taking> taken, ValueKind? kindAs, string way, string where)
        {
            // A query that was described asks for an attribute the members' entity declares.
            var population = input.Inner.Root.Entity;
            if (population.FindAttribute(said) is not { } found)
            {
                binder.Tell(
                    BindingDiagnosticCode.UnsupportedExpression, where, node, $"field '{said}' of {population.Reference.InWords}",
                    $"The path '{way}' ends at field '{said}', which {population.Reference.InWords} does not say of its members.");
                return null;
            }

            return binder.BindAttribute(population, found, kindAs, where, node, one => Made(input, one, way, where), taken);
        }

        /// <summary>
        /// One thing made of the members a row leads to, as a value of the row: a count of
        /// them, or the sum, average, smallest, or largest of what each has, over those that
        /// meet the conditions they were taken by. The same thing over the same members is the
        /// same value, whoever asks for it.
        /// </summary>
        private PlannedExpression? Made(RelatedInput input, OneOfMany one, string way, string where)
        {
            var population = input.Inner.Root.Entity;
            var written = one.Written;
            if (input.Measures.FirstOrDefault(each => each.Said == written) is not { } measure)
            {
                // What each member gives, and what a member meets, is whatever the members' own scope binds it to: a
                // column, a calculation, or what a population says of the members that member leads to, which that
                // scope works out beside each member first.
                PlannedExpression? argument = null;
                if (one.Argument is { } each)
                {
                    argument = input.Inner.Bind(each, where, one.What);
                    if (argument is null)
                    {
                        return null;
                    }
                }

                var met = new List<PlannedPredicate>();
                foreach (var taking in one.Conditions)
                {
                    if (binder.Met(input.Inner, taking, where, node, one.What) is not { } bound)
                    {
                        return null;
                    }

                    met.Add(new(PredicateOrigin.Taken, ExpressionText.Write(taking.Condition), bound) { DeclaredBy = taking.By });
                }

                if ((one.Kind ?? binder.KindOf(one, population, argument, where, node)) is not { } kind)
                {
                    return null;
                }

                measure = new()
                {
                    Attribute = one.Attribute?.Id,
                    DeclaredBy = population.Reference,
                    Said = written,
                    IsPart = one.IsPart,
                    Aggregate = one.Operation,
                    Argument = argument,
                    Conditions = met,
                    Kind = kind,

                    // A count is a number whatever it counts, also where it counts nothing.
                    IsNullable = one.Operation is not "count",
                };
                input.Measures.Add(measure);
            }

            return new PlannedRelatedValue
            {
                Kind = one.Kind ?? measure.Kind, Input = input.Alias, Measure = measure, Path = way, IsOfAnEntityLedTo = input.Way.Count > 1,
            };
        }

        private Join? JoinFor(
            IReadOnlyList<string> path, string fromAlias, SqlColumnName fromColumn, Population target, ValueKind kind, string where)
        {
            if (_joins.FirstOrDefault(each => each.Path.SequenceEqual(path)) is { } known)
            {
                return known;
            }

            if (binder.EntityOf(target.SingularId, where, node) is not { } bound
                || binder.ColumnOf(bound, target.KeyFields[0], kind, where, node) is not { } key
                || binder.ProofOf(bound, [new(key.Name)], where, node) is not { } proof)
            {
                return null;
            }

            var join = new Join
            {
                Path = path,

                // What is joined to the relation of a node is j1, j2, and so on. What is joined to another relation is named after it.
                Alias = alias == RootAlias ? $"j{_joins.Count + 1}" : $"{alias}j{_joins.Count + 1}",
                FromAlias = fromAlias,
                FromColumn = fromColumn,
                Target = bound,
                KeyColumn = new(key.Name),
            };
            join.Columns.Add(key.Name);
            _joins.Add(join);
            KeyChecks.Add(new(target.PluralId, bound.Relation.Name, [new(key.Name)], proof));
            return join;
        }

        /// <summary>Finds every field of an expression about one entity, and holds each value it states as a parameter.</summary>
        /// <param name="ranked">
        /// For the expression of a segment: the node that tells its members apart by it, whose
        /// members a rank is among. Null for anything else, where the description lets no rank stand.
        /// </param>
        /// <param name="from">
        /// The relation fields that lead from the entity of the scope to the entity the expression
        /// is about, for the expression of a field of an entity a row leads to: every field it
        /// names is found from there. Null for an expression about the entity of the scope itself.
        /// </param>
        /// <param name="kindAs">The kind of what the expression gives, when the field it works out declares it. Otherwise what its outermost piece gives.</param>
        public PlannedExpression? Bind(
            Expression expression, string where, string what, Ranked? ranked = null, IReadOnlyList<string>? from = null, ValueKind? kindAs = null)
        {
            switch (expression)
            {
                // What is made of many entities the entity leads to: one value of the entity, worked out beside it.
                case OperationExpression done when done.Operation is not "where" && ExpressionOperation.Find(done.Operation) is not null:
                    return ManyOf(done.Receiver, from ?? [], where, what) is { } many
                        ? Made(
                            many.Input,
                            new(null, done.Operation, done.Arguments.FirstOrDefault(), kindAs, IsPart: false, what, many.Taken),
                            ExpressionText.Write(done),
                            where)
                        : null;

                // Something their population says of all its members, read off many entities: over those, for the entity.
                case FieldExpression { Receiver: { } all } said:
                    return ManyOf(all, from ?? [], where, what) is { } of && Fewer(of, said.Path.Take(said.Path.Count - 1), where) is { } some
                        ? RelatedValue(some.Input, said.Path[^1], some.Taken, kindAs, ExpressionText.Write(said), where)
                        : null;

                // Neither a model that was checked nor a query that was described asks one value of these.
                case MembersExpression or OperationExpression:
                    binder.Tell(
                        BindingDiagnosticCode.UnsupportedExpression, where, node, what,
                        $"{char.ToUpperInvariant(what[0])}{what[1..]} says '{ExpressionText.Write(expression)}' where one value of one " +
                        "entity is read, and that gives none. A query cannot read it from the data.");
                    return null;

                case FieldExpression field:
                    return Value(from is null ? field.Path : [.. from, .. field.Path], where);

                case ValueExpression value:
                    var parameter = $"c{binder._constants.Count}";
                    binder._constants.Add(new(parameter, value.Kind, value.Text));
                    return new PlannedConstant { Kind = kindAs ?? value.Kind, Parameter = parameter };

                case FunctionExpression applied:
                    if (ExpressionFunction.Find(applied.Function) is not { IsOfMany: false } function)
                    {
                        binder.Tell(
                            BindingDiagnosticCode.UnsupportedExpression, where, node, what,
                            $"{char.ToUpperInvariant(what[0])}{what[1..]} applies '{applied.Function}' to what one member has, a " +
                            "list or a map. A query cannot work that out from the data yet.");
                        return null;
                    }

                    if (applied.Function is "contains" or "starts-with" && applied.Arguments is not [_, ValueExpression])
                    {
                        binder.Tell(
                            BindingDiagnosticCode.UnsupportedExpression, where, node, what,
                            $"{char.ToUpperInvariant(what[0])}{what[1..]} searches a text for another that is not stated. A query " +
                            "searches only for a text that is written out yet.");
                        return null;
                    }

                    if (applied.Function is "ntile" or "decile" or "quartile")
                    {
                        if (ranked is null || ExpressionFunction.GroupsOf(applied) is not { } groups)
                        {
                            binder.Tell(
                                BindingDiagnosticCode.UnsupportedExpression, where, node, what,
                                $"{char.ToUpperInvariant(what[0])}{what[1..]} ranks the members where no node says which members " +
                                "there are. A rank is read as a segment a node tells its members apart by.");
                            return null;
                        }

                        // What the members are put in the order of is something each has by itself, and the
                        // members are those of the node, found in this node's source.
                        var value = Bind(applied.Arguments[0], where, what, from: from);
                        var among = ranked.Members();
                        return value is null || among is null
                            ? null
                            : new PlannedRank
                            {
                                Kind = ValueKind.Integer,
                                Function = applied.Function,
                                Value = value,
                                Groups = groups,
                                Node = ranked.Node,
                                Among = among,
                            };
                    }

                    var arguments = applied.Arguments.Select(argument => Bind(argument, where, what, ranked, from)).ToArray();
                    return arguments.Any(argument => argument is null) || binder.KindOf(function, arguments!, where, node, what) is not { } kind
                        ? null
                        : new PlannedFunction { Kind = kindAs ?? kind, Function = applied.Function, Arguments = arguments! };

                default:
                    throw new InvalidOperationException("An expression is a field, a value, a function, the members at hand, or an operation.");
            }
        }
    }

    /// <summary>
    /// The kind of value a function gives for what it was found applied to in the data, as the
    /// function itself says it: true or false for a comparison, a whole number for whole
    /// numbers added, subtracted, or multiplied, and a number that may have a fraction where
    /// one of them may have, or where they are divided.
    /// </summary>
    /// <remarks>A model that was checked applies no function to what it does not take, so the refusal is for one that never was.</remarks>
    private ValueKind? KindOf(ExpressionFunction function, IReadOnlyList<PlannedExpression> arguments, string where, string node, string what)
    {
        try
        {
            return function
                .Gives(arguments
                    .Select(argument => new ExpressionResult
                    {
                        // A stated value is of no one member.
                        Level = argument is PlannedConstant ? null : ExpressionLevel.Member,
                        Kind = argument.Entity is null ? argument.Kind : null,
                        Entity = argument.Entity,
                    })
                    .ToArray())
                .Kind;
        }
        catch (ArgumentException refusal)
        {
            Tell(
                BindingDiagnosticCode.UnsupportedExpression, where, node, what,
                $"{char.ToUpperInvariant(what[0])}{what[1..]} cannot be read. {refusal.Message}");
            return null;
        }
    }

    /// <summary>The node whose members a rank is among, with the way to those members as the node at hand reads them.</summary>
    /// <param name="Node">The ID of the node that tells its members apart by the segment.</param>
    /// <param name="Members">Gives its members, found in the source of the node at hand, or null when they cannot be. Asked for only where a rank is met.</param>
    private sealed record Ranked(string Node, Func<PlannedMembership?> Members);

    // What stands for an entity

    /// <summary>
    /// An output that holds an entity, with what stands for the entity where it is shown: the
    /// field its entity names for that, read from the entity by going one step on from the way
    /// to it. The output stays its key, which is what tells it apart.
    /// </summary>
    /// <remarks>
    /// What stands for an entity is how it is shown, and no part of what the query asks: where
    /// it cannot be read, since the entity is not mapped, the reader may not read it, or
    /// nothing holds it to one row for each entity, the output shows its key and says why, and
    /// nothing else of the node is kept from being read. Nothing is added where the entity
    /// names no such field, or names the one that tells it apart already.
    /// </remarks>
    /// <param name="output">The output, bound to its key.</param>
    /// <param name="way">The fields from the node's entity to the entity, when the output is a way of fields. Null when it is worked out otherwise.</param>
    private PlannedOutput Represented(PlannedOutput output, IReadOnlyList<string>? way, Scope scope, string where)
    {
        if (output.Entity is not { } id
            || way is null
            || _model.FindBySingular(id) is not { RepresentationField: { } field } entity
            || entity.KeyFields is [var key] && key == field)
        {
            return output;
        }

        var mark = scope.Mark();
        _tried = [];
        try
        {
            if (scope.Value([.. way, field], where) is { } shown)
            {
                return With(output, field, shown, notShown: null);
            }

            scope.Rewind(mark);
            return With(output, field, shown: null, _tried.FirstOrDefault()?.Message ?? $"Field '{field}' of entity '{id}' cannot be read.");
        }
        finally
        {
            _tried = null;
        }

        static PlannedOutput With(PlannedOutput output, string field, PlannedExpression? shown, string? notShown) => new()
        {
            Id = output.Id,
            Kind = output.Kind,
            Entity = output.Entity,
            IsNullable = output.IsNullable,
            Value = output.Value,
            Shown = shown,
            ShownField = field,
            NotShown = notShown,
        };
    }

    // A node

    private PlannedNode? BindNode(QueryNodeDescription described, string path)
    {
        var id = described.Id;
        var query = _nodes[id];
        PlannedNode? planned = null;
        if (EntityOf(described.Entity, $"{path}.source", id) is { } bound)
        {
            planned = BindNode(described, query, path, new Scope(this, bound, id, described.PathsFound));
        }

        // The nodes below are bound whatever became of this one, so that all that is in the way is told at once.
        var children = new List<PlannedChild>();
        for (var at = 0; at < described.Children.Count; at++)
        {
            var child = described.Children[at];
            if (BindNode(child.Node, $"{path}.children[{at}].node") is { } below)
            {
                children.Add(new(child.Scope, child.Through, below));
            }
        }

        return planned is null || children.Count < described.Children.Count
            ? null
            : new()
            {
                Id = planned.Id,
                Kind = planned.Kind,
                Path = planned.Path,
                Source = planned.Source,
                KeyChecks = planned.KeyChecks,
                Members = planned.Members,
                Identity = planned.Identity,
                Outputs = planned.Outputs,
                Sorts = planned.Sorts,
                Ancestors = planned.Ancestors,
                Children = children,
            };
    }

    /// <summary>Binds everything of one node but its children.</summary>
    private PlannedNode? BindNode(QueryNodeDescription described, QueryNode query, string path, Scope scope)
    {
        var id = described.Id;
        var entity = scope.Root.Entity;
        var isWhole = true;

        // The key of the entity, which tells one row of the source from another, shown or not.
        var key = new List<PlannedKeyColumn>();
        foreach (var field in entity.KeyFields)
        {
            if (scope.Column([field], $"{path}.source") is { } column)
            {
                key.Add(new(field, column.Column, column.Kind, column.DataKind));
            }
            else
            {
                isWhole = false;
            }
        }

        if (isWhole && ProofOf(scope.Root, key.Select(each => each.Column).ToArray(), $"{path}.source", id) is { } proof)
        {
            scope.KeyChecks.Insert(0, new(entity.PluralId, scope.Root.Relation.Name, key.Select(each => each.Column).ToArray(), proof));
        }
        else
        {
            isWhole = false;
        }

        var members = BindMembers(described.Members, scope, path, id, out _);
        isWhole &= members is not null;

        var identity = new List<PlannedIdentity>();
        var outputs = new List<PlannedOutput>();
        if (query is MemberQueryNode)
        {
            foreach (var part in described.Identity)
            {
                if (scope.Column([part.Field!], $"{path}.source") is { } column)
                {
                    identity.Add(new(part.Field!, $"{id}.{part.Field}", column, IsNullable: false, part.Output));
                }
            }

            for (var at = 0; at < described.Columns.Count; at++)
            {
                var column = described.Columns[at];
                var way = column.Path!.Split('.');
                if (scope.Value(way, $"{path}.fields[{at}].path") is { } value)
                {
                    outputs.Add(Represented(
                        new() { Id = column.Id, Kind = value.Kind, Entity = value.Entity, IsNullable = column.Nullable, Value = value },
                        way,
                        scope,
                        $"{path}.fields[{at}].path"));
                }
                else
                {
                    isWhole = false;
                }
            }
        }
        else
        {
            var aggregate = (AggregateQueryNode)query;
            var asked = _model.ResolvePopulation(described.Source);
            for (var at = 0; at < described.Columns.Count; at++)
            {
                var column = described.Columns[at];
                PlannedOutput? output;
                if (column.Segment is { } segment)
                {
                    var where = $"{path}.segments[{at}].segment";
                    // A segment that is an entity is one its expression reaches by a way of fields.
                    output = BindSegment(asked, segment.Segment, scope, where, id, () => members) is { } value
                        ? Represented(
                            new() { Id = column.Id, Kind = value.Kind, Entity = value.Entity, IsNullable = column.Nullable, Value = value },
                            asked.FindSegment(segment.Segment)!.Expression is FieldExpression { Receiver: null } reached ? reached.Path : null,
                            scope,
                            where)
                        : null;
                    if (output is not null)
                    {
                        identity.Add(new(segment.Segment, $"{id}.{segment.Segment}", output.Value, IsNullable: true, column.Id));
                    }
                }
                else if (column.Subset is { } counted)
                {
                    // The subsets come after everything else a node asks for.
                    var subsetAt = at - aggregate.Segments.Count - aggregate.Attributes.Count - aggregate.Calculations.Count;
                    output = BindSubsetCount(counted, scope, $"{path}.subsets[{subsetAt}].subset", id) is { } bound
                        ? new() { Id = column.Id, Kind = bound.Kind, IsNullable = false, Value = bound }
                        : null;
                }
                else if (column.Measure is { } measure)
                {
                    var attributeAt = at - aggregate.Segments.Count;
                    var where = attributeAt < aggregate.Attributes.Count
                        ? $"{path}.attributes[{attributeAt}].attribute"
                        : $"{path}.calculations[{attributeAt - aggregate.Attributes.Count}].measure.attribute";
                    output = BindMeasure(measure, scope, where, id) is { } bound
                        ? new() { Id = column.Id, Kind = bound.Kind, IsNullable = column.Nullable, Value = bound }
                        : null;
                }
                else
                {
                    // The two are kept apart: each is worked out over its own rows, and only then is one divided by the other.
                    var calculation = at - aggregate.Segments.Count - aggregate.Attributes.Count;
                    var parts = column.Divide!
                        .Select((part, of) => BindMeasure(part, scope, $"{path}.calculations[{calculation}].divide[{of}].attribute", id))
                        .ToArray();
                    output = parts.Any(part => part is null)
                        ? null
                        : new()
                        {
                            Id = column.Id,
                            Kind = ValueKind.Number,
                            IsNullable = true,
                            Value = new PlannedFunction { Kind = ValueKind.Number, Function = "divide", Arguments = parts! },
                        };
                }

                if (output is null)
                {
                    isWhole = false;
                }
                else
                {
                    outputs.Add(output);
                }
            }
        }

        // Every collection a path filter of the context starts with is found in the data, whether or not anything of
        // the query reads it: a filter that cannot be found is in the way of the query, and what it reads is among
        // what the plan was made from.
        if (described.RowPath.Count == 1)
        {
            foreach (var (field, _, first) in scope.Paths.Next())
            {
                isWhole &= scope.Reaches(field, first.StepAt);
            }
        }

        // What the query asks the rows to be ordered by, and then every part of the identity it did not name.
        var sorts = described.Sorts.Select(sort => new PlannedSort(sort.Output, null, sort.Direction, IsTieBreaker: false)).ToList();
        foreach (var part in identity)
        {
            if (part.Output is null || sorts.All(sort => sort.Output != part.Output))
            {
                sorts.Add(new(part.Output, part.Output is null ? part.Component : null, QuerySortDirection.Ascending, IsTieBreaker: true));
            }
        }

        var ancestors = new List<PlannedAncestor>();
        foreach (var above in described.RowPath.Take(described.RowPath.Count - 1))
        {
            var (ancestor, ancestorPath) = _described[above];
            var values = new List<PlannedAncestorValue>();
            foreach (var part in ancestor.Identity)
            {
                var component = part.Segment ?? part.Field!;
                var kind = part.Kind
                    ?? KeyKindOf(_model.FindBySingular(part.Entity!)!, component, $"node '{above}'", ancestorPath, above);
                if (kind is null)
                {
                    isWhole = false;
                    continue;
                }

                values.Add(new(component, $"{above}.{component}", kind.Value, IsNullable: part.Segment is not null));
            }

            ancestors.Add(new(above, values));
        }

        return !isWhole
            ? null
            : new()
            {
                Id = id,
                Kind = described.Kind,
                Path = path,
                Source = new()
                {
                    Entity = entity.SingularId,
                    Relation = scope.Root.Relation.Name,
                    Alias = Scope.RootAlias,
                    Key = key,
                    Columns = scope.Columns,
                    Joins = scope.Joins,
                    Related = scope.Related,
                },
                KeyChecks = [.. scope.KeyChecks],
                Members = members!,
                Identity = identity,
                Outputs = outputs,
                Sorts = sorts,
                Ancestors = ancestors,
                Children = [],
            };
    }

    /// <summary>What gives a segment for each member: the expression of the segment, as the population that has it declares it.</summary>
    /// <param name="node">The node that tells its members apart by the segment: the node at hand, or one above it whose row it is within.</param>
    /// <param name="members">Gives the members of that node, as the node at hand reads them: a segment that ranks, ranks among those.</param>
    private PlannedExpression? BindSegment(
        Population of, string segment, Scope scope, string where, string node, Func<PlannedMembership?> members)
    {
        var found = of.FindSegment(segment)!;
        var reference = $"segment '{segment}' of {of.Reference.InWords}";
        if (found.Expression is not { } expression)
        {
            Tell(
                BindingDiagnosticCode.SegmentNotWorkedOut, where, node, reference,
                $"Segment '{segment}' of {of.Reference.InWords} has no expression, so nothing tells which value a member " +
                "has for it. Give the segment an expression for a query to group by it.");
            return null;
        }

        return scope.Bind(expression, where, reference, new Ranked(node, members));
    }

    /// <summary>
    /// A measure as it is worked out: the expression of its attribute, where the attribute is
    /// declared, over the rows the description says it is over. Every piece of the expression
    /// that makes one of many is worked out over those same rows.
    /// </summary>
    private PlannedExpression? BindMeasure(QueryMeasureDescription measure, Scope scope, string where, string node)
    {
        var population = _model.ResolvePopulation(measure.DeclaredBy);
        var declared = population.FindAttribute(measure.Attribute)!;
        var members = BindMembers(measure.Members, scope, where, node, out var isPerRow);

        // What the measure itself asks of the members it counts is one more condition they meet, kept apart from
        // those of the node. The same filter written twice names the same members.
        if (measure.Filter is { } filter)
        {
            const string asked = ".attribute";
            var at = where.EndsWith(asked, StringComparison.Ordinal) ? $"{where[..^asked.Length]}.filter" : where;
            var met = scope.Bind(filter, at, $"the filter of a measure of node '{node}'");
            members = met is null || members is null
                ? null
                : new()
                {
                    Start = members.Start,
                    Predicates = [.. members.Predicates, new(PredicateOrigin.Measure, ExpressionText.Write(filter), met)],
                    Rows = members.Rows,
                };
        }

        // Where the members cannot be found, the expression is still looked for, so that all that is in the way is told at once.
        var over = members ?? new() { Predicates = [], Rows = [] };
        var found = BindAttribute(population, declared, kindAs: null, where, node, one =>
        {
            // What each member gives, and what a member meets, is whatever the scope binds it to, also what a
            // population says of the members that member leads to: what a customer's orders come to, added up over
            // the customers.
            PlannedExpression? argument = null;
            if (one.Argument is { } each)
            {
                argument = scope.Bind(each, where, one.What);
                if (argument is null)
                {
                    return null;
                }
            }

            // What the expression takes some of the members by is one more condition they meet, for this piece alone:
            // what stands beside it in the same expression is over members of its own.
            var taken = new List<PlannedPredicate>();
            foreach (var taking in one.Conditions)
            {
                if (Met(scope, taking, where, node, one.What) is not { } met)
                {
                    return null;
                }

                taken.Add(new(PredicateOrigin.Taken, ExpressionText.Write(taking.Condition), met) { DeclaredBy = taking.By });
            }

            return (one.Kind ?? KindOf(one, population, argument, where, node)) is not { } kind
                ? null
                : new PlannedMeasure
                {
                    Attribute = one.Attribute!.Id,
                    DeclaredBy = measure.DeclaredBy,
                    IsPart = one.IsPart,
                    Scope = measure.Scope,
                    Aggregate = one.Operation,
                    Argument = argument,
                    Kind = kind,
                    Members = taken.Count == 0 ? over : new() { Start = over.Start, Predicates = [.. over.Predicates, .. taken], Rows = over.Rows },
                    IsPerRow = isPerRow,
                };
        });
        return members is null ? null : found;
    }

    /// <summary>
    /// How many of the members of a row a subset holds, found in the data: a count over the
    /// members of the row that meet what the subset takes them by. It is the subset as the
    /// population says it, taken of those members, so it counts none the row does not have.
    /// </summary>
    private PlannedMeasure? BindSubsetCount(QuerySubsetDescription counted, Scope scope, string where, string node)
    {
        var population = _model.ResolvePopulation(counted.DeclaredBy);
        var members = BindMembers(counted.Members, scope, where, node, out var isPerRow);
        var what = $"field '{counted.Subset}' of {population.Reference.InWords}";

        // Where the members cannot be found, the subset is still looked for, so that all that is in the way is told at once.
        if (SubsetTaken(population, counted.Subset, [], where, node) is not { } conditions)
        {
            return null;
        }

        var taken = new List<PlannedPredicate>();
        foreach (var taking in conditions)
        {
            if (Met(scope, taking, where, node, what) is not { } met)
            {
                return null;
            }

            taken.Add(new(PredicateOrigin.Taken, ExpressionText.Write(taking.Condition), met) { DeclaredBy = taking.By });
        }

        return members is null
            ? null
            : new()
            {
                Subset = counted.Subset,
                DeclaredBy = counted.DeclaredBy,
                Scope = QueryMeasureScope.Current,
                Aggregate = "count",
                Kind = ValueKind.Integer,
                Members = taken.Count == 0 ? members : new() { Start = members.Start, Predicates = [.. members.Predicates, .. taken], Rows = members.Rows },
                IsPerRow = isPerRow,
            };
    }

    /// <summary>
    /// One thing that is made of many entities: a count of them, or the sum, average, smallest,
    /// or largest of one thing each has, over those of them that meet the conditions an
    /// expression took some of them by.
    /// </summary>
    /// <param name="Attribute">The attribute whose expression the piece stands in. Null where an expression about one entity makes it of the entities a field leads to, and no attribute says it.</param>
    /// <param name="Operation">What makes one of them: <c>count</c>, <c>sum</c>, <c>average</c>, <c>minimum</c>, or <c>maximum</c>.</param>
    /// <param name="Argument">What each of them gives to it, as an expression about one of them. Null for a count.</param>
    /// <param name="Kind">The kind of what it gives, when the piece is the whole of an expression whose attribute or field declares it. Null for a piece of a larger expression, which gives what its operation gives.</param>
    /// <param name="IsPart">Whether the attribute is worked out from more than this piece.</param>
    /// <param name="What">Whose expression it stands in, in the words a message names it by: the attribute, or a field of an entity.</param>
    /// <param name="Conditions">The conditions some of the entities were taken by, each about one of them. None where it is made of all of them.</param>
    private sealed record OneOfMany(
        PopulationAttributeField? Attribute,
        string Operation,
        Expression? Argument,
        ValueKind? Kind,
        bool IsPart,
        string What,
        IReadOnlyList<Taking> Conditions)
    {
        /// <summary>
        /// The thing as it is written, with the conditions in one order whatever order they
        /// were taken in: what tells it from another thing made of the same entities.
        /// </summary>
        public string Written =>
            $"{Operation}({(Argument is null ? "" : ExpressionText.Write(Argument))})"
            + (Conditions.Count == 0
                ? ""
                : $" where {string.Join(" and ", Conditions.Select(each => ExpressionText.Write(each.Condition)).Order(StringComparer.Ordinal))}");
    }

    /// <summary>The kind of value one thing made of many entities gives, for what each of them was found to give in the data.</summary>
    /// <remarks>A model that was checked makes one of nothing that cannot be, so the refusal is for one that never was.</remarks>
    private ValueKind? KindOf(OneOfMany one, Population of, PlannedExpression? argument, string where, string node)
    {
        try
        {
            var operation = ExpressionOperation.Find(one.Operation) ?? throw new ArgumentException($"There is no operation '{one.Operation}'.");
            ExpressionResult[] given = argument is null
                ? []
                :
                [
                    new()
                    {
                        // A stated value is of no one member.
                        Level = argument is PlannedConstant ? null : ExpressionLevel.Member,
                        Kind = argument.Entity is null ? argument.Kind : null,
                        Entity = argument.Entity,
                    },
                ];
            return operation.Gives(new() { Level = ExpressionLevel.Member, Population = of.PluralId }, given).Kind;
        }
        catch (ArgumentException refusal)
        {
            Tell(
                BindingDiagnosticCode.UnsupportedExpression, where, node, one.What,
                $"{char.ToUpperInvariant(one.What[0])}{one.What[1..]} cannot be read. {refusal.Message}");
            return null;
        }
    }

    // Many entities an expression gives

    /// <summary>
    /// A condition some entities are taken by, about one of them, and the definition whose
    /// expression takes them by it.
    /// </summary>
    /// <param name="Condition">The condition.</param>
    /// <param name="By">
    /// The field that leads to many, or the subset, whose expression says the condition, in
    /// the words a message names it by. Null where the expression that is being found in the
    /// data says it itself.
    /// </param>
    private sealed record Taking(Expression Condition, string? By);

    /// <summary>
    /// A condition added to those some entities were taken by, unless it is among them: the
    /// same condition asked twice takes no more away, and is asked once.
    /// </summary>
    /// <param name="by">The definition whose expression says the condition, as <see cref="Taking.By"/> has it.</param>
    private static IReadOnlyList<Taking> With(IReadOnlyList<Taking> taken, Expression condition, string? by)
    {
        var written = ExpressionText.Write(condition);
        return taken.Any(each => ExpressionText.Write(each.Condition) == written) ? taken : [.. taken, new(condition, by)];
    }

    /// <summary>
    /// Finds a condition some entities were taken by in the data, as a part of the definition
    /// that takes them by it: a condition that reads that definition again, by whatever way
    /// round, is told as the circle it is, and not followed.
    /// </summary>
    /// <param name="scope">The scope of the entities, in which the condition is about one of them.</param>
    /// <param name="what">Whose expression is being found, where the condition is its own.</param>
    private PlannedExpression? Met(Scope scope, Taking taking, string where, string node, string what) =>
        taking.By is { } by
            ? Following(by, where, node, () => scope.Bind(taking.Condition, where, by))
            : scope.Bind(taking.Condition, where, what);

    /// <summary>
    /// What a field that leads to many comes to: the field that leads back by a relation
    /// field, which is where the entities are read, and the conditions that are taken of
    /// what that field leads to, each about one of those entities.
    /// </summary>
    private sealed record Based(EntityPopulationField Field, IReadOnlyList<Taking> Taken);

    /// <summary>
    /// Takes a field that leads to many apart. One that leads back by a relation field is
    /// itself, with nothing taken. One that an expression works out is the field its
    /// expression starts from, taken apart the same way, with what the expression takes of it:
    /// the open orders of a customer as <c>orders.open-orders</c> are its orders, of which the
    /// subset takes the open ones.
    /// </summary>
    /// <param name="owner">The population whose entity has the field.</param>
    private Based? BaseOf(Population owner, EntityPopulationField many, string where, string node)
    {
        if (many.Expression is not { } formula)
        {
            return new(many, []);
        }

        // A field that names itself, by whatever way round, is told and not followed.
        var what = $"field '{many.Id}' of entity '{owner.SingularId}'";
        return Following(what, where, node, () => BaseOf(owner, formula, what, where, node));
    }

    /// <summary>The same for the expression of such a field: a way that starts at a field of the entity that leads to many, those of them a condition holds for, or a subset read off either.</summary>
    private Based? BaseOf(Population owner, Expression formula, string what, string where, string node)
    {
        switch (formula)
        {
            case FieldExpression { Receiver: null, Path: [var first, ..] } way
                when owner.EntityPopulationFields.FirstOrDefault(each => each.Id == first) is { } start && _model.FindByPlural(start.Target) is { } members:
                return BaseOf(owner, start, where, node) is { } based && Fewer(members, way.Path.Skip(1), based.Taken, where, node) is { } taken
                    ? new(based.Field, taken)
                    : null;

            case FieldExpression { Receiver: { } all } off:
                return BaseOf(owner, all, what, where, node) is { } before
                    && _model.FindByPlural(before.Field.Target) is { } some
                    && Fewer(some, off.Path, before.Taken, where, node) is { } fewer
                        ? new(before.Field, fewer)
                        : null;

            case OperationExpression { Operation: "where", Arguments: [var condition] } those:
                return BaseOf(owner, those.Receiver, what, where, node) is { } of ? new(of.Field, With(of.Taken, condition, what)) : null;
        }

        // A model that was checked starts such a field from a field of its own entity that leads to many.
        Tell(
            BindingDiagnosticCode.UnsupportedExpression, where, node, what,
            $"{char.ToUpperInvariant(what[0])}{what[1..]} leads to many entities by '{ExpressionText.Write(formula)}', which does not start " +
            "from a field of its own entity that leads to many. A query cannot read such a field from the data yet.");
        return null;
    }

    /// <summary>The conditions some entities meet once subsets of their population have each taken some of them, one after another.</summary>
    private IReadOnlyList<Taking>? Fewer(Population of, IEnumerable<string> subsets, IReadOnlyList<Taking> given, string where, string node)
    {
        var taken = given;
        foreach (var subset in subsets)
        {
            if (SubsetTaken(of, subset, taken, where, node) is not { } fewer)
            {
                return null;
            }

            taken = fewer;
        }

        return taken;
    }

    /// <summary>
    /// The conditions the entities a subset holds meet, where it is taken of entities that met
    /// some already: those, and what the expression of the subset takes of the members at
    /// hand, which are those entities.
    /// </summary>
    private IReadOnlyList<Taking>? SubsetTaken(Population of, string id, IReadOnlyList<Taking> given, string where, string node)
    {
        var what = $"field '{id}' of {of.Reference.InWords}";
        if (of.FindSubset(id) is not { } subset)
        {
            // Neither a model that was checked nor a query that was described takes some of them by anything else.
            Tell(
                BindingDiagnosticCode.UnsupportedExpression, where, node, what,
                $"Field '{id}' of {of.Reference.InWords} is no subset of it, so nothing says which of its members are meant.");
            return null;
        }

        // A subset that is taken of itself, by whatever way round, is told and not followed.
        return Following(what, where, node, () => TakenBy(of, subset.Expression, given, where, node, what, by: what));
    }

    /// <summary>
    /// The conditions the entities meet that an expression gives, where it starts from the
    /// members at hand: what those met already, and every condition the expression takes
    /// some of them by, a <c>where</c> and a subset alike.
    /// </summary>
    /// <param name="of">The population whose members they are.</param>
    /// <param name="given">The conditions the members at hand met already. None where they are all there are.</param>
    /// <param name="by">The subset whose expression it is, as <see cref="Taking.By"/> has it. Null for the expression that is being found in the data itself.</param>
    private IReadOnlyList<Taking>? TakenBy(
        Population of, Expression expression, IReadOnlyList<Taking> given, string where, string node, string what, string? by)
    {
        switch (expression)
        {
            case MembersExpression:
                return given;

            case OperationExpression { Operation: "where", Arguments: [var condition] } those:
                return TakenBy(of, those.Receiver, given, where, node, what, by) is { } before ? With(before, condition, by) : null;

            case FieldExpression { Receiver: { } all } off:
                return TakenBy(of, all, given, where, node, what, by) is { } some ? Fewer(of, off.Path, some, where, node) : null;
        }

        // Neither a model that was checked nor a query that was described takes the members at hand any other way.
        Tell(
            BindingDiagnosticCode.UnsupportedExpression, where, node, what,
            $"{char.ToUpperInvariant(what[0])}{what[1..]} takes entities from '{ExpressionText.Write(expression)}', which does not start from " +
            "the members at hand. A query cannot read that from the data.");
        return null;
    }

    /// <summary>
    /// Finds what a population says of all its members in the data: the expression of an
    /// attribute, piece for piece. A piece that makes one of many is handed to whoever asks,
    /// who knows which members there are: those of a row, or those a row leads to. It says
    /// which of them it is made of: all, or those a <c>where</c> or a subset takes. A name
    /// that stands outside every such piece is another attribute of the population, whose
    /// expression takes its place, over the same members, and an attribute that is read off
    /// some of the members is its expression over those. Everything else is a function of
    /// those pieces and of stated values, as it is written.
    /// </summary>
    /// <param name="of">The population that declares the attribute.</param>
    /// <param name="declared">The attribute.</param>
    /// <param name="kindAs">The kind of what is found, when a field that is worked out as the way to the attribute declares it. Otherwise the kind the attribute declares.</param>
    /// <param name="made">Gives what works one piece that makes one of many out over the members at hand, or null when it cannot be found.</param>
    /// <param name="taken">The conditions the members at hand were taken by before the attribute was asked of them, each about one of them. Null where they are all there are.</param>
    private PlannedExpression? BindAttribute(
        Population of,
        PopulationAttributeField declared,
        ValueKind? kindAs,
        string where,
        string node,
        Func<OneOfMany, PlannedExpression?> made,
        IReadOnlyList<Taking>? taken = null)
    {
        var said = $"Attribute '{declared.Id}' of {of.Reference.InWords}";
        var reference = $"attribute '{declared.Id}' of {of.Reference.InWords}";
        if (declared.Expression is not { } expression)
        {
            Tell(
                BindingDiagnosticCode.AttributeNotWorkedOut, where, node, reference,
                $"{said} has no expression, so nothing says how it is worked out " +
                "from the members. Give the attribute an expression for a query to work it out.");
            return null;
        }

        if (!declared.IsSingle)
        {
            Tell(
                BindingDiagnosticCode.UnsupportedExpression, where, node, reference,
                $"{said} holds a list or a map, which a query cannot work out from the data yet.");
            return null;
        }

        // An attribute that names itself, by whatever way round, is told and not followed.
        var atHand = taken ?? [];
        return Following(reference, where, node, () => Piece(expression, kindAs ?? declared.Kind, isWhole: true));

        PlannedExpression? Piece(Expression piece, ValueKind? kind, bool isWhole)
        {
            switch (piece)
            {
                case ValueExpression value:
                    var parameter = $"c{_constants.Count}";
                    _constants.Add(new(parameter, value.Kind, value.Text));
                    return new PlannedConstant { Kind = kind ?? value.Kind, Parameter = parameter };

                // What is made of the members at hand, or of those of them an expression takes.
                case OperationExpression done when done.Operation is not "where" && ExpressionOperation.Find(done.Operation) is not null:
                    return TakenBy(of, done.Receiver, atHand, where, node, reference, by: null) is { } those
                        ? made(new(declared, done.Operation, done.Arguments.FirstOrDefault(), kind, IsPart: !isWhole, reference, those))
                        : null;

                // Something the population says of all its members, read off some of them: its expression stands in
                // its place, over those.
                case FieldExpression { Receiver: { } all } off:
                    if (TakenBy(of, all, atHand, where, node, reference, by: null) is not { } some
                        || Fewer(of, off.Path.Take(off.Path.Count - 1), some, where, node) is not { } fewer)
                    {
                        return null;
                    }

                    if (of.FindAttribute(off.Path[^1]) is { } read)
                    {
                        return BindAttribute(of, read, kind, where, node, made, fewer);
                    }

                    // Neither a model that was checked nor a query that was described reads anything else off them.
                    Tell(
                        BindingDiagnosticCode.UnsupportedExpression, where, node, reference,
                        $"{said} reads '{off.Path[^1]}' off some of its members, which {of.Reference.InWords} does not say of them.");
                    return null;

                // Neither a model that was checked nor a query that was described asks one value of these.
                case MembersExpression or OperationExpression:
                    Tell(
                        BindingDiagnosticCode.UnsupportedExpression, where, node, reference,
                        $"{said} says '{ExpressionText.Write(piece)}' where one value of all its members is read, and that gives none. " +
                        "A query cannot read it from the data.");
                    return null;

                // Another thing the population says of the same members: its expression stands in its place.
                case FieldExpression { Path: [var other] } when of.FindAttributeNamed(other, within: declared.Id) is { } named:
                    return BindAttribute(of, named, kind, where, node, made, atHand);

                // Neither a model that was checked nor a query that was described sets what each member has beside what all have.
                case FieldExpression field:
                    Tell(
                        BindingDiagnosticCode.UnsupportedExpression, where, node, reference,
                        $"{said} names '{string.Join('.', field.Path)}' outside every function that makes one of many, where a " +
                        $"name is something else {of.Reference.InWords} says of all its members, and it says no such thing. What " +
                        "each member has is made one of first, as by a sum.");
                    return null;

                // A model that was checked makes one of many entities with an operation, which says whose they are. One
                // that was never checked can still say it with a function, as it was written before there were
                // operations: that is told in the model's own words, with what to write, and nothing is read as it was.
                case FunctionExpression applied when ExpressionFunction.Find(applied.Function) is { IsOfMany: true }:
                    string why;
                    try
                    {
                        _model.ResultOfAll(of, applied);
                        why = $"It applies '{applied.Function}' to what one member has, a list or a map, which a query cannot work out from the data yet.";
                    }
                    catch (ArgumentException refusal)
                    {
                        why = refusal.Message;
                    }

                    Tell(BindingDiagnosticCode.UnsupportedExpression, where, node, reference, $"{said} cannot be read. {why}");
                    return null;

                case FunctionExpression applied:
                    if (ExpressionFunction.Find(applied.Function) is not { } combines)
                    {
                        Tell(BindingDiagnosticCode.UnsupportedExpression, where, node, reference, $"{said} cannot be read. There is no function '{applied.Function}'.");
                        return null;
                    }

                    var arguments = applied.Arguments.Select(argument => Piece(argument, kind: null, isWhole: false)).ToArray();
                    return arguments.Any(argument => argument is null) || KindOf(combines, arguments!, where, node, reference) is not { } gives
                        ? null
                        : new PlannedFunction { Kind = kind ?? gives, Function = applied.Function, Arguments = arguments! };

                default:
                    throw new InvalidOperationException("An expression is a field, a value, a function, the members at hand, or an operation.");
            }
        }
    }

    // Which rows count

    /// <summary>
    /// Puts the members of the description back to what they name: the field they are led to
    /// by to what its expression takes of them, each ID of the context and of a node to its
    /// condition, each row above to the values that are asked for. Every one is applied: one
    /// that cannot be found is in the way, and is never passed over.
    /// </summary>
    /// <param name="isOfOwnRow">Whether the members are within a row of the node itself: they are then worked out for each of its rows.</param>
    private PlannedMembership? BindMembers(QueryMembers members, Scope scope, string where, string node, out bool isOfOwnRow)
    {
        var isWhole = true;
        isOfOwnRow = false;
        PlannedStart? start = null;
        var predicates = new List<PlannedPredicate>();
        if (members.Start is { } from)
        {
            // What a row leads to through a field that leads to many entities: those that lead back by the relation
            // field of the field, or of the field its expression starts from, and of them what the expression takes.
            var leading = _model.FindBySingular(_described[from.Node].Description.Entity)!;
            var through = leading.EntityPopulationFields.FirstOrDefault(each => each.Id == from.Through);
            var based = through is null ? null : BaseOf(leading, through, where, node);
            start = through is not null && based is null ? null : BindStart(from, based?.Field, scope, where, node);
            isWhole &= start is not null;

            foreach (var taking in based?.Taken ?? [])
            {
                if (Met(scope, taking, where, node, $"field '{through!.Id}' of entity '{leading.SingularId}'") is { } met)
                {
                    predicates.Add(new(PredicateOrigin.Taken, ExpressionText.Write(taking.Condition), met) { DeclaredBy = taking.By });
                }
                else
                {
                    isWhole = false;
                }
            }
        }

        void Add(PredicateOrigin origin, string reference, Expression condition, string at, string what)
        {
            // What the application requires is about the data as it is: no path filter narrows what it reads, whatever
            // the person asking has chosen. Everything else is asked of what the path filters leave.
            var bound = origin is PredicateOrigin.Restriction
                ? scope.Unnarrowed(() => scope.Bind(condition, at, what))
                : scope.Bind(condition, at, what);
            if (bound is not null)
            {
                predicates.Add(new(origin, reference, bound));
            }
            else
            {
                isWhole = false;
            }
        }

        foreach (var narrowing in members.Context)
        {
            var restriction = context?.Restrictions.Select((each, at) => (each, at)).FirstOrDefault(found => found.each.Id == narrowing);
            var filter = context?.Filters.Select((each, at) => (each, at)).FirstOrDefault(found => found.each.Id == narrowing);
            if (restriction?.each is { } required)
            {
                Add(
                    PredicateOrigin.Restriction, narrowing, required.Condition, $"$context.restrictions[{restriction.Value.at}].condition",
                    $"the condition of restriction '{narrowing}' of the context");
            }
            else if (filter?.each is { } set)
            {
                Add(
                    PredicateOrigin.Filter, narrowing, set.Condition, $"$context.filters[{filter.Value.at}].condition",
                    $"the condition of filter '{narrowing}' of the context");
            }
            else
            {
                Tell(
                    BindingDiagnosticCode.UnboundCondition, where, node, $"'{narrowing}' of the context",
                    $"The members are narrowed by '{narrowing}' of the context, and the context has no restriction or filter of " +
                    "that ID. Nothing is read with a condition left out.");
                isWhole = false;
            }
        }

        // What the path filters of the context ask of the members themselves: the condition of each whose path ends
        // at them, and that a member leads to one of each collection the description says it needs one left of.
        foreach (var met in members.PathFilters)
        {
            var filter = context?.PathFilters.Select((each, at) => (each, at)).FirstOrDefault(found => found.each?.Id == met);
            if (filter?.each is { } chosen)
            {
                Add(
                    PredicateOrigin.PathFilter, met, chosen.Condition, $"$context.pathFilters[{filter.Value.at}].condition",
                    $"the condition of path filter '{met}' of the context");
            }
            else
            {
                Tell(
                    BindingDiagnosticCode.UnboundCondition, where, node, $"path filter '{met}' of the context",
                    $"The members are narrowed by path filter '{met}' of the context, and the context has no path filter of that ID. " +
                    "Nothing is read with a condition left out.");
                isWhole = false;
            }
        }

        foreach (var match in members.Matches)
        {
            if (scope.Root.Entity.EntityPopulationFields.FirstOrDefault(each => each.Id == match.Through) is not { } leads)
            {
                Tell(
                    BindingDiagnosticCode.UnboundCondition, where, node, $"field '{match.Through}' of entity '{scope.Root.Entity.SingularId}'",
                    $"The members are those that lead to an entity through field '{match.Through}', and entity '{scope.Root.Entity.SingularId}' " +
                    "has no such field that leads to many. Nothing is read with a condition left out.");
                isWhole = false;
            }
            else if (scope.Match(leads, scope.Paths.Next().Where(next => next.Field.Id == leads.Id).Select(next => next.First.StepAt).FirstOrDefault() ?? where) is { } left)
            {
                predicates.Add(new(PredicateOrigin.PathMatch, match.Through, left));
            }
            else
            {
                isWhole = false;
            }
        }

        foreach (var filtering in members.Filters)
        {
            if (_nodes.TryGetValue(filtering, out var filtered) && filtered.Filter is { } condition)
            {
                Add(PredicateOrigin.NodeFilter, filtering, condition, $"{_described[filtering].Path}.filter", $"the filter of node '{filtering}'");
            }
            else
            {
                Tell(
                    BindingDiagnosticCode.UnboundCondition, where, node, $"the filter of node '{filtering}'",
                    $"The members are narrowed by the filter of node '{filtering}', and the query has no such filter. Nothing is " +
                    "read with a condition left out.");
                isWhole = false;
            }
        }

        var rows = new List<PlannedRowConstraint>();
        foreach (var row in members.Within)
        {
            if (row.Node == node)
            {
                isOfOwnRow = true;
                continue;
            }

            var (above, abovePath) = _described[row.Node];
            var values = new List<PlannedRowValue>();
            if (row.IsMember)
            {
                foreach (var field in _model.FindBySingular(above.Entity)!.KeyFields)
                {
                    if (scope.Column([field], where) is { } column)
                    {
                        values.Add(new(field, column, $"{row.Node}.{field}"));
                    }
                    else
                    {
                        isWhole = false;
                    }
                }
            }
            else
            {
                var asked = _model.ResolvePopulation(above.Source);

                // A segment of the row above that ranks, ranks among the members of the node above, which
                // are found in this node's source the once they are needed.
                PlannedMembership? ofAbove = null;
                var isSought = false;
                PlannedMembership? MembersAbove()
                {
                    if (!isSought)
                    {
                        isSought = true;
                        ofAbove = BindMembers(above.Members, scope, abovePath, row.Node, out _);
                    }

                    return ofAbove;
                }

                for (var at = 0; at < row.Segments.Count; at++)
                {
                    var segment = row.Segments[at];
                    if (BindSegment(asked, segment, scope, $"{abovePath}.segments[{at}].segment", row.Node, MembersAbove) is { } value)
                    {
                        values.Add(new(segment, value, $"{row.Node}.{segment}"));
                    }
                    else
                    {
                        isWhole = false;
                    }
                }
            }

            rows.Add(new(row.Node, values));
        }

        return isWhole ? new() { Start = start, Predicates = predicates, Rows = rows } : null;
    }

    /// <summary>
    /// How the members of a branch are set against the row they start from. A field that
    /// leads to many gives the members that lead back to the row. One that leads to one
    /// gives the entity the row holds the key of, which is looked up in the row's relation.
    /// </summary>
    /// <param name="many">The field that leads back by a relation field, where the row is left through a field that leads to many: that field, or the one its expression starts from. Null where it is left through a field that leads to one.</param>
    private PlannedStart? BindStart(QueryStart from, EntityPopulationField? many, Scope scope, string where, string node)
    {
        var (above, abovePath) = _described[from.Node];
        var parent = _model.FindBySingular(above.Entity)!;
        if (many is not null)
        {
            // The members name the row above by the relation field that leads back to it.
            return scope.Column([many.Relation!], where) is { } back
                ? new()
                {
                    Node = from.Node,
                    Through = from.Through,
                    IsToMany = true,
                    Column = back,
                    Parameters = [$"{from.Node}.{parent.KeyFields[0]}"],
                }
                : null;
        }

        var relation = parent.EntityRelationFields.First(each => each.Id == from.Through);
        var child = scope.Root.Entity;
        if (KeyKindOf(child, from.Through, $"entity '{parent.SingularId}'", where, node) is not { } kind
            || EntityOf(parent.SingularId, $"{abovePath}.source", from.Node) is not { } boundParent
            || ColumnOf(boundParent, relation.Id, kind, where, node) is not { } holds
            || scope.Column([child.KeyFields[0]], where) is not { } own)
        {
            return null;
        }

        var keys = new List<SqlColumnName>();
        foreach (var field in parent.KeyFields)
        {
            var fieldKind = parent.EntityAttributeFields.FirstOrDefault(each => each.Id == field)?.Kind
                ?? KeyKindOf(_model.FindBySingular(parent.EntityRelationFields.First(each => each.Id == field).Target)!, field, $"entity '{parent.SingularId}'", where, node);
            if (fieldKind is null || ColumnOf(boundParent, field, fieldKind.Value, where, node) is not { } column)
            {
                return null;
            }

            keys.Add(new(column.Name));
        }

        if (ProofOf(boundParent, keys, where, node) is not { } proof)
        {
            return null;
        }

        scope.KeyChecks.Add(new(parent.PluralId, boundParent.Relation.Name, keys, proof));
        return new()
        {
            Node = from.Node,
            Through = from.Through,
            IsToMany = false,
            Column = own,
            Parameters = parent.KeyFields.Select(field => $"{from.Node}.{field}").ToArray(),
            ParentRelation = boundParent.Relation.Name,
            ParentKeyColumns = keys,
            ParentColumn = new(holds.Name),
        };
    }
}
