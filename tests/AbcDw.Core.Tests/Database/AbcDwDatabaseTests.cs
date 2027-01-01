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
            ["data_source_registry", "transformation_registry", "validation_registry", "reference_registry", "semantic_registry", "report_registry"],
            Names(AbcDwSchemaGroup.Catalog));
        Assert.Equal(["deployment_registry", "access_registry", "agent_registry"], Names(AbcDwSchemaGroup.Deployment));
        Assert.Contains(ReferenceData.Schema, Names(AbcDwSchemaGroup.Warehouse));
        Assert.Contains(DataValidationView.Schema, Names(AbcDwSchemaGroup.Warehouse));
    }

    [Fact]
    public void TheWarehouseSchemasAreListedBeforeTheCatalogSchemasAndTheDeploymentsOwnLast()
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
    public void TheTablesOfItsOwnAreThoseOfTheRegistries()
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
                "data_source_registry.directory_connection",
                "data_source_registry.data_source_directory",
                "data_source_registry.file_dataset",
                "data_source_registry.file_dataset_column",
                "data_source_registry.dataset_file",
                "data_source_registry.dataset_load",
                "data_source_registry.dataset_rejected_file",
                "data_source_registry.file_dataset_folder",
                "data_source_registry.dataset_archived_file",
                "transformation_registry.transformation",
                "transformation_registry.transformation_change",
                "transformation_registry.transformation_revision",
                "transformation_registry.transformation_revision_column",
                "transformation_registry.transformation_column",
                "transformation_registry.transformation_dependency",
                "transformation_registry.transformation_identity_column",
                "transformation_registry.transformation_incremental_fragment",
                "transformation_registry.transformation_index",
                "transformation_registry.transformation_index_column",
                "transformation_registry.transformation_constraint",
                "transformation_registry.transformation_constraint_column",
                "transformation_registry.transformation_constraint_target",
                "transformation_registry.transformation_change_clearing",
                "transformation_registry.refresh_run",
                "transformation_registry.refresh_execution",
                "transformation_registry.transformation_publication",
                "transformation_registry.refresh_cancel_request",
                "transformation_registry.refresh_run_type",
                "transformation_registry.refresh_execution_load",
                "transformation_registry.transformation_earlier_value",
                "transformation_registry.refresh_schedule",
                "transformation_registry.refresh_schedule_change",
                "transformation_registry.refresh_schedule_occurrence",
                "transformation_registry.transformation_tag",
                "transformation_registry.transformation_tag_assignment",
                "transformation_registry.transformation_change_tag",
                "validation_registry.validation",
                "validation_registry.validation_change",
                "validation_registry.validation_result",
                "validation_registry.validation_check",
                "reference_registry.reference_change",
                "reference_registry.reference_change_column",
                "reference_registry.reference_change_description",
                "reference_registry.reference_check",
                "semantic_registry.object",
                "semantic_registry.object_revision",
                "report_registry.report",
                "report_registry.report_revision",
                "deployment_registry.environment",
                "deployment_registry.secret",
                "deployment_registry.environment_variable",
                "access_registry.user_account",
                "access_registry.user_password",
                "access_registry.user_session",
                "access_registry.sign_in_method",
                "access_registry.user_identity",
                "access_registry.sign_in_rule",
                "access_registry.user_token",
                "agent_registry.settings_revision",
                "agent_registry.chat",
                "agent_registry.chat_message",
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
    public void TheEnvironmentHasRoomForTheLongestNameAndTagAndIsKeptRevisionByRevision()
    {
        var environment = AbcDwDatabase.OwnTables.Single(table => table.Name.Name == "environment");

        Assert.Equal(["revision"], environment.KeyColumns.Select(key => key.Name));
        Assert.Equal(DeploymentEnvironment.MaxNameLength, MaxLength("environment", "name"));
        Assert.Equal(DeploymentEnvironment.MaxTagLength, MaxLength("environment", "tag"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("environment", "changed_by"));
        Assert.Equal(SqlContext.MaxCommentLength, MaxLength("environment", "comment"));
        Assert.All(
            Enum.GetNames<DeploymentColor>(), color => Assert.True(color.Length <= MaxLength("environment", "color")));
        Assert.Equal(
            ["name", "tag", "color", "changed_by", "comment"],
            environment.Columns.Where(column => column.IsNullable).Select(column => column.Name.Name));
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

    // The database keeps a connection's password with its link, and AbcDw keeps a secret only
    // as its key sealed it. So of all its tables one column holds anything of a secret, and
    // that one holds bytes that are not the secret. No column holds a password or a secret as
    // it was given: the other columns that are named for one hold the name of a secret.
    [Fact]
    public void NoTableOfItsOwnHasAColumnForAPasswordOrASecretAsItWasGiven()
    {
        var named = AbcDwDatabase.OwnTables
            .SelectMany(table => table.Columns.Select(column => (Table: table.Name.Name, Column: column)))
            .Where(each => new[] { "password", "secret", "sealed", "credential", "token", "key_id" }
                .Any(word => each.Column.Name.Name.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .Select(each => $"{each.Table}.{each.Column.Name.Name}: {each.Column.DataKind}")
            .ToArray();

        Assert.Equal(
            [
                // The name of the secret a connection signs in with, which is no secret.
                "connection.password_secret: String",

                // What the key made of a secret, and which key it was.
                "secret.sealed_value: Binary",
                "secret.key_id: String",

                // The hash of a user's password, which the password cannot be had back from.
                "user_password.password_hash: String",

                // The hash of the token of a session, which is not the token.
                "user_session.token_hash: String",

                // The name of the secret a sign-in method is let into its provider with, which is no secret.
                "sign_in_method.secret: String",

                // The hash of a token a system signs in with, which is not the token.
                "user_token.token_hash: String",

                // How many tokens a provider counted for an answer of the agent, which are numbers and the token of nothing.
                "chat_message.input_tokens: Int64",
                "chat_message.output_tokens: Int64",
            ],
            named);
        Assert.Equal(SecretRules.MaxNameLength, MaxLength("connection", "password_secret"));
        Assert.Equal(SecretRules.MaxNameLength, MaxLength("sign_in_method", "secret"));
        Assert.Equal(SecretRules.MaxNameLength, MaxLength("secret", "name"));
        Assert.Equal(SecretKey.Create().Id.Length, MaxLength("secret", "key_id"));
        Assert.True(PasswordHash.Of(new SqlSecret("a password of some length")).Length <= MaxLength("user_password", "password_hash"));
        Assert.Equal(64, MaxLength("user_session", "token_hash"));
        Assert.Equal(64, MaxLength("user_token", "token_hash"));

        // And the table of secrets keeps what a secret is now, with no place for what it was.
        Assert.Equal(
            ["name"],
            AbcDwDatabase.OwnTables.Single(table => table.Name.Name == "secret").KeyColumns.Select(key => key.Name));
    }
}
