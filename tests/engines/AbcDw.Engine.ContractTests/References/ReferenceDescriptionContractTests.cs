using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// A reference can be described: what it holds and what it is for, kept as the comment of its
/// table, and in every entry of the record of its definition from then on.
/// </summary>
public abstract class ReferenceDescriptionContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private const string Described = "The currencies prices are kept in.\nBy their ISO 4217 code, as the banks write them.";

    private static readonly SqlObjectName DefinitionChanges = new("reference_registry", "reference_change");
    private static readonly SqlObjectName DefinitionChangeColumns = new("reference_registry", "reference_change_column");
    private static readonly SqlObjectName DefinitionChangeDescriptions = new("reference_registry", "reference_change_description");

    private ReferenceDataController References => new(Controller);

    /// <summary>A reference of currencies keyed on their code, with the ID given, or one of its own.</summary>
    private static ReferenceData Currencies(string? description = null, string? id = null) => new()
    {
        Id = id ?? Unique("ref"),
        Description = description,
        Columns =
        [
            new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, MaxLength = 3, IsNullable = false },
            new SqlColumn { Name = new("name"), DataKind = SqlDataKind.String },
        ],
        KeyColumns = [new("code")],
    };

    private async Task<ReferenceData> CreateCurrenciesAsync(string? description = null)
    {
        var currencies = Currencies(description);
        await References.CreateAsync(currencies);
        return currencies;
    }

    /// <summary>The entries of a reference's definition, latest first, each as what was done and the description it left.</summary>
    private async Task<(ReferenceDataChangeKind Kind, string? Description)[]> DescriptionsAsync(ReferenceData reference) =>
        (await References.GetDefinitionChangesAsync(reference.Id))
            .Select(change => (change.Kind, change.Description))
            .ToArray();

    private async Task<string?> DescriptionOfAsync(ReferenceData reference) =>
        (await References.GetAsync(reference.Id))!.Description;

    private Task DeleteRegistryRowsAsync(SqlObjectName table, ReferenceData reference) =>
        Controller.ExecuteAsync(new DeleteRowsCommand(table)
        {
            Filters = [new SqlFilter(new("reference_id"), SqlFilterOperator.Equal, reference.Id)],
        });

    [Fact]
    public async Task ReferenceCreatedWithADescriptionHasItAsTheCommentOfItsTableInItsFirstEntryAndInTheList()
    {
        var currencies = Currencies(Described);

        await References.CreateAsync(currencies, new SqlContext { User = "ada", Comment = "Prices need one" });

        Assert.Equal(Described, await DescriptionOfAsync(currencies));
        Assert.Equal(Described, (await Controller.QueryAsync(new GetTableQuery(currencies.Table)))!.Comment);
        Assert.Null((await Controller.QueryAsync(new GetTableQuery(currencies.AuditTable)))!.Comment);
        Assert.Equal([(ReferenceDataChangeKind.Created, Described)], await DescriptionsAsync(currencies));
        Assert.Contains(new ReferenceDataSummary(currencies.Id, Described), await References.ListAsync());
    }

    [Fact]
    public async Task DescriptionIsGivenChangedAndTakenAwayEachAnEntryByWhomAndWhyWithTheColumnsAsTheyWere()
    {
        var currencies = await CreateCurrenciesAsync();
        Assert.Null(await DescriptionOfAsync(currencies));
        Assert.Contains(new ReferenceDataSummary(currencies.Id, null), await References.ListAsync());

        await References.SetDescriptionAsync(currencies.Id, "Currencies.", new SqlContext { User = "ada", Comment = "Say what it is" });
        Assert.Equal("Currencies.", await DescriptionOfAsync(currencies));
        await References.SetDescriptionAsync(currencies.Id, Described, new SqlContext { User = "grace", Comment = "Say more" });
        Assert.Equal(Described, await DescriptionOfAsync(currencies));
        Assert.Contains(new ReferenceDataSummary(currencies.Id, Described), await References.ListAsync());
        await References.SetDescriptionAsync(currencies.Id, null, new SqlContext { User = "ada" });

        Assert.Null(await DescriptionOfAsync(currencies));
        Assert.Null((await Controller.QueryAsync(new GetTableQuery(currencies.Table)))!.Comment);
        var changes = await References.GetDefinitionChangesAsync(currencies.Id);
        Assert.Equal(
            [
                (4, ReferenceDataChangeKind.DescriptionChanged, null, "ada", null),
                (3, ReferenceDataChangeKind.DescriptionChanged, Described, "grace", "Say more"),
                (2, ReferenceDataChangeKind.DescriptionChanged, "Currencies.", "ada", "Say what it is"),
                (1, ReferenceDataChangeKind.Created, null, null, null),
            ],
            changes.Select(change => (change.Sequence, change.Kind, change.Description, change.ChangedBy, change.Comment)));
        Assert.All(changes, change => Assert.Null(change.Detail));
        Assert.All(changes, change => Assert.Equal(["code", "name"], change.Columns.Select(column => column.Column.Name.Name)));
    }

    [Fact]
    public async Task GivingTheDescriptionItHasIsNoEntryAndTextOfOnlySpacesIsNone()
    {
        var currencies = await CreateCurrenciesAsync(Described);

        Assert.Empty((await References.PlanSetDescriptionAsync(currencies.Id, Described)).Commands);
        await References.SetDescriptionAsync(currencies.Id, Described);

        // Spaces take it away, and taking away one that is not there is no entry either.
        await References.SetDescriptionAsync(currencies.Id, " \n ");
        await References.SetDescriptionAsync(currencies.Id, "");
        await References.SetDescriptionAsync(currencies.Id, null);

        Assert.Null(await DescriptionOfAsync(currencies));
        Assert.Equal(
            [(ReferenceDataChangeKind.DescriptionChanged, null), (ReferenceDataChangeKind.Created, Described)],
            await DescriptionsAsync(currencies));
    }

    [Fact]
    public async Task EveryOtherChangeKeepsTheDescriptionInItsEntry()
    {
        var currencies = await CreateCurrenciesAsync(Described);

        await References.AlterAsync(
            currencies.Id, [new SqlColumn { Name = new("symbol"), DataKind = SqlDataKind.String, MaxLength = 4 }], [], []);
        await References.AddIndexAsync(currencies.Id, [new SqlSort(new("symbol"))]);

        Assert.Equal(Described, await DescriptionOfAsync(currencies));
        Assert.Equal(
            [
                (ReferenceDataChangeKind.IndexAdded, Described),
                (ReferenceDataChangeKind.ColumnsChanged, Described),
                (ReferenceDataChangeKind.Created, Described),
            ],
            await DescriptionsAsync(currencies));
    }

    [Fact]
    public async Task ChangingTheDescriptionCanBePreviewedAsTheCommentAndTheEntryWithoutChangingAnything()
    {
        var currencies = await CreateCurrenciesAsync();

        var giving = await Controller.QueryAsync(new PreviewBatchQuery(
            (await References.PlanSetDescriptionAsync(currencies.Id, "Currencies.")).Commands));

        Assert.True(giving.WouldSucceed, giving.Failure?.Reason);
        Assert.Equal(
            [
                $"Give table reference.{currencies.Id} the comment \"Currencies.\"",
                "Insert 1 row into table reference_registry.reference_change",
                "Insert 2 rows into table reference_registry.reference_change_column",
                "Insert 1 row into table reference_registry.reference_change_description",
            ],
            giving.Steps.Select(step => step.Description));
        Assert.Null(await DescriptionOfAsync(currencies));
        Assert.Single(await References.GetDefinitionChangesAsync(currencies.Id));

        // Taking it away records no description.
        await References.SetDescriptionAsync(currencies.Id, "Currencies.");
        var takingAway = await Controller.QueryAsync(new PreviewBatchQuery(
            (await References.PlanSetDescriptionAsync(currencies.Id, null)).Commands));
        Assert.Equal(
            [
                $"Take the comment of table reference.{currencies.Id} away",
                "Insert 1 row into table reference_registry.reference_change",
                "Insert 2 rows into table reference_registry.reference_change_column",
            ],
            takingAway.Steps.Select(step => step.Description));
    }

    [Fact]
    public async Task DescriptionThatCannotBeKeptIsRefusedAndTheLongestThatCanIsKeptWhole()
    {
        var currencies = await CreateCurrenciesAsync("Kept.");
        var longest = string.Concat(Enumerable.Repeat("😀", DescriptionRules.MaxLength / 2));

        var tooLong = await Assert.ThrowsAsync<ArgumentException>(
            () => References.SetDescriptionAsync(currencies.Id, new string('x', DescriptionRules.MaxLength + 1)));
        await Assert.ThrowsAsync<ArgumentException>(() => References.SetDescriptionAsync(currencies.Id, "with a \0 in it"));
        await Assert.ThrowsAsync<ArgumentException>(() => References.CreateAsync(Currencies(" ")));

        Assert.Equal(
            $"The description of reference '{currencies.Id}' has 2001 characters. The most allowed is 2000.", tooLong.Message);
        Assert.Equal("Kept.", await DescriptionOfAsync(currencies));
        Assert.Single(await References.GetDefinitionChangesAsync(currencies.Id));

        await References.SetDescriptionAsync(currencies.Id, longest);
        Assert.Equal(longest, await DescriptionOfAsync(currencies));
        Assert.Equal(longest, (await References.GetDefinitionChangesAsync(currencies.Id))[0].Description);
    }

    [Fact]
    public async Task ReferenceThatIsNotThereCannotBeDescribed()
    {
        var missing = Unique("ref");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => References.SetDescriptionAsync(missing, "Nothing to say."));

        Assert.Equal($"Reference '{missing}' does not exist.", refused.Message);
    }

    [Fact]
    public async Task TwoDescriptionsGivenFromTheSameDefinitionCannotBothBeRecordedAsTheNext()
    {
        var currencies = await CreateCurrenciesAsync();
        var first = await References.PlanSetDescriptionAsync(currencies.Id, "Currencies.");
        var second = await References.PlanSetDescriptionAsync(currencies.Id, Described);

        await Controller.ExecuteAsync(first);
        await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(second));

        Assert.Equal("Currencies.", await DescriptionOfAsync(currencies));
        Assert.Equal(2, (await References.GetDefinitionChangesAsync(currencies.Id)).Count);
    }

    [Fact]
    public async Task ReferenceFromBeforeItsDefinitionWasKeptHasTheDescriptionOfItsTableInItsFirstEntry()
    {
        var currencies = await CreateCurrenciesAsync();
        await DeleteRegistryRowsAsync(DefinitionChangeColumns, currencies);
        await DeleteRegistryRowsAsync(DefinitionChanges, currencies);
        await Controller.ExecuteAsync(new SetTableCommentCommand(currencies.Table, "Said by other means."));

        var existing = Assert.Single(await References.GetDefinitionChangesAsync(currencies.Id));
        Assert.Equal((ReferenceDataChangeKind.Existing, "Said by other means."), (existing.Kind, existing.Description));

        await References.SetDescriptionAsync(currencies.Id, Described);

        Assert.Equal(
            [(ReferenceDataChangeKind.DescriptionChanged, Described), (ReferenceDataChangeKind.Existing, "Said by other means.")],
            await DescriptionsAsync(currencies));
    }

    [Fact]
    public async Task DroppedReferenceTakesTheDescriptionsOfItsEntriesAlongAndOneOfTheSameIdBeginsAfresh()
    {
        var currencies = await CreateCurrenciesAsync(Described);
        await References.SetDescriptionAsync(currencies.Id, "Currencies.");

        await References.DropAsync(currencies.Id);

        Assert.Empty((await Controller.QueryAsync(new GetRowsQuery(DefinitionChangeDescriptions, GetRowsQuery.MaxLimit)
        {
            Filters = [new SqlFilter(new("reference_id"), SqlFilterOperator.Equal, currencies.Id)],
        })).Rows);

        await References.CreateAsync(Currencies(id: currencies.Id));
        Assert.Equal([(ReferenceDataChangeKind.Created, null)], await DescriptionsAsync(currencies));
        Assert.Null(await DescriptionOfAsync(currencies));
    }

    [Fact]
    public async Task EntriesLeftByAReferenceDroppedByOtherMeansAreNotTakenForThoseOfANewOneDescriptionsIncluded()
    {
        var currencies = await CreateCurrenciesAsync(Described);
        await References.SetDescriptionAsync(currencies.Id, "Currencies.");
        await Controller.ExecuteAsync(new DropObjectCommand(currencies.Table, SqlObjectKind.Table));
        await Controller.ExecuteAsync(new DropObjectCommand(currencies.AuditTable, SqlObjectKind.Table));

        await References.CreateAsync(Currencies(id: currencies.Id));

        Assert.Equal([(ReferenceDataChangeKind.Created, null)], await DescriptionsAsync(currencies));
    }
}
