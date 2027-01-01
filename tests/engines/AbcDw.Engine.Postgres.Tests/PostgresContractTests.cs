using AbcDw.Engine.ContractTests;

namespace AbcDw.Engine.Postgres.Tests;

// Each class runs one part of the shared ISqlDbController contract against PostgreSQL.
// The tests themselves live in AbcDw.Engine.ContractTests.

public sealed class PostgresSchemaTests(PostgresFixture postgres) : SchemaContractTests(postgres);

public sealed class PostgresTableTests(PostgresFixture postgres) : TableContractTests(postgres);

public sealed class PostgresTableCommentTests(PostgresFixture postgres) : TableCommentContractTests(postgres);

public sealed class PostgresIndexTests(PostgresFixture postgres) : IndexContractTests(postgres);

public sealed class PostgresIndexCommandTests(PostgresFixture postgres) : IndexCommandContractTests(postgres);

public sealed class PostgresForeignKeyTests(PostgresFixture postgres) : ForeignKeyContractTests(postgres);

public sealed class PostgresForeignKeyCascadeTests(PostgresFixture postgres) : ForeignKeyCascadeContractTests(postgres);

public sealed class PostgresForeignKeyCommandTests(PostgresFixture postgres) : ForeignKeyCommandContractTests(postgres);

public sealed class PostgresCheckTests(PostgresFixture postgres) : CheckContractTests(postgres);

public sealed class PostgresTriggerTests(PostgresFixture postgres) : TriggerContractTests(postgres);

public sealed class PostgresViewTests(PostgresFixture postgres) : ViewContractTests(postgres);

public sealed class PostgresRoutineTests(PostgresFixture postgres) : RoutineContractTests(postgres);

public sealed class PostgresLoadTests(PostgresFixture postgres) : LoadContractTests(postgres);

public sealed class PostgresLockTests(PostgresFixture postgres) : LockContractTests(postgres);

public sealed class PostgresRowsTests(PostgresFixture postgres) : RowsContractTests(postgres);

public sealed class PostgresRowCommandTests(PostgresFixture postgres) : RowCommandContractTests(postgres);

public sealed class PostgresBulkInsertTests(PostgresFixture postgres) : BulkInsertContractTests(postgres);

public sealed class PostgresDirectoryConnectionTests(PostgresFixture postgres) : DirectoryConnectionContractTests(postgres);

public sealed class PostgresFileSourceTests(PostgresFixture postgres) : FileSourceContractTests(postgres);

public sealed class PostgresRowKeyTests(PostgresFixture postgres) : RowKeyContractTests(postgres);

public sealed class PostgresRowConstraintTests(PostgresFixture postgres) : RowConstraintContractTests(postgres);

public sealed class PostgresAlterTableTests(PostgresFixture postgres) : AlterTableContractTests(postgres);

public sealed class PostgresIdentityColumnTests(PostgresFixture postgres) : IdentityColumnContractTests(postgres);

public sealed class PostgresColumnSizeTests(PostgresFixture postgres) : ColumnSizeContractTests(postgres);

public sealed class PostgresColumnChangeTests(PostgresFixture postgres) : ColumnChangeContractTests(postgres);

public sealed class PostgresColumnUseTests(PostgresFixture postgres) : ColumnUseContractTests(postgres);

public sealed class PostgresBatchTests(PostgresFixture postgres) : BatchContractTests(postgres);

public sealed class PostgresOpenBatchTests(PostgresFixture postgres) : OpenBatchContractTests(postgres);

public sealed class PostgresDialectTests(PostgresFixture postgres) : DialectContractTests(postgres);

public sealed class PostgresContextTests(PostgresFixture postgres) : ContextContractTests(postgres);

public sealed class PostgresReferenceDataTests(PostgresFixture postgres) : ReferenceDataContractTests(postgres);

public sealed class PostgresReferenceColumnChangeTests(PostgresFixture postgres) : ReferenceColumnChangeContractTests(postgres);

public sealed class PostgresReferenceIndexTests(PostgresFixture postgres) : ReferenceIndexContractTests(postgres);

public sealed class PostgresReferenceForeignKeyTests(PostgresFixture postgres) : ReferenceForeignKeyContractTests(postgres);

public sealed class PostgresReferenceCheckTests(PostgresFixture postgres) : ReferenceCheckContractTests(postgres);

public sealed class PostgresReferenceCreationTests(PostgresFixture postgres) : ReferenceCreationContractTests(postgres);

public sealed class PostgresReferenceDescriptionTests(PostgresFixture postgres) : ReferenceDescriptionContractTests(postgres);

public sealed class PostgresReferenceDataImportTests(PostgresFixture postgres) : ReferenceDataImportContractTests(postgres);

public sealed class PostgresConnectionTests(PostgresFixture postgres) : ConnectionContractTests(postgres);

public sealed class PostgresDatabaseTests(PostgresFixture postgres) : DatabaseContractTests(postgres);

public sealed class PostgresDeploymentEnvironmentTests(PostgresFixture postgres) : DeploymentEnvironmentContractTests(postgres);

public sealed class PostgresEnvironmentVariableTests(PostgresFixture postgres) : EnvironmentVariableContractTests(postgres);

public sealed class PostgresEnvironmentVariableSqlTests(PostgresFixture postgres) : EnvironmentVariableSqlContractTests(postgres);

public sealed class PostgresSecretStoreTests(PostgresFixture postgres) : SecretStoreContractTests(postgres);

public sealed class PostgresUserAccessTests(PostgresFixture postgres) : UserAccessContractTests(postgres);

public sealed class PostgresUserTokenTests(PostgresFixture postgres) : UserTokenContractTests(postgres);

public sealed class PostgresSignInMethodTests(PostgresFixture postgres) : SignInMethodContractTests(postgres);

public sealed class PostgresAgentSettingsTests(PostgresFixture postgres) : AgentSettingsContractTests(postgres);

public sealed class PostgresAgentChatTests(PostgresFixture postgres) : AgentChatContractTests(postgres);

public sealed class PostgresAgentChatAnswererTests(PostgresFixture postgres) : AgentChatAnswererContractTests(postgres);

public sealed class PostgresAgentChatNamerTests(PostgresFixture postgres) : AgentChatNamerContractTests(postgres);

public sealed class PostgresRelationTests(PostgresFixture postgres) : RelationContractTests(postgres);

public sealed class PostgresReadingViewsTests(PostgresFixture postgres) : ReadingViewsContractTests(postgres);

public sealed class PostgresDataSourceTests(PostgresFixture postgres) : DataSourceContractTests(postgres);

public sealed class PostgresDatasetColumnCommentTests(PostgresFixture postgres) : DatasetColumnCommentContractTests(postgres);

public sealed class PostgresDataSourceDescriptionTests(PostgresFixture postgres) : DataSourceDescriptionContractTests(postgres);

public sealed class PostgresLinkContractTests(PostgresFixture postgres) : LinkContractTests(postgres);

public sealed class PostgresDataConnectionContractTests(PostgresFixture postgres) : DataConnectionContractTests(postgres);

public sealed class PostgresDataTransformationTests(PostgresFixture postgres) : DataTransformationContractTests(postgres);

public sealed class PostgresDataTransformationReadableTests(PostgresFixture postgres) : DataTransformationReadableContractTests(postgres);

public sealed class PostgresDataRefreshTests(PostgresFixture postgres) : DataRefreshContractTests(postgres);

public sealed class PostgresDataTransformationIdentityKeyTests(PostgresFixture postgres) : DataTransformationIdentityKeyContractTests(postgres);

public sealed class PostgresIdentityKeyTests(PostgresFixture postgres) : IdentityKeyContractTests(postgres);

public sealed class PostgresUniqueConstraintTests(PostgresFixture postgres) : UniqueConstraintContractTests(postgres);

public sealed class PostgresDataTransformationIndexTests(PostgresFixture postgres) : DataTransformationIndexContractTests(postgres);

public sealed class PostgresDataTransformationConstraintTests(PostgresFixture postgres) : DataTransformationConstraintContractTests(postgres);
public sealed class PostgresDataTransformationForeignKeyTests(PostgresFixture postgres) : DataTransformationForeignKeyContractTests(postgres);
public sealed class PostgresDataTransformationRebuildTests(PostgresFixture postgres) : DataTransformationRebuildContractTests(postgres);

public sealed class PostgresDataTransformationIncrementalTests(PostgresFixture postgres) : DataTransformationIncrementalContractTests(postgres);

public sealed class PostgresDataRefreshRunTests(PostgresFixture postgres) : DataRefreshRunContractTests(postgres);

public sealed class PostgresDataRefreshScheduleTests(PostgresFixture postgres) : DataRefreshScheduleContractTests(postgres);

public sealed class PostgresDataTransformationTagTests(PostgresFixture postgres) : DataTransformationTagContractTests(postgres);

public sealed class PostgresDataTransformationTaggingTests(PostgresFixture postgres) : DataTransformationTaggingContractTests(postgres);

public sealed class PostgresDataRefreshSchedulerTests(PostgresFixture postgres) : DataRefreshSchedulerContractTests(postgres);

public sealed class PostgresDataValidationTests(PostgresFixture postgres) : DataValidationContractTests(postgres);

public sealed class PostgresDataValidationRefreshTests(PostgresFixture postgres) : DataValidationRefreshContractTests(postgres);

public sealed class PostgresDataValidationAggregateTests(PostgresFixture postgres) : DataValidationAggregateContractTests(postgres);

public sealed class PostgresDataValidationChangeTests(PostgresFixture postgres) : DataValidationChangeContractTests(postgres);

public sealed class PostgresDataTransformationChangeTests(PostgresFixture postgres) : DataTransformationChangeContractTests(postgres);

public sealed class PostgresPopulationMappingTests(PostgresFixture postgres) : PopulationMappingContractTests(postgres);

public sealed class PostgresReadTests(PostgresFixture postgres) : ReadContractTests(postgres);

public sealed class PostgresSemanticQueryTests(PostgresFixture postgres) : SemanticQueryContractTests(postgres);

public sealed class PostgresRelatedPopulationTests(PostgresFixture postgres) : RelatedPopulationContractTests(postgres);

public sealed class PostgresScalarExpressionTests(PostgresFixture postgres) : ScalarExpressionContractTests(postgres);

public sealed class PostgresPopulationExpressionTests(PostgresFixture postgres) : PopulationExpressionContractTests(postgres);

public sealed class PostgresPathFilterTests(PostgresFixture postgres) : PathFilterContractTests(postgres);

public sealed class PostgresPathFilterEdgeTests(PostgresFixture postgres) : PathFilterEdgeContractTests(postgres);

public sealed class PostgresPageLookupTests(PostgresFixture postgres) : PageLookupContractTests(postgres);

public sealed class PostgresSemanticControllerTests(PostgresFixture postgres) : SemanticControllerContractTests(postgres);

public sealed class PostgresReportControllerTests(PostgresFixture postgres) : ReportControllerContractTests(postgres);

public sealed class PostgresReportDateRangeTests(PostgresFixture postgres) : ReportDateRangeContractTests(postgres);

public sealed class PostgresReportSelectionTests(PostgresFixture postgres) : ReportSelectionContractTests(postgres);
