using System.Text.RegularExpressions;
using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Database;

/// <summary>The schemas AbcDw keeps in its one database.</summary>
public sealed class AbcDwDatabaseTests
{
    private static string[] Names(AbcDwSchemaGroup group) =>
        AbcDwDatabase.OwnSchemas.Where(schema => schema.Group == group).Select(schema => schema.Name).ToArray();

    [Fact]
    public void TheSchemasAreTheOnesTheReadmeGivesEachGroup()
    {
        Assert.Equal(["transform", "warehouse", "reference", "validation"], Names(AbcDwSchemaGroup.Warehouse));
        Assert.Equal(
            ["ontology", "mapping", "data_source_registry", "transformation_registry", "validation_registry", "reference_registry"],
            Names(AbcDwSchemaGroup.Catalog));
        Assert.Contains(ReferenceData.Schema, Names(AbcDwSchemaGroup.Warehouse));
        Assert.Contains(DataValidationView.Schema, Names(AbcDwSchemaGroup.Warehouse));
    }

    [Fact]
    public void TheWarehouseSchemasAreListedBeforeTheCatalogSchemas()
    {
        var groups = AbcDwDatabase.OwnSchemas.Select(schema => schema.Group).ToArray();

        Assert.Equal(groups.Order(), groups);
    }

    [Fact]
    public void EverySchemaHasANameTheModelAcceptsAndSaysWhatItHolds()
    {
        foreach (var schema in AbcDwDatabase.OwnSchemas)
        {
            Assert.Matches(new Regex(SqlIdentifier.Pattern), schema.Name);
            Assert.False(string.IsNullOrWhiteSpace(schema.Holds), $"Schema '{schema.Name}' does not say what it holds.");
        }
    }

    [Fact]
    public void NoTwoSchemasShareAName()
    {
        var names = AbcDwDatabase.OwnSchemas.Select(schema => schema.Name).ToArray();

        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    // Each data source gets a schema named source_<id>, and a linked one a second schema named
    // remote_<id>, so none of AbcDw's own may look like either.
    [Fact]
    public void NoSchemaCouldBeTakenForTheSchemaOfADataSource()
    {
        Assert.DoesNotContain(AbcDwDatabase.OwnSchemas, schema => DataSource.IsSourceSchema(schema.Name));
    }

    [Fact]
    public void TheConnectionStringIsNamedAfterTheProduct()
    {
        Assert.Equal("AbcDw", AbcDwDatabase.ConnectionStringName);
    }

    // The tables of its own

    private static int MaxLength(string table, string column) => AbcDwDatabase.OwnTables
        .Single(each => each.Name.Name == table)
        .Columns.Single(each => each.Name.Name == column)
        .MaxLength ?? throw new InvalidOperationException($"Column {table}.{column} has no length.");

    [Fact]
    public void TheTablesOfItsOwnAreThoseOfTheRegistriesAndOfTheOntology()
    {
        Assert.Equal(
            [
                "data_source_registry.connection",
                "data_source_registry.data_source",
                "data_source_registry.data_source_database",
                "data_source_registry.dataset",
                "data_source_registry.dataset_column",
                "data_source_registry.dataset_column_comment",
                "data_source_registry.data_source_description",
                "data_source_registry.dataset_description",
                "transformation_registry.transformation",
                "transformation_registry.transformation_change",
                "transformation_registry.transformation_revision",
                "transformation_registry.transformation_revision_column",
                "transformation_registry.transformation_column",
                "transformation_registry.transformation_dependency",
                "transformation_registry.refresh_run",
                "transformation_registry.refresh_execution",
                "transformation_registry.transformation_publication",
                "transformation_registry.refresh_cancel_request",
                "validation_registry.validation",
                "validation_registry.validation_change",
                "validation_registry.validation_result",
                "validation_registry.validation_check",
                "ontology.object",
                "ontology.population",
                "ontology.population_parent",
                "ontology.relation",
                "ontology.rule",
                "ontology.rule_reference",
                "ontology.domain",
                "ontology.object_domain",
                "ontology.object_tag",
                "ontology.object_revision",
                "ontology.state",
                "reference_registry.reference_change",
                "reference_registry.reference_change_column",
                "reference_registry.reference_change_description",
                "reference_registry.reference_check",
            ],
            AbcDwDatabase.OwnTables.Select(table => $"{table.Name.Schema}.{table.Name.Name}"));
    }

    [Fact]
    public void EveryTableIsInASchemaOfItsOwnAndPassesTheRulesOfTheModel()
    {
        foreach (var table in AbcDwDatabase.OwnTables)
        {
            Assert.Contains(AbcDwDatabase.OwnSchemas, schema => schema.Name == table.Name.Schema);
            Assert.NotEmpty(table.KeyColumns);
            SqlColumnRules.Check(table);
            SqlIndexRules.Check(table);
            SqlForeignKeyRules.Check(table);
        }
    }

    // Setting up creates the tables in the order they are listed.
    [Fact]
    public void EveryTableComesAfterTheOnesItsForeignKeysReferTo()
    {
        var created = new HashSet<SqlObjectName>();
        foreach (var table in AbcDwDatabase.OwnTables)
        {
            Assert.All(table.ForeignKeys, foreignKey => Assert.Contains(foreignKey.ReferencedTable, created));
            created.Add(table.Name);
        }
    }

    [Fact]
    public void TheRegistryHasRoomForTheLongestIdsAndNames()
    {
        Assert.Equal(DataSource.MaxIdLength, MaxLength("data_source", "id"));
        Assert.Equal(DataSource.MaxIdLength, MaxLength("dataset", "source_id"));
        Assert.Equal(DataSource.MaxIdLength, MaxLength("dataset_column", "source_id"));
        Assert.Equal(SourceDataset.MaxIdLength, MaxLength("dataset", "id"));
        Assert.Equal(SourceDataset.MaxIdLength, MaxLength("dataset_column", "dataset_id"));
        Assert.Equal(SqlIdentifier.MaxLength, MaxLength("dataset", "backing_schema"));
        Assert.Equal(SqlIdentifier.MaxLength, MaxLength("dataset", "backing_name"));
        Assert.Equal(SqlIdentifier.MaxLength, MaxLength("dataset_column", "name"));
        Assert.Equal(DataSource.MaxIdLength, MaxLength("dataset_column_comment", "source_id"));
        Assert.Equal(SourceDataset.MaxIdLength, MaxLength("dataset_column_comment", "dataset_id"));
        Assert.Equal(SqlIdentifier.MaxLength, MaxLength("dataset_column_comment", "column_name"));
        Assert.Equal(SqlColumnRules.MaxCommentLength, MaxLength("dataset_column_comment", "column_comment"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("dataset_column_comment", "changed_by"));
        Assert.Equal(SqlContext.MaxCommentLength, MaxLength("dataset_column_comment", "comment"));
        Assert.Equal(DataSource.MaxIdLength, MaxLength("data_source_description", "source_id"));
        Assert.Equal(DescriptionRules.MaxLength, MaxLength("data_source_description", "description"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("data_source_description", "changed_by"));
        Assert.Equal(SqlContext.MaxCommentLength, MaxLength("data_source_description", "comment"));
        Assert.Equal(DataSource.MaxIdLength, MaxLength("dataset_description", "source_id"));
        Assert.Equal(SourceDataset.MaxIdLength, MaxLength("dataset_description", "dataset_id"));
        Assert.Equal(DescriptionRules.MaxLength, MaxLength("dataset_description", "description"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("dataset_description", "changed_by"));
        Assert.Equal(SqlContext.MaxCommentLength, MaxLength("dataset_description", "comment"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("data_source", "created_by"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("dataset", "created_by"));
        Assert.Equal(DataConnection.MaxIdLength, MaxLength("connection", "id"));
        Assert.Equal(SqlLinkRules.MaxServerLength, MaxLength("connection", "server"));
        Assert.Equal(SqlLinkRules.MaxNameOnServerLength, MaxLength("connection", "database_name"));
        Assert.Equal(SqlLinkRules.MaxNameOnServerLength, MaxLength("connection", "login"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("connection", "created_by"));
        Assert.Equal(DataTransformation.MaxIdLength, MaxLength("transformation", "id"));
        Assert.Equal(DataTransformation.MaxNameLength, MaxLength("transformation", "name"));
        Assert.Equal(DataTransformation.MaxDescriptionLength, MaxLength("transformation", "description"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("transformation", "created_by"));
        Assert.Equal(DataTransformation.MaxIdLength, MaxLength("transformation_change", "transformation_id"));
        Assert.Equal(DataTransformation.MaxNameLength, MaxLength("transformation_change", "name"));
        Assert.Equal(DataTransformation.MaxDescriptionLength, MaxLength("transformation_change", "description"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("transformation_change", "changed_by"));
        Assert.Equal(SqlContext.MaxCommentLength, MaxLength("transformation_change", "comment"));
        Assert.Equal(DataTransformation.MaxIdLength, MaxLength("transformation_revision", "transformation_id"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("transformation_revision", "created_by"));
        Assert.Equal(SqlContext.MaxCommentLength, MaxLength("transformation_revision", "comment"));
        Assert.Equal(DataTransformation.MaxIdLength, MaxLength("transformation_column", "transformation_id"));
        Assert.Equal(SqlIdentifier.MaxLength, MaxLength("transformation_column", "name"));
        Assert.Equal(DataTransformation.MaxIdLength, MaxLength("transformation_dependency", "transformation_id"));
        Assert.Equal(SqlIdentifier.MaxLength, MaxLength("transformation_dependency", "relation_schema"));
        Assert.Equal(SqlIdentifier.MaxLength, MaxLength("transformation_dependency", "relation_name"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("refresh_run", "requested_by"));
        Assert.Equal(SqlContext.MaxCommentLength, MaxLength("refresh_run", "comment"));
        Assert.Equal(DataTransformation.MaxIdLength, MaxLength("refresh_execution", "transformation_id"));
        Assert.Equal(DataTransformation.MaxIdLength, MaxLength("transformation_publication", "transformation_id"));
        foreach (var table in new[] { "validation", "validation_change", "validation_result", "validation_check" })
        {
            Assert.Equal(DataValidationSubject.MaxIdLength, MaxLength(table, "subject_id"));
        }

        // An entry of a validation's changes holds the validation whole, so its columns are as long.
        foreach (var table in new[] { "validation", "validation_change" })
        {
            Assert.Equal(DataValidation.MaxNameLength, MaxLength(table, "name"));
            Assert.Equal(DataValidation.MaxDescriptionLength, MaxLength(table, "description"));
            Assert.Equal(SqlContext.MaxUserLength, MaxLength(table, "changed_by"));
        }

        Assert.Equal(SqlContext.MaxCommentLength, MaxLength("validation_change", "comment"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("validation", "created_by"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("validation", "removed_by"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("validation_check", "checked_by"));

        // An entry of a reference's definition keeps its description whole.
        Assert.Equal(ReferenceData.MaxIdLength, MaxLength("reference_change_description", "reference_id"));
        Assert.Equal(DescriptionRules.MaxLength, MaxLength("reference_change_description", "description"));
    }

    // A validation is as long as its author makes it, and so is what the database says of one that could not be checked.
    [Fact]
    public void TheSqlOfAValidationAndTheReasonOfACheckHaveNoMaxLength()
    {
        SqlColumn Column(string table, string column) => AbcDwDatabase.OwnTables
            .Single(each => each.Name.Name == table)
            .Columns.Single(each => each.Name.Name == column);

        Assert.Null(Column("validation", "sql").MaxLength);
        Assert.False(Column("validation", "sql").IsNullable);
        Assert.Null(Column("validation_change", "sql").MaxLength);
        Assert.False(Column("validation_change", "sql").IsNullable);
        Assert.Null(Column("validation_check", "reason").MaxLength);
        Assert.Null(Column("validation_result", "reason").MaxLength);
    }

    // The same check is recorded twice: among all of them, and as the one that holds now.
    [Fact]
    public void TheTwoTablesOfChecksHaveTheSameColumns()
    {
        string[] Columns(string table) => AbcDwDatabase.OwnTables
            .Single(each => each.Name.Name == table)
            .Columns.Select(column => $"{column.Name.Name} {column.DataKind} {column.MaxLength} {column.IsNullable}")
            .ToArray();

        Assert.Equal(Columns("validation_check"), Columns("validation_result"));
        Assert.Equal(
            ["subject_kind", "subject_id", "number"],
            AbcDwDatabase.OwnTables.Single(table => table.Name.Name == "validation_result").KeyColumns.Select(key => key.Name));
        Assert.Equal(
            ["check_id"],
            AbcDwDatabase.OwnTables.Single(table => table.Name.Name == "validation_check").KeyColumns.Select(key => key.Name));
    }

    // Why a refresh failed is told in the words of whatever failed, however many they are.
    [Fact]
    public void TheReasonOfAnExecutionHasNoMaxLength()
    {
        var reason = AbcDwDatabase.OwnTables
            .Single(table => table.Name.Name == "refresh_execution")
            .Columns.Single(column => column.Name.Name == "reason");

        Assert.Equal(SqlDataKind.String, reason.DataKind);
        Assert.Null(reason.MaxLength);
        Assert.True(reason.IsNullable);
    }

    // What a transformation did stays when the transformation is removed, so no foreign key
    // ties an execution to a transformation. What its table holds goes with it.
    [Fact]
    public void AnExecutionIsNotTiedToItsTransformationAndAPublicationIs()
    {
        SqlTable Table(string name) => AbcDwDatabase.OwnTables.Single(table => table.Name.Name == name);

        Assert.Equal(
            ["refresh_run"], Table("refresh_execution").ForeignKeys.Select(key => key.ReferencedTable.Name));
        Assert.Equal(
            ["transformation", "refresh_execution"],
            Table("transformation_publication").ForeignKeys.Select(key => key.ReferencedTable.Name));
    }

    // The SQL of a transformation can be as long as it needs to be.
    [Fact]
    public void TheSqlOfARevisionHasNoMaxLength()
    {
        var sql = AbcDwDatabase.OwnTables
            .Single(table => table.Name.Name == "transformation_revision")
            .Columns.Single(column => column.Name.Name == "input_sql");

        Assert.Equal(SqlDataKind.String, sql.DataKind);
        Assert.Null(sql.MaxLength);
        Assert.False(sql.IsNullable);
    }

    // A kind or a type is recorded by its name, which must fit its column.
    [Fact]
    public void TheRegistryHasRoomForTheNameOfEveryDataKindAndSourceType()
    {
        Assert.All(
            Enum.GetNames<SqlDataKind>(), name => Assert.InRange(name.Length, 1, MaxLength("dataset_column", "data_kind")));
        Assert.All(
            Enum.GetNames<DataSourceType>(), name => Assert.InRange(name.Length, 1, MaxLength("data_source", "type")));
        Assert.All(Enum.GetNames<SqlLinkKind>(), name => Assert.InRange(name.Length, 1, MaxLength("connection", "kind")));
        Assert.All(
            Enum.GetNames<SqlDataKind>(),
            name => Assert.InRange(name.Length, 1, MaxLength("transformation_column", "data_kind")));
        Assert.All(
            Enum.GetNames<DataTransformationLoadStrategy>(),
            name => Assert.InRange(name.Length, 1, MaxLength("transformation", "load_strategy")));
        Assert.All(
            Enum.GetNames<DataTransformationDependencyKind>(),
            name => Assert.InRange(name.Length, 1, MaxLength("transformation_dependency", "kind")));
        Assert.All(
            Enum.GetNames<DataRefreshStatus>(),
            name =>
            {
                Assert.InRange(name.Length, 1, MaxLength("refresh_run", "status"));
                Assert.InRange(name.Length, 1, MaxLength("refresh_execution", "status"));
            });
        Assert.All(
            Enum.GetNames<DataRefreshScope>(), name => Assert.InRange(name.Length, 1, MaxLength("refresh_run", "scope")));
    }

    // The ontology

    private static SqlTable OntologyTable(string name) =>
        AbcDwDatabase.OwnTables.Single(table => table.Name.Schema == "ontology" && table.Name.Name == name);

    // A column and the column it refers to have one size on every engine, so every column that
    // holds the ID of an object has room for the longest, which is one of a relation.
    [Fact]
    public void EveryColumnThatHoldsAnIdOfTheOntologyHasRoomForTheLongest()
    {
        (string Table, string Column)[] ids =
        [
            ("object", "id"), ("population", "id"), ("population_parent", "population_id"), ("population_parent", "parent_id"),
            ("relation", "id"), ("relation", "source_id"), ("relation", "target_id"), ("rule", "id"), ("rule", "subject_id"),
            ("rule_reference", "rule_id"), ("rule_reference", "referenced_id"), ("object_domain", "object_id"),
            ("object_tag", "object_id"), ("object_revision", "object_id"),
        ];

        Assert.All(ids, id => Assert.Equal(OntologyId.MaxLength, MaxLength(id.Table, id.Column)));
        Assert.Equal(OntologyId.MaxPlainLength, MaxLength("domain", "id"));
        Assert.Equal(OntologyId.MaxPlainLength, MaxLength("object_domain", "domain_id"));
        Assert.Equal(OntologyObjectDefinition.MaxTagLength, MaxLength("object_tag", "tag"));
    }

    [Fact]
    public void TheOntologyHasRoomForTheLongestNamesAndStatements()
    {
        Assert.Equal(OntologyObjectDefinition.MaxNameLength, MaxLength("object", "name"));
        Assert.Equal(OntologyObjectDefinition.MaxNameLength, MaxLength("population", "singular_name"));
        Assert.Equal(OntologyRuleDefinition.MaxStatementLength, MaxLength("rule", "statement"));
        Assert.Equal(OntologyDomain.MaxNameLength, MaxLength("domain", "name"));
        Assert.Equal(OntologyDomain.MaxDescriptionLength, MaxLength("domain", "description"));
        Assert.Equal(SqlContext.MaxCommentLength, MaxLength("object_revision", "comment"));
        foreach (var (table, column) in new[]
                 {
                     ("object", "created_by"), ("object", "changed_by"), ("object", "removed_by"), ("domain", "created_by"),
                     ("domain", "changed_by"), ("object_revision", "changed_by"), ("state", "changed_by"),
                 })
        {
            Assert.Equal(SqlContext.MaxUserLength, MaxLength(table, column));
        }

        Assert.All(Enum.GetNames<OntologyObjectKind>(), name => Assert.InRange(name.Length, 1, MaxLength("object", "kind")));
        Assert.All(
            Enum.GetNames<OntologyMembershipKind>(), name => Assert.InRange(name.Length, 1, MaxLength("population", "membership")));
        Assert.All(
            Enum.GetNames<OntologyRevisionKind>(), name => Assert.InRange(name.Length, 1, MaxLength("object_revision", "kind")));
    }

    // SQL Server keeps a key in at most 900 bytes, which is 450 characters of text.
    [Fact]
    public void TheKeyOfEveryTableOfTheOntologyIsOneEveryEngineCanKeep()
    {
        foreach (var table in AbcDwDatabase.OwnTables.Where(table => table.Name.Schema == "ontology"))
        {
            var characters = table.KeyColumns.Sum(key => table.Columns.Single(column => column.Name == key).MaxLength ?? 0);

            Assert.InRange(characters, 0, SqlColumnRules.MaxIndexedLength);
        }

        Assert.Equal(["rule_id", "referenced_id"], OntologyTable("rule_reference").KeyColumns.Select(key => key.Name));
        Assert.Equal(2 * OntologyId.MaxLength, 440);
    }

    // Documentation is as long as it takes, and a revision holds a whole definition with it.
    [Fact]
    public void TheDocumentationOfAnObjectAndTheDefinitionOfARevisionHaveNoMaxLength()
    {
        var documentation = OntologyTable("object").Columns.Single(column => column.Name.Name == "documentation");
        var definition = OntologyTable("object_revision").Columns.Single(column => column.Name.Name == "definition");

        Assert.Equal(SqlDataKind.String, documentation.DataKind);
        Assert.Null(documentation.MaxLength);
        Assert.True(documentation.IsNullable);

        // Text the core writes itself, and not the engine's JSON, which PostgreSQL would put in an order of its own.
        Assert.Equal(SqlDataKind.String, definition.DataKind);
        Assert.Null(definition.MaxLength);
        Assert.False(definition.IsNullable);
    }

    // The database itself holds that a parent and the two ends of a relation are populations. What a
    // rule is about and refers to can be of more than one kind, so those refer to the objects.
    [Fact]
    public void WhatADefinitionNamesRefersToTheTableOfTheKindItHasToBe()
    {
        string[] Referenced(string table) => OntologyTable(table).ForeignKeys.Select(key => key.ReferencedTable.Name).ToArray();

        Assert.Equal(["object"], Referenced("population"));
        Assert.Equal(["population", "population"], Referenced("population_parent"));
        Assert.Equal(["object", "population", "population"], Referenced("relation"));
        Assert.Equal(["object", "object"], Referenced("rule"));
        Assert.Equal(["rule", "object"], Referenced("rule_reference"));
        Assert.Equal(["object", "domain"], Referenced("object_domain"));
        Assert.Equal(["object"], Referenced("object_tag"));
        Assert.Equal(["object"], Referenced("object_revision"));
        Assert.Empty(Referenced("object"));
        Assert.Empty(Referenced("state"));
    }

    // An object that is removed keeps its row, and nothing is removed along with something else.
    [Fact]
    public void NoForeignKeyOfTheOntologyRemovesRowsWithTheRowsTheyReferTo()
    {
        Assert.All(
            AbcDwDatabase.OwnTables.Where(table => table.Name.Schema == "ontology").SelectMany(table => table.ForeignKeys),
            foreignKey => Assert.Equal(SqlForeignKeyAction.NoAction, foreignKey.OnDelete));
        Assert.Contains(OntologyTable("object").Columns, column => column.Name.Name == "removed_at");
    }

    // The database keeps a connection's password with its link. AbcDw's own tables have no place for one.
    [Fact]
    public void NoTableOfItsOwnHasAColumnForAPassword()
    {
        Assert.DoesNotContain(
            AbcDwDatabase.OwnTables.SelectMany(table => table.Columns),
            column => column.Name.Name.Contains("password", StringComparison.OrdinalIgnoreCase)
                || column.Name.Name.Contains("secret", StringComparison.OrdinalIgnoreCase));
    }
}
