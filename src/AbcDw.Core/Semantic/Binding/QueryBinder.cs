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

    private void Depend(string kind, string id, string text)
    {
        var signature = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
        _dependencies[$"{kind} {id}"] = new(kind, id, signature);
    }

    private static string Named(SqlObjectName relation) => $"{relation.Schema}.{relation.Name}";

    // An entity as the data has it

    /// <summary>An entity with its mapping and the relation it is mapped to, as the catalog has it.</summary>
    private sealed record BoundEntity(Entity Entity, EntityMapping Mapping, CatalogRelation Relation);

    private BoundEntity? EntityOf(string id, string where, string? node)
    {
        var entity = _model.FindEntity(id)!;
        var reference = $"entity '{id}'";
        if (layer.EntityMappings.FirstOrDefault(each => each.Entity == id) is not { } mapping)
        {
            Tell(
                BindingDiagnosticCode.EntityNotMapped, where, node, reference,
                $"Entity '{id}' has no mapping, so its things cannot be read. Map the entity to a dataset.");
            return null;
        }

        var physical = Named(mapping.Core.Dataset);
        if (catalog.Find(mapping.Core.Dataset) is not { } relation)
        {
            Tell(
                BindingDiagnosticCode.DatasetNotEligible, where, node, reference,
                $"Entity '{id}' is mapped to a dataset that a query does not read. A query reads the tables of " +
                "transformations, the references, and the datasets of data sources, as AbcDw has them registered. Map the " +
                "entity to one of those.",
                physical);
            return null;
        }

        if (!relation.IsReadable)
        {
            Tell(
                BindingDiagnosticCode.DatasetNotReadable, where, node, reference,
                $"Entity '{id}' is mapped to a dataset that the role queries are read as cannot read. Give that role leave " +
                "to read it, or map the entity to a dataset it can read.",
                physical);
            return null;
        }

        Depend("entity", id, SemanticDocument.Write(entity));
        Depend("mapping", id, SemanticDocument.Write(mapping));
        return new(entity, mapping, relation);
    }

    /// <summary>The column a field of an entity is read from, when it is there and holds what the field is.</summary>
    private CatalogColumn? ColumnOf(BoundEntity of, string field, ValueKind kind, string where, string? node)
    {
        var reference = $"field '{field}' of entity '{of.Entity.Id}'";
        if (of.Mapping.Core.Fields.FirstOrDefault(each => each.Field == field) is not { } mapped)
        {
            Tell(
                BindingDiagnosticCode.FieldNotMapped, where, node, reference,
                $"Field '{field}' of entity '{of.Entity.Id}' is not read from the entity's dataset. Add the field to the " +
                "mapping of the entity.");
            return null;
        }

        var physical = $"{Named(of.Relation.Name)}.{mapped.Column.Name}";
        if (of.Relation.Columns.FirstOrDefault(each => each.Name == mapped.Column.Name) is not { } column)
        {
            Tell(
                BindingDiagnosticCode.ColumnMissing, where, node, reference,
                $"The column that field '{field}' of entity '{of.Entity.Id}' is read from is not in the entity's dataset as " +
                "it is now. Map the field to a column the dataset has.",
                physical);
            return null;
        }

        if (!MappingRules.CanHold(column.DataKind, kind))
        {
            Tell(
                BindingDiagnosticCode.IncompatibleColumnType, where, node, reference,
                $"Field '{field}' of entity '{of.Entity.Id}' is {kind}, and the column it is read from holds another kind " +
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

    /// <summary>The kind of the one value that tells the things of an entity apart, when one value does.</summary>
    private ValueKind? KeyKindOf(Entity target, string field, string of, string where, string? node)
    {
        if (MappingRules.KeyKindOf(target) is { } kind)
        {
            return kind;
        }

        Tell(
            BindingDiagnosticCode.CompositeRelationTarget, where, node, $"field '{field}' of {of}",
            $"Field '{field}' of {of} leads to entity '{target.Id}', which more than one field tells apart, or a thing does. " +
            "A query follows a field only to an entity that one value tells apart, for now.");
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
            BindingDiagnosticCode.UnprovenKey, where, node, $"entity '{of.Entity.Id}'",
            $"Nothing holds the dataset of entity '{of.Entity.Id}' to one row for each thing, and it cannot be checked as the " +
            "query is asked, since the dataset cannot be read twice the same, as one that is read from another server " +
            "cannot. So a thing could be counted twice. Load the dataset into a table of the warehouse with a " +
            "transformation whose key is on these columns, none of which may be empty, and map the entity to that table.",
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

    private sealed class Scope(QueryBinder binder, BoundEntity root, string node)
    {
        public const string RootAlias = "t0";

        private readonly SortedSet<string> _columns = new(StringComparer.Ordinal);
        private readonly List<Join> _joins = [];

        public BoundEntity Root => root;

        public List<PlannedKeyCheck> KeyChecks { get; } = [];

        /// <summary>Where the source stands now: what is joined to it, and the keys it makes sure of.</summary>
        public (int Joins, int KeyChecks) Mark() => (_joins.Count, KeyChecks.Count);

        /// <summary>Takes back what was joined and made sure of since a mark, for something that was tried and could not be read.</summary>
        public void Rewind((int Joins, int KeyChecks) mark)
        {
            _joins.RemoveRange(mark.Joins, _joins.Count - mark.Joins);
            KeyChecks.RemoveRange(mark.KeyChecks, KeyChecks.Count - mark.KeyChecks);
        }

        public IReadOnlyList<SqlColumnName> Columns => _columns.Select(name => new SqlColumnName(name)).ToArray();

        public IReadOnlyList<PlannedJoin> Joins => _joins
            .Select(join => new PlannedJoin
            {
                Path = join.Path,
                Alias = join.Alias,
                FromAlias = join.FromAlias,
                FromColumn = join.FromColumn,
                Entity = join.Target.Entity.Id,
                Relation = join.Target.Relation.Name,
                KeyColumn = join.KeyColumn,
                Columns = join.Columns.Select(name => new SqlColumnName(name)).ToArray(),
            })
            .ToArray();

        /// <summary>
        /// Finds the column at the end of a path from the node's entity, joining what the way
        /// goes through. The same way is joined once, however often it is gone.
        /// </summary>
        public PlannedColumn? Path(IReadOnlyList<string> steps, string where)
        {
            var at = root;
            var alias = RootAlias;
            var columns = _columns;
            var joined = false;
            for (var step = 0; step < steps.Count; step++)
            {
                var id = steps[step];
                var of = $"entity '{at.Entity.Id}'";
                if (at.Entity.AttributeFields.FirstOrDefault(each => each.Id == id) is { } attribute)
                {
                    if (!attribute.IsSingle)
                    {
                        binder.Tell(
                            BindingDiagnosticCode.UnsupportedExpression, where, node, $"field '{id}' of {of}",
                            $"Field '{id}' of {of} holds a list or a map, which a query cannot read from the data yet.");
                        return null;
                    }

                    if (attribute.Expression is not null)
                    {
                        binder.Tell(
                            BindingDiagnosticCode.UnsupportedExpression, where, node, $"field '{id}' of {of}",
                            $"Field '{id}' of {of} is worked out by an expression, and has no column to read. A query cannot " +
                            "work the fields of an entity out from the data yet.");
                        return null;
                    }

                    if (binder.ColumnOf(at, id, attribute.Kind, where, node) is not { } column)
                    {
                        return null;
                    }

                    columns.Add(column.Name);
                    return new()
                    {
                        Kind = attribute.Kind,
                        Alias = alias,
                        Column = new(column.Name),
                        DataKind = column.DataKind,
                        Path = string.Join('.', steps),
                        IsNullable = joined || column.IsNullable,
                    };
                }

                if (at.Entity.RelationFields.FirstOrDefault(each => each.Id == id) is { } relation)
                {
                    var target = binder._model.FindEntity(relation.Target)!;
                    if (binder.KeyKindOf(target, id, of, where, node) is not { } kind
                        || binder.ColumnOf(at, id, kind, where, node) is not { } column)
                    {
                        return null;
                    }

                    columns.Add(column.Name);
                    if (step == steps.Count - 1)
                    {
                        // The thing itself is asked for: it is told by its key, which this row holds.
                        return new()
                        {
                            Kind = kind,
                            Entity = target.Id,
                            Alias = alias,
                            Column = new(column.Name),
                            DataKind = column.DataKind,
                            Path = string.Join('.', steps),
                            IsNullable = joined || column.IsNullable,
                        };
                    }

                    if (JoinFor(steps.Take(step + 1).ToArray(), alias, new(column.Name), target, kind, where) is not { } join)
                    {
                        return null;
                    }

                    at = join.Target;
                    alias = join.Alias;
                    columns = join.Columns;
                    joined = true;
                    continue;
                }

                binder.Tell(
                    BindingDiagnosticCode.UnsupportedExpression, where, node, $"field '{id}' of {of}",
                    $"The path '{string.Join('.', steps)}' goes through field '{id}' of {of}, which leads to a population. What " +
                    "a population says of the things one member has is not worked out by a query yet.");
                return null;
            }

            throw new InvalidOperationException("A path that was described ends at a field.");
        }

        private Join? JoinFor(
            IReadOnlyList<string> path, string fromAlias, SqlColumnName fromColumn, Entity target, ValueKind kind, string where)
        {
            if (_joins.FirstOrDefault(each => each.Path.SequenceEqual(path)) is { } known)
            {
                return known;
            }

            if (binder.EntityOf(target.Id, where, node) is not { } bound
                || binder.ColumnOf(bound, target.KeyFields[0], kind, where, node) is not { } key
                || binder.ProofOf(bound, [new(key.Name)], where, node) is not { } proof)
            {
                return null;
            }

            var join = new Join
            {
                Path = path,
                Alias = $"j{_joins.Count + 1}",
                FromAlias = fromAlias,
                FromColumn = fromColumn,
                Target = bound,
                KeyColumn = new(key.Name),
            };
            join.Columns.Add(key.Name);
            _joins.Add(join);
            KeyChecks.Add(new(target.Id, bound.Relation.Name, [new(key.Name)], proof));
            return join;
        }

        /// <summary>Finds every field of an expression about one member, and holds each value it states as a parameter.</summary>
        /// <param name="ranked">
        /// For the expression of a segment: the node that tells its members apart by it, whose
        /// members a rank is among. Null for anything else, where the description lets no rank stand.
        /// </param>
        public PlannedExpression? Bind(Expression expression, string where, string what, Ranked? ranked = null)
        {
            switch (expression)
            {
                case FieldExpression field:
                    return Path(field.Path, where);

                case ValueExpression value:
                    var parameter = $"c{binder._constants.Count}";
                    binder._constants.Add(new(parameter, value.Kind, value.Text));
                    return new PlannedConstant { Kind = value.Kind, Parameter = parameter };

                case FunctionExpression applied:
                    if (ExpressionFunction.Find(applied.Function) is not { IsOfMany: false })
                    {
                        binder.Tell(
                            BindingDiagnosticCode.UnsupportedExpression, where, node, what,
                            $"{char.ToUpperInvariant(what[0])}{what[1..]} applies '{applied.Function}' to what one member has, a " +
                            "list or a map. A query cannot work that out from the data yet.");
                        return null;
                    }

                    if (applied.Function is "add" or "subtract" or "multiply" or "divide")
                    {
                        binder.Tell(
                            BindingDiagnosticCode.UnsupportedExpression, where, node, what,
                            $"{char.ToUpperInvariant(what[0])}{what[1..]} works a number out with '{applied.Function}'. A query " +
                            "cannot work that out from the data yet.");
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
                        var value = Bind(applied.Arguments[0], where, what);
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

                    var arguments = applied.Arguments.Select(argument => Bind(argument, where, what, ranked)).ToArray();
                    return arguments.Any(argument => argument is null)
                        ? null
                        : new PlannedFunction
                        {
                            Kind = applied.Function is "year" or "month" ? ValueKind.Integer : ValueKind.Boolean,
                            Function = applied.Function,
                            Arguments = arguments!,
                        };

                default:
                    throw new InvalidOperationException("An expression is a field, a value, or a function.");
            }
        }
    }

    /// <summary>The node whose members a rank is among, with the way to those members as the node at hand reads them.</summary>
    /// <param name="Node">The ID of the node that tells its members apart by the segment.</param>
    /// <param name="Members">Gives its members, found in the source of the node at hand, or null when they cannot be. Asked for only where a rank is met.</param>
    private sealed record Ranked(string Node, Func<PlannedMembership?> Members);

    // What stands for a thing

    /// <summary>
    /// An output that holds a thing, with what stands for the thing where it is shown: the
    /// field its entity names for that, read from the thing by going one step on from the way
    /// to it. The output stays its key, which is what tells it apart.
    /// </summary>
    /// <remarks>
    /// What stands for a thing is how it is shown, and no part of what the query asks: where
    /// it cannot be read, since the entity is not mapped, the reader may not read it, or
    /// nothing holds it to one row for each thing, the output shows its key and says why, and
    /// nothing else of the node is kept from being read. Nothing is added where the entity
    /// names no such field, or names the one that tells it apart already.
    /// </remarks>
    /// <param name="output">The output, bound to its key.</param>
    /// <param name="way">The fields from the node's entity to the thing, when the output is a way of fields. Null when it is worked out otherwise.</param>
    private PlannedOutput Represented(PlannedOutput output, IReadOnlyList<string>? way, Scope scope, string where)
    {
        if (output.Entity is not { } id
            || way is null
            || _model.FindEntity(id) is not { RepresentationField: { } field } entity
            || entity.KeyFields is [var key] && key == field)
        {
            return output;
        }

        var mark = scope.Mark();
        _tried = [];
        try
        {
            if (scope.Path([.. way, field], where) is { } shown)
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
            planned = BindNode(described, query, path, new Scope(this, bound, id));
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
            if (scope.Path([field], $"{path}.source") is { } column)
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
            scope.KeyChecks.Insert(0, new(entity.Id, scope.Root.Relation.Name, key.Select(each => each.Column).ToArray(), proof));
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
                if (scope.Path([part.Field!], $"{path}.source") is { } column)
                {
                    identity.Add(new(part.Field!, $"{id}.{part.Field}", column, IsNullable: false, part.Output));
                }
            }

            for (var at = 0; at < described.Columns.Count; at++)
            {
                var column = described.Columns[at];
                var way = column.Path!.Split('.');
                if (scope.Path(way, $"{path}.fields[{at}].path") is { } value)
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
                    // A segment that is a thing is one its expression reaches by a way of fields.
                    output = BindSegment(asked, segment.Segment, scope, where, id, () => members) is { } value
                        ? Represented(
                            new() { Id = column.Id, Kind = value.Kind, Entity = value.Entity, IsNullable = column.Nullable, Value = value },
                            (asked.FindSegment(segment.Segment)!.Field.Expression as FieldExpression)?.Path,
                            scope,
                            where)
                        : null;
                    if (output is not null)
                    {
                        identity.Add(new(segment.Segment, $"{id}.{segment.Segment}", output.Value!, IsNullable: true, column.Id));
                    }
                }
                else if (column.Measure is { } measure)
                {
                    var attributeAt = at - aggregate.Segments.Count;
                    var where = attributeAt < aggregate.Attributes.Count
                        ? $"{path}.attributes[{attributeAt}].attribute"
                        : $"{path}.calculations[{attributeAt - aggregate.Attributes.Count}].measure.attribute";
                    output = BindMeasure(measure, scope, where, id) is { } bound
                        ? new() { Id = column.Id, Kind = bound.Kind, IsNullable = column.Nullable, Measure = bound }
                        : null;
                }
                else
                {
                    var calculation = at - aggregate.Segments.Count - aggregate.Attributes.Count;
                    var parts = column.Divide!
                        .Select((part, of) => BindMeasure(part, scope, $"{path}.calculations[{calculation}].divide[{of}].attribute", id))
                        .ToArray();
                    output = parts.Any(part => part is null)
                        ? null
                        : new() { Id = column.Id, Kind = ValueKind.Number, IsNullable = true, Divide = parts! };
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
                    ?? KeyKindOf(_model.FindEntity(part.Entity!)!, component, $"node '{above}'", ancestorPath, above);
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
                    Entity = entity.Id,
                    Relation = scope.Root.Relation.Name,
                    Alias = Scope.RootAlias,
                    Key = key,
                    Columns = scope.Columns,
                    Joins = scope.Joins,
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
        ResolvedPopulation of, string segment, Scope scope, string where, string node, Func<PlannedMembership?> members)
    {
        var found = of.FindSegment(segment)!;
        var reference = $"segment '{segment}' of {found.DeclaredBy.InWords}";
        if (found.Field.Expression is not { } expression)
        {
            Tell(
                BindingDiagnosticCode.SegmentNotWorkedOut, where, node, reference,
                $"Segment '{segment}' of {found.DeclaredBy.InWords} has no expression, so nothing tells which value a member " +
                "has for it. A dataset that is cut by it is asked through its mapping. Give the segment an expression for a " +
                "query to group by it.");
            return null;
        }

        return scope.Bind(expression, where, reference, new Ranked(node, members));
    }

    /// <summary>
    /// A measure as it is worked out: the expression of its attribute, where the attribute
    /// is declared, over the rows the description says it is over.
    /// </summary>
    private PlannedMeasure? BindMeasure(QueryMeasureDescription measure, Scope scope, string where, string node)
    {
        var declared = _model.ResolvePopulation(measure.DeclaredBy).FindAttribute(measure.Attribute)!.Field;
        var reference = $"attribute '{measure.Attribute}' of {measure.DeclaredBy.InWords}";
        if (measure.DeclaredBy.Population is { } declaring)
        {
            Depend("population", declaring, SemanticDocument.Write(_model.FindPopulation(declaring)!));
        }

        var members = BindMembers(measure.Members, scope, where, node, out var isPerRow);
        if (declared.Expression is null)
        {
            Tell(
                BindingDiagnosticCode.AttributeNotWorkedOut, where, node, reference,
                $"Attribute '{measure.Attribute}' of {measure.DeclaredBy.InWords} has no expression: a mapped dataset holds it " +
                "for the combinations of segment values it was worked out for, and a query does not add such rows up. Give " +
                "the attribute an expression for a query to work it out, or ask the dataset through its mapping.");
            return null;
        }

        if (declared.Expression is not FunctionExpression { Function: "count" or "sum" or "average" or "minimum" or "maximum" } applied
            || !declared.IsSingle
            || applied.Arguments.Count != (applied.Function is "count" ? 0 : 1))
        {
            Tell(
                BindingDiagnosticCode.UnsupportedExpression, where, node, reference,
                $"Attribute '{measure.Attribute}' of {measure.DeclaredBy.InWords} is worked out by something other than one " +
                "count, sum, average, minimum, or maximum of one thing each member has. A query works out only those from " +
                "the data yet.");
            return null;
        }

        PlannedExpression? argument = null;
        if (applied.Arguments.Count == 1)
        {
            argument = scope.Bind(applied.Arguments[0], where, reference);
            if (argument is null)
            {
                return null;
            }
        }

        return members is null
            ? null
            : new()
            {
                Attribute = measure.Attribute,
                DeclaredBy = measure.DeclaredBy,
                Scope = measure.Scope,
                Aggregate = applied.Function,
                Argument = argument,
                Kind = declared.Kind,
                Members = members,
                IsPerRow = isPerRow,
            };
    }

    // Which rows count

    /// <summary>
    /// Puts the members of the description back to what they name: each population to its
    /// condition, each ID of the context and of a node to its condition, each row above to
    /// the values that are asked for. Every one is applied: one that cannot be found is in
    /// the way, and is never passed over.
    /// </summary>
    /// <param name="isOfOwnRow">Whether the members are within a row of the node itself: they are then worked out for each of its rows.</param>
    private PlannedMembership? BindMembers(QueryMembers members, Scope scope, string where, string node, out bool isOfOwnRow)
    {
        var isWhole = true;
        isOfOwnRow = false;
        PlannedStart? start = null;
        if (members.Start is { } from)
        {
            start = BindStart(from, scope, where, node);
            isWhole &= start is not null;
        }

        var predicates = new List<PlannedPredicate>();
        void Add(PredicateOrigin origin, string reference, Expression condition, string at, string what)
        {
            if (scope.Bind(condition, at, what) is { } bound)
            {
                predicates.Add(new(origin, reference, bound));
            }
            else
            {
                isWhole = false;
            }
        }

        foreach (var population in members.Populations)
        {
            if (population.Population is not { } named)
            {
                continue;
            }

            var defined = _model.FindPopulation(named)!;
            Depend("population", named, SemanticDocument.Write(defined));
            if (defined.Condition is { } condition)
            {
                Add(PredicateOrigin.Population, named, condition, where, $"the condition of population '{named}'");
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
                foreach (var field in _model.FindEntity(above.Entity)!.KeyFields)
                {
                    if (scope.Path([field], where) is { } column)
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
    /// gives the thing the row holds the key of, which is looked up in the row's relation.
    /// </summary>
    private PlannedStart? BindStart(QueryStart from, Scope scope, string where, string node)
    {
        var (above, abovePath) = _described[from.Node];
        var parent = _model.FindEntity(above.Entity)!;
        if (parent.PopulationFields.FirstOrDefault(each => each.Id == from.Through) is { } many)
        {
            // The members name the row above by the relation field that leads back to it.
            return scope.Path([many.Relation], where) is { } back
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

        var relation = parent.RelationFields.First(each => each.Id == from.Through);
        var child = scope.Root.Entity;
        if (KeyKindOf(child, from.Through, $"entity '{parent.Id}'", where, node) is not { } kind
            || EntityOf(parent.Id, $"{abovePath}.source", from.Node) is not { } boundParent
            || ColumnOf(boundParent, relation.Id, kind, where, node) is not { } holds
            || scope.Path([child.KeyFields[0]], where) is not { } own)
        {
            return null;
        }

        var keys = new List<SqlColumnName>();
        foreach (var field in parent.KeyFields)
        {
            var fieldKind = parent.AttributeFields.FirstOrDefault(each => each.Id == field)?.Kind
                ?? KeyKindOf(_model.FindEntity(parent.RelationFields.First(each => each.Id == field).Target)!, field, $"entity '{parent.Id}'", where, node);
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

        scope.KeyChecks.Add(new(parent.Id, boundParent.Relation.Name, keys, proof));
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
