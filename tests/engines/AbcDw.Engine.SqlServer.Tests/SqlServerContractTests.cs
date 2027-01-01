using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

// Each class runs one part of the shared ISqlDbController contract against SQL Server.
// The tests themselves live in AbcDw.Engine.ContractTests.

public sealed class SqlServerSchemaTests(SqlServerFixture sqlServer) : SchemaContractTests(sqlServer);

public sealed class SqlServerTableTests(SqlServerFixture sqlServer) : TableContractTests(sqlServer);

public sealed class SqlServerTableCommentTests(SqlServerFixture sqlServer) : TableCommentContractTests(sqlServer);

public sealed class SqlServerIndexTests(SqlServerFixture sqlServer) : IndexContractTests(sqlServer);

public sealed class SqlServerIndexCommandTests(SqlServerFixture sqlServer) : IndexCommandContractTests(sqlServer);

public sealed class SqlServerForeignKeyTests(SqlServerFixture sqlServer) : ForeignKeyContractTests(sqlServer);

public sealed class SqlServerForeignKeyCascadeTests(SqlServerFixture sqlServer) : ForeignKeyCascadeContractTests(sqlServer);

public sealed class SqlServerForeignKeyCommandTests(SqlServerFixture sqlServer) : ForeignKeyCommandContractTests(sqlServer);

public sealed class SqlServerCheckTests(SqlServerFixture sqlServer) : CheckContractTests(sqlServer);

public sealed class SqlServerTriggerTests(SqlServerFixture sqlServer) : TriggerContractTests(sqlServer);

public sealed class SqlServerViewTests(SqlServerFixture sqlServer) : ViewContractTests(sqlServer);

public sealed class SqlServerRoutineTests(SqlServerFixture sqlServer) : RoutineContractTests(sqlServer);

public sealed class SqlServerLoadTests(SqlServerFixture sqlServer) : LoadContractTests(sqlServer);

public sealed class SqlServerLockTests(SqlServerFixture sqlServer) : LockContractTests(sqlServer);

public sealed class SqlServerRowsTests(SqlServerFixture sqlServer) : RowsContractTests(sqlServer);

public sealed class SqlServerRowCommandTests(SqlServerFixture sqlServer) : RowCommandContractTests(sqlServer);

public sealed class SqlServerBulkInsertTests(SqlServerFixture sqlServer) : BulkInsertContractTests(sqlServer);

public sealed class SqlServerDirectoryConnectionTests(SqlServerFixture sqlServer) : DirectoryConnectionContractTests(sqlServer);

public sealed class SqlServerFileSourceTests(SqlServerFixture sqlServer) : FileSourceContractTests(sqlServer);

public sealed class SqlServerRowKeyTests(SqlServerFixture sqlServer) : RowKeyContractTests(sqlServer);

public sealed class SqlServerRowConstraintTests(SqlServerFixture sqlServer) : RowConstraintContractTests(sqlServer);

public sealed class SqlServerAlterTableTests(SqlServerFixture sqlServer) : AlterTableContractTests(sqlServer);

public sealed class SqlServerIdentityColumnTests(SqlServerFixture sqlServer) : IdentityColumnContractTests(sqlServer);

public sealed class SqlServerColumnSizeTests(SqlServerFixture sqlServer) : ColumnSizeContractTests(sqlServer);

public sealed class SqlServerColumnChangeTests(SqlServerFixture sqlServer) : ColumnChangeContractTests(sqlServer);

public sealed class SqlServerColumnUseTests(SqlServerFixture sqlServer) : ColumnUseContractTests(sqlServer);

public sealed class SqlServerBatchTests(SqlServerFixture sqlServer) : BatchContractTests(sqlServer);

public sealed class SqlServerOpenBatchTests(SqlServerFixture sqlServer) : OpenBatchContractTests(sqlServer);

public sealed class SqlServerDialectTests(SqlServerFixture sqlServer) : DialectContractTests(sqlServer);

public sealed class SqlServerContextTests(SqlServerFixture sqlServer) : ContextContractTests(sqlServer);

public sealed class SqlServerReferenceDataTests(SqlServerFixture sqlServer) : ReferenceDataContractTests(sqlServer);

public sealed class SqlServerReferenceColumnChangeTests(SqlServerFixture sqlServer) : ReferenceColumnChangeContractTests(sqlServer);

public sealed class SqlServerReferenceIndexTests(SqlServerFixture sqlServer) : ReferenceIndexContractTests(sqlServer);

public sealed class SqlServerReferenceForeignKeyTests(SqlServerFixture sqlServer) : ReferenceForeignKeyContractTests(sqlServer);

public sealed class SqlServerReferenceCheckTests(SqlServerFixture sqlServer) : ReferenceCheckContractTests(sqlServer);

public sealed class SqlServerReferenceCreationTests(SqlServerFixture sqlServer) : ReferenceCreationContractTests(sqlServer);

public sealed class SqlServerReferenceDescriptionTests(SqlServerFixture sqlServer) : ReferenceDescriptionContractTests(sqlServer);

public sealed class SqlServerReferenceDataImportTests(SqlServerFixture sqlServer) : ReferenceDataImportContractTests(sqlServer);

public sealed class SqlServerConnectionTests(SqlServerFixture sqlServer) : ConnectionContractTests(sqlServer);

public sealed class SqlServerDatabaseTests(SqlServerFixture sqlServer) : DatabaseContractTests(sqlServer);

public sealed class SqlServerDeploymentEnvironmentTests(SqlServerFixture sqlServer) : DeploymentEnvironmentContractTests(sqlServer);

public sealed class SqlServerEnvironmentVariableTests(SqlServerFixture sqlServer) : EnvironmentVariableContractTests(sqlServer);

public sealed class SqlServerEnvironmentVariableSqlTests(SqlServerFixture sqlServer) : EnvironmentVariableSqlContractTests(sqlServer);

public sealed class SqlServerSecretStoreTests(SqlServerFixture sqlServer) : SecretStoreContractTests(sqlServer);

public sealed class SqlServerUserAccessTests(SqlServerFixture sqlServer) : UserAccessContractTests(sqlServer);

public sealed class SqlServerUserTokenTests(SqlServerFixture sqlServer) : UserTokenContractTests(sqlServer);

public sealed class SqlServerSignInMethodTests(SqlServerFixture sqlServer) : SignInMethodContractTests(sqlServer);

public sealed class SqlServerAgentSettingsTests(SqlServerFixture sqlServer) : AgentSettingsContractTests(sqlServer);

public sealed class SqlServerAgentChatTests(SqlServerFixture sqlServer) : AgentChatContractTests(sqlServer);

public sealed class SqlServerAgentChatAnswererTests(SqlServerFixture sqlServer) : AgentChatAnswererContractTests(sqlServer);

public sealed class SqlServerAgentChatNamerTests(SqlServerFixture sqlServer) : AgentChatNamerContractTests(sqlServer);

public sealed class SqlServerRelationTests(SqlServerFixture sqlServer) : RelationContractTests(sqlServer);

public sealed class SqlServerReadingViewsTests(SqlServerFixture sqlServer) : ReadingViewsContractTests(sqlServer);

public sealed class SqlServerDataSourceTests(SqlServerFixture sqlServer) : DataSourceContractTests(sqlServer);

public sealed class SqlServerDatasetColumnCommentTests(SqlServerFixture sqlServer) : DatasetColumnCommentContractTests(sqlServer);

public sealed class SqlServerDataSourceDescriptionTests(SqlServerFixture sqlServer) : DataSourceDescriptionContractTests(sqlServer);

public sealed class SqlServerLinkContractTests(SqlServerFixture sqlServer) : LinkContractTests(sqlServer);

public sealed class SqlServerDataConnectionContractTests(SqlServerFixture sqlServer) : DataConnectionContractTests(sqlServer);

public sealed class SqlServerDataTransformationTests(SqlServerFixture sqlServer) : DataTransformationContractTests(sqlServer);

public sealed class SqlServerDataTransformationReadableTests(SqlServerFixture sqlServer) : DataTransformationReadableContractTests(sqlServer);

public sealed class SqlServerDataRefreshTests(SqlServerFixture sqlServer) : DataRefreshContractTests(sqlServer);

public sealed class SqlServerDataTransformationIdentityKeyTests(SqlServerFixture sqlServer) : DataTransformationIdentityKeyContractTests(sqlServer);

public sealed class SqlServerIdentityKeyTests(SqlServerFixture sqlServer) : IdentityKeyContractTests(sqlServer);

public sealed class SqlServerUniqueConstraintTests(SqlServerFixture sqlServer) : UniqueConstraintContractTests(sqlServer);

public sealed class SqlServerDataTransformationIndexTests(SqlServerFixture sqlServer) : DataTransformationIndexContractTests(sqlServer);

public sealed class SqlServerDataTransformationConstraintTests(SqlServerFixture sqlServer) : DataTransformationConstraintContractTests(sqlServer);
public sealed class SqlServerDataTransformationForeignKeyTests(SqlServerFixture sqlServer) : DataTransformationForeignKeyContractTests(sqlServer);
public sealed class SqlServerDataTransformationRebuildTests(SqlServerFixture sqlServer) : DataTransformationRebuildContractTests(sqlServer);

public sealed class SqlServerDataTransformationIncrementalTests(SqlServerFixture sqlServer) : DataTransformationIncrementalContractTests(sqlServer);

public sealed class SqlServerDataRefreshRunTests(SqlServerFixture sqlServer) : DataRefreshRunContractTests(sqlServer);

public sealed class SqlServerDataRefreshScheduleTests(SqlServerFixture sqlServer) : DataRefreshScheduleContractTests(sqlServer);

public sealed class SqlServerDataTransformationTagTests(SqlServerFixture sqlServer) : DataTransformationTagContractTests(sqlServer);

public sealed class SqlServerDataTransformationTaggingTests(SqlServerFixture sqlServer) : DataTransformationTaggingContractTests(sqlServer);

public sealed class SqlServerDataRefreshSchedulerTests(SqlServerFixture sqlServer) : DataRefreshSchedulerContractTests(sqlServer);

public sealed class SqlServerDataValidationTests(SqlServerFixture sqlServer) : DataValidationContractTests(sqlServer);

public sealed class SqlServerDataValidationRefreshTests(SqlServerFixture sqlServer) : DataValidationRefreshContractTests(sqlServer);

public sealed class SqlServerDataValidationAggregateTests(SqlServerFixture sqlServer) : DataValidationAggregateContractTests(sqlServer);

public sealed class SqlServerDataValidationChangeTests(SqlServerFixture sqlServer) : DataValidationChangeContractTests(sqlServer);

public sealed class SqlServerDataTransformationChangeTests(SqlServerFixture sqlServer) : DataTransformationChangeContractTests(sqlServer);

public sealed class SqlServerPopulationMappingTests(SqlServerFixture sqlServer) : PopulationMappingContractTests(sqlServer);

public sealed class SqlServerReadTests(SqlServerFixture sqlServer) : ReadContractTests(sqlServer)
{
    /// <summary>
    /// A page is cut from numbered rows, which SQL Server takes as a wish for few rows and
    /// plans for. A read that also counts all its rows reads every one of them, and says so,
    /// so that it is not planned as a loop that looks up what is joined row by row.
    /// </summary>
    [Fact]
    public async Task AReadThatCountsAllItsRowsTellsTheServerThatEveryRowIsRead()
    {
        var read = new SqlRead { From = new(new("warehouse", "any"), "t0"), Outputs = [new SqlReadColumn("t0", new("id"), SqlDataKind.Int32)] };
        async Task<string> StatementAsync(bool countsRows) => (await Controller.QueryAsync(new GetReadStatementQuery(
            new ReadQuery { Read = read, Limit = 10, RunAs = AbcDwRoles.ConsumerReads, CountsRows = countsRows }))).Sql;

        Assert.EndsWith("ORDER BY r.n\nOPTION (USE HINT('DISABLE_OPTIMIZER_ROWGOAL'))", await StatementAsync(countsRows: true));
        Assert.EndsWith("ORDER BY r.n", await StatementAsync(countsRows: false));
    }
}

public sealed class SqlServerRelatedPopulationTests(SqlServerFixture sqlServer) : RelatedPopulationContractTests(sqlServer);

public sealed class SqlServerScalarExpressionTests(SqlServerFixture sqlServer) : ScalarExpressionContractTests(sqlServer);

public sealed class SqlServerPopulationExpressionTests(SqlServerFixture sqlServer) : PopulationExpressionContractTests(sqlServer);

public sealed class SqlServerPathFilterTests(SqlServerFixture sqlServer) : PathFilterContractTests(sqlServer);

public sealed class SqlServerPathFilterEdgeTests(SqlServerFixture sqlServer) : PathFilterEdgeContractTests(sqlServer);

public sealed class SqlServerPageLookupTests(SqlServerFixture sqlServer) : PageLookupContractTests(sqlServer);

public sealed class SqlServerSemanticQueryTests(SqlServerFixture sqlServer) : SemanticQueryContractTests(sqlServer)
{
    /// <summary>
    /// On SQL Server a statement has one view of the data only where the database is set to
    /// give it. A query reads the same rows more than once, so it is answered only there.
    /// </summary>
    [Fact]
    public async Task ADatabaseThatDoesNotGiveAStatementOneViewOfTheDataAnswersNoQueryUntilItDoes()
    {
        await SeedAsync();
        var hotLeads = Fixture("hot-leads.query.json");
        await sqlServer.ExecuteAsync($"ALTER DATABASE [{Controller.Connection.Database}] SET READ_COMMITTED_SNAPSHOT OFF WITH ROLLBACK IMMEDIATE");
        Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
        try
        {
            var page = await PageAsync(hotLeads);

            Assert.False(page.IsRead);
            Assert.Empty(page.Rows);
            Assert.Equal(AbcDw.Semantic.QueryPageFailureCode.SnapshotReadsOff, page.Failure!.Code);
            Assert.Contains("An administrator can turn consistent reads on", page.Failure.Message);
        }
        finally
        {
            await new AbcDwDatabase(Controller).EnableSnapshotReadsAsync();
        }

        Assert.Equal(4, (await PageAsync(hotLeads)).Rows.Count);
    }
}

public sealed class SqlServerSemanticControllerTests(SqlServerFixture sqlServer) : SemanticControllerContractTests(sqlServer);

public sealed class SqlServerReportControllerTests(SqlServerFixture sqlServer) : ReportControllerContractTests(sqlServer);

public sealed class SqlServerReportDateRangeTests(SqlServerFixture sqlServer) : ReportDateRangeContractTests(sqlServer);

public sealed class SqlServerReportSelectionTests(SqlServerFixture sqlServer) : ReportSelectionContractTests(sqlServer);
