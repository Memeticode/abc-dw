using AbcDw.Semantic;

namespace AbcDw.Core.Tests.Semantic.Binding;

/// <summary>
/// The calls and the people mapped to relations whose names say nothing of what they hold,
/// and the catalog a query of them is bound against. Nothing here is a database.
/// </summary>
internal static class BindingFixture
{
    public static CatalogRelation Relation(
        string schema, string name, CatalogRelationKind kind, string[]? key, params (string Name, SqlDataKind Kind, bool IsNullable)[] columns) => new()
    {
        Name = new(schema, name),
        Kind = kind,
        Columns = columns.Select(column => new CatalogColumn(column.Name, column.Kind, column.IsNullable)).ToArray(),
        Keys = key is null ? [] : [key],
    };

    public static EntityMapping Mapped(string entity, string schema, string name, params (string Field, string Column)[] fields) => new()
    {
        Entity = entity,
        Core = new() { Dataset = new(schema, name), Fields = fields.Select(field => new FieldColumn(field.Field, new(field.Column))).ToArray() },
    };

    /// <summary>The calls in a table a transformation publishes, which the database holds to its key.</summary>
    public static readonly EntityMapping CallMapping = Mapped(
        "call", "warehouse", "fact_contact",
        ("id", "contact_key"), ("status", "outcome"), ("duration", "seconds"), ("placed-on", "made_on"), ("person", "callee_ref"));

    /// <summary>The people in the view of a dataset of a source, which the database holds to nothing.</summary>
    public static readonly EntityMapping PersonMapping = Mapped(
        "person", "crm", "party",
        ("id", "party_key"), ("name", "full_name"), ("country", "nation"), ("state", "region"));

    public static readonly CatalogRelation Calls = Relation(
        "warehouse", "fact_contact", CatalogRelationKind.Transformation, ["contact_key"],
        ("contact_key", SqlDataKind.Int64, false), ("outcome", SqlDataKind.String, true), ("seconds", SqlDataKind.Decimal, true),
        ("made_on", SqlDataKind.Date, true), ("callee_ref", SqlDataKind.Int32, true), ("loaded_at", SqlDataKind.DateTime, false));

    public static readonly CatalogRelation People = Relation(
        "crm", "party", CatalogRelationKind.SourceDataset, key: null,
        ("party_key", SqlDataKind.Int32, false), ("full_name", SqlDataKind.String, true), ("nation", SqlDataKind.String, true),
        ("region", SqlDataKind.String, true));

    /// <summary>The model of calls with both entities mapped.</summary>
    public static SemanticLayer Layer(SemanticModel? model = null, params EntityMapping[] mappings) => new()
    {
        Model = model ?? Query.QueryFixtures.Calls,
        EntityMappings = mappings.Length > 0 ? mappings : [CallMapping, PersonMapping],
    };

    public static BindingCatalog Catalog(params CatalogRelation[] relations) => new() { Relations = relations.Length > 0 ? relations : [Calls, People] };
}
