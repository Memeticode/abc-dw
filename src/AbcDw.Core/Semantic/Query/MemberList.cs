using System.Globalization;

namespace AbcDw.Semantic;

/// <summary>
/// The members of a population as a list that nobody wrote a query for: a row for each
/// member, with every field of their entity that has something to be read from, a column of
/// the entity's dataset or an expression, in the order the entity shows its fields in. It
/// is the report AbcDw makes of a population by itself, from its definition and its mapping.
/// </summary>
/// <remarks>
/// <para>
/// The list is asked as a query like any other, which this writes. So it reads what a query
/// of the same fields reads, by the same rules and with the same rights, and nothing else:
/// there is no second way to the data. The query is written again each time the list is
/// asked, from the definitions as they are then, and is kept nowhere.
/// </para>
/// <para>
/// A field of the list that cannot be read is left out, and the list says which and why: one
/// that an expression works out in a way a query does not work out yet, or by way of data
/// that is not mapped or may not be read. Nobody asked for such a field by name, so it does
/// not hold the rest of the list up. What was asked for by name is never left out: the
/// filter, a field the rows are ordered by, and a segment a value was chosen of are in the
/// way when they cannot be read, as they are in any query.
/// </para>
/// <para>
/// With segments named, the list is of the members that have a chosen value of each. It is
/// then a node under one that tells the members of the population apart by those segments,
/// and is read under the row of the values chosen, as a report reads the rows a row opens
/// into. So a segment that ranks, ranks among all the members of the population: the filter
/// of the list narrows the members of that row, and moves no rank.
/// </para>
/// </remarks>
public sealed class MemberList
{
    /// <summary>The ID of the node that lists the members: the one a page of the list is asked of.</summary>
    public const string Node = "members";

    /// <summary>The ID of the node above it when segments are named, which tells the members apart by them. The values chosen are a row of it.</summary>
    public const string SegmentsNode = "chosen";

    private readonly PopulationRef _source;
    private readonly Expression? _filter;
    private readonly IReadOnlyList<QuerySort> _sorts;
    private readonly IReadOnlyList<string> _segments;
    private readonly IReadOnlySet<string> _keys;

    private MemberList(
        SemanticLayer layer,
        PopulationRef source,
        Expression? filter,
        IReadOnlyList<QuerySort> sorts,
        IReadOnlyList<string> segments,
        IReadOnlySet<string> keys,
        IReadOnlyList<MemberListField> fields,
        IReadOnlyList<MemberListLeftOut> leftOut)
    {
        Layer = layer;
        _source = source;
        _filter = filter;
        _sorts = sorts;
        _segments = segments;
        _keys = keys;
        Fields = fields;
        LeftOut = leftOut;
    }

    /// <summary>Writes the list of the members of a population.</summary>
    /// <param name="layer">The definitions and the mappings as they stood at one moment. The list is read from these.</param>
    /// <param name="source">The population whose members are listed.</param>
    /// <param name="filter">Which members are listed, beyond what the population says: an expression about one member that is true or false. Null for all of them.</param>
    /// <param name="sorts">How the rows are ordered, each by a field the list shows, named by its ID.</param>
    /// <param name="segments">The IDs of the segments of the population that the members listed have a chosen value of. None for all members.</param>
    /// <returns>The list, or null when the model has no such population.</returns>
    public static MemberList? Of(
        SemanticLayer layer,
        PopulationRef source,
        Expression? filter = null,
        IReadOnlyList<QuerySort>? sorts = null,
        IReadOnlyList<string>? segments = null)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(source);
        var model = layer.Model;
        var entity = source.UniversalOf is { } all
            ? model.FindEntity(all)
            : source.Population is { } named && model.FindPopulation(named) is { } population ? model.FindEntity(population.ComprisedOf) : null;
        if (entity is null)
        {
            return null;
        }

        var keys = entity.KeyFields.ToHashSet(StringComparer.Ordinal);
        var read = MappedOf(layer, entity.Id);

        // A field that stands for a thing or tells it apart is compared where it is one value that is read from a column there.
        EntityAttributeField? Plain(Entity of, string? id)
        {
            var there = MappedOf(layer, of.Id);
            return of.AttributeFields.FirstOrDefault(field =>
                field.Id == id && field.IsSingle && field.Kind is not ValueKind.JSON && field.Expression is null && there.Contains(field.Id));
        }

        var fields = new List<MemberListField>();
        foreach (var id in InOrder(entity))
        {
            var isKey = keys.Contains(id);
            if (entity.AttributeFields.FirstOrDefault(field => field.Id == id) is { } attribute)
            {
                // One value that a query reads, with something to read it from. What tells a member apart is always asked for.
                if (attribute.IsSingle && attribute.Kind is not ValueKind.JSON && (isKey || read.Contains(id) || attribute.Expression is not null))
                {
                    fields.Add(new(id, isKey, attribute.Expression, new(id, attribute.Kind)));
                }
            }
            else if (entity.RelationFields.FirstOrDefault(field => field.Id == id) is { } relation
                     && (isKey || read.Contains(id))
                     && model.FindEntity(relation.Target) is { } target)
            {
                var by = Plain(target, target.RepresentationField) ?? (target.KeyFields is [var only] ? Plain(target, only) : null);
                fields.Add(new(id, isKey, null, by is null ? null : new($"{id}.{by.Id}", by.Kind)));
            }
        }

        return new(layer, source, filter, sorts ?? [], segments ?? [], keys, fields, []);
    }

    /// <summary>The IDs of the fields of an entity's dataset that a column is named for.</summary>
    private static HashSet<string> MappedOf(SemanticLayer layer, string entity) =>
        (layer.EntityMappings.FirstOrDefault(each => each.Entity == entity)?.Core.Fields ?? [])
        .Select(each => each.Field)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The IDs of the fields of an entity that hold a value or lead to one thing, in the
    /// order the entity shows its fields in: as it names them, and one it leaves out after
    /// those it names, where it stood.
    /// </summary>
    private static IEnumerable<string> InOrder(Entity entity)
    {
        var fields = entity.AttributeFields.Select(field => field.Id).Concat(entity.RelationFields.Select(field => field.Id));
        if (entity.FieldOrder is not { } order)
        {
            return fields;
        }

        var places = order.Select((id, place) => (id, place)).ToDictionary(named => named.id, named => named.place, StringComparer.Ordinal);
        return fields.OrderBy(id => places.GetValueOrDefault(id, order.Count));
    }

    /// <summary>The definitions and the mappings the list was written from, which it is read from too.</summary>
    public SemanticLayer Layer { get; }

    /// <summary>The fields the list shows, in their order. Each is a column of a page, by the same ID.</summary>
    public IReadOnlyList<MemberListField> Fields { get; }

    /// <summary>The fields that had something to be read from and are left out, each with why.</summary>
    public IReadOnlyList<MemberListLeftOut> LeftOut { get; }

    /// <summary>The path of the node that lists the members in the query.</summary>
    private string Path => _segments.Count == 0 ? "$.root" : "$.root.children[0].node";

    /// <summary>The list as a query: the node of the members, by itself or under the one that tells them apart by the segments named.</summary>
    public SemanticQuery Query
    {
        get
        {
            var members = new MemberQueryNode
            {
                Id = Node,
                Source = _source,
                Filter = _filter,
                Sorts = _sorts,
                Fields = Fields.Select(each => new QueryField(each.Id, each.Id)).ToArray(),
            };
            return _segments.Count == 0
                ? new() { Root = members }
                : new()
                {
                    Root = new AggregateQueryNode
                    {
                        Id = SegmentsNode,
                        Source = _source,
                        Segments = _segments.Select(segment => new QuerySegment(segment, segment)).ToArray(),
                        Children = [new() { Scope = QueryChildScope.ParentMembers, Node = members }],
                    },
                };
        }
    }

    /// <summary>
    /// The list without the fields that are in the way of reading it, when fields nobody
    /// asked for by name are all that is in the way. Null when something else is: the list
    /// is then not read, and what is in the way is told as it is.
    /// </summary>
    /// <param name="inTheWay">What keeps the query of the list from being read, as binding it told.</param>
    public MemberList? Without(IReadOnlyList<BindingDiagnostic> inTheWay)
    {
        ArgumentNullException.ThrowIfNull(inTheWay);
        var start = $"{Path}.fields[";
        const string end = "].path";
        var why = new Dictionary<string, BindingDiagnostic>(StringComparer.Ordinal);
        foreach (var told in inTheWay)
        {
            if (told.Node != Node
                || !told.Path.StartsWith(start, StringComparison.Ordinal)
                || !told.Path.EndsWith(end, StringComparison.Ordinal)
                || !int.TryParse(told.Path.AsSpan(start.Length..^end.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var at)
                || at >= Fields.Count)
            {
                return null;
            }

            // What tells a member apart is no field to do without, and neither is one the rows are to be ordered by.
            var field = Fields[at];
            if (_keys.Contains(field.Id) || _sorts.Any(sort => sort.Output == field.Id))
            {
                return null;
            }

            why.TryAdd(field.Id, told);
        }

        return why.Count == 0
            ? null
            : new(
                Layer, _source, _filter, _sorts, _segments, _keys,
                Fields.Where(field => !why.ContainsKey(field.Id)).ToArray(),
                [
                    .. LeftOut,
                    .. Fields.Where(field => why.ContainsKey(field.Id))
                        .Select(field => new MemberListLeftOut(field.Id, why[field.Id].Code, why[field.Id].Message, why[field.Id].Physical)),
                ]);
    }
}

/// <summary>A field a <see cref="MemberList"/> shows.</summary>
/// <param name="Id">The ID of the field, which is also the ID of its column.</param>
/// <param name="IsKey">Whether it is one of the fields that tell one member from another.</param>
/// <param name="Expression">The expression that works it out, for a field that has one in place of a column.</param>
/// <param name="Compared">
/// What a condition on the column compares: the field itself, and for a field that leads to
/// a thing the field that stands for the thing, or the one that tells it apart. Null when
/// there is neither to compare, and the column is then not narrowed by a value.
/// </param>
public sealed record MemberListField(string Id, bool IsKey, Expression? Expression, MemberListCompared? Compared);

/// <summary>What a condition on a column of a <see cref="MemberList"/> compares.</summary>
/// <param name="Path">The way to it from a member, as an expression writes it, such as <c>customer.name</c>.</param>
/// <param name="Kind">The kind of value it is.</param>
public sealed record MemberListCompared(string Path, ValueKind Kind);

/// <summary>A field a <see cref="MemberList"/> leaves out because it cannot be read.</summary>
/// <param name="Field">The ID of the field.</param>
/// <param name="Code">What kind of thing is in the way: one of <see cref="BindingDiagnosticCode"/>.</param>
/// <param name="Message">Why it is not read, and what to do about it, with no name of a table or a column in it.</param>
/// <param name="Physical">The table and the column it is about, for someone who may know where data is kept. Null when it is about nothing physical.</param>
public sealed record MemberListLeftOut(string Field, string Code, string Message, string? Physical);

/// <summary>One page of a <see cref="MemberList"/>, with what the list came to show.</summary>
public sealed class MemberListPage
{
    /// <summary>The page of the node that lists the members, or why it was not read.</summary>
    public required QueryPage Page { get; init; }

    /// <summary>The fields the list shows, in the order of the columns of the page.</summary>
    public required IReadOnlyList<MemberListField> Fields { get; init; }

    /// <summary>The fields that are left out because they cannot be read, each with why.</summary>
    public required IReadOnlyList<MemberListLeftOut> LeftOut { get; init; }
}
