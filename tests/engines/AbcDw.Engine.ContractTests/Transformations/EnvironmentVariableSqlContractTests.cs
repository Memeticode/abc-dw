using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Environment variables in SQL: a transformation or a validation names a variable with a tag,
/// the view that is made of the SQL holds the variable's value, and a variable that is given
/// another value has those views made again, with the tables left as they are until they are
/// refreshed.
/// </summary>
public abstract class EnvironmentVariableSqlContractTests(SqlEngineFixture engine) : RefreshContractTests(engine)
{
    private EnvironmentVariableController Variables => new(Controller);

    private DataValidationController Validations => new(Controller);

    private async Task<string> SetAsync(string name, EnvironmentVariableKind kind, string value)
    {
        await Variables.SetAsync(new EnvironmentVariable { Name = name, Kind = kind, Value = value });
        return name;
    }

    /// <summary>The definition of a transformation that keeps the orders of at least the amount a variable says.</summary>
    private DataTransformation SalesFrom(Orders orders, string variable) => Changed(
        Sales(orders), $"{SalesSql(orders)} WHERE amount >= {{env:{variable}}}");

    /// <summary>The IDs of the orders the table of a transformation holds, in order.</summary>
    private async Task<long[]> OrderIdsAsync(DataTransformation sales) =>
        (await PublishedAsync(sales)).Select(row => (long)row[0]!).ToArray();

    private async Task<string> InputViewAsync(DataTransformation transformation) =>
        (await Controller.QueryAsync(new GetViewQuery(DataTransformationInternalDefinition.InputViewOf(transformation.Id))))!
        .Definition;

    [Fact]
    public async Task SqlNamesAVariableAndItsViewHoldsTheValueWhileTheDefinitionKeepsTheTag()
    {
        var orders = await CreateOrdersAsync();
        var minimum = await SetAsync(Unique("minimum"), EnvironmentVariableKind.Decimal, "15");
        var sales = SalesFrom(orders, minimum);

        // The SQL is looked at with the value where the tag is, and returns what it returns with it.
        var inspection = await Transformations.InspectAsync(sales.InputSql);
        Assert.Equal(["order_id", "customer", "amount"], inspection.Columns.Select(column => column.Name.Name));

        await Transformations.RegisterAsync(sales);
        await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(new[] { 2L }, await OrderIdsAsync(sales));
        Assert.Contains($"{{env:{minimum}}}", (await Transformations.GetAsync(sales.Id))!.InputSql);
        var view = await InputViewAsync(sales);
        Assert.DoesNotContain("{env", view);
        Assert.Contains("15", view);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task VariableThatIsGivenAnotherValueHasTheViewMadeAgainAndTheTableKeepsItsRowsUntilItIsRefreshed()
    {
        var orders = await CreateOrdersAsync();
        var minimum = await SetAsync(Unique("minimum"), EnvironmentVariableKind.Decimal, "15");
        var sales = SalesFrom(orders, minimum);
        await Transformations.RegisterAsync(sales);
        await Refreshes.RefreshAsync(sales.Id);
        Assert.Empty(await Refreshes.GetEarlierValuesAsync(sales.Id));

        // The change is shown as what it does: the record, and the view made again.
        var changed = new EnvironmentVariable { Name = minimum, Kind = EnvironmentVariableKind.Decimal, Value = "10" };
        var plan = await Variables.PlanSetAsync(changed);
        var steps = plan.Commands.Select(SqlCommandDescriptions.Describe).ToArray();
        Assert.Equal("Insert 1 row into table deployment_registry.environment_variable", steps[0]);
        Assert.Contains(steps, step => step.Contains($"view transform.v_input_{sales.Id}", StringComparison.Ordinal));
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Contains("15", await InputViewAsync(sales));

        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        await Variables.SetAsync(changed);

        // The view has the new value. The table holds what it held, and says which value that was loaded with.
        Assert.Contains("10", await InputViewAsync(sales));
        Assert.Equal(new[] { 2L }, await OrderIdsAsync(sales));
        var earlier = Assert.Single(await Refreshes.GetEarlierValuesAsync(sales.Id));
        Assert.Equal((sales.Id, minimum, EnvironmentVariableKind.Decimal, "15"), (
            earlier.TransformationId, earlier.Variable, earlier.Kind, earlier.Value));
        Assert.InRange(earlier.ChangedAt, before, DateTimeOffset.UtcNow.AddSeconds(5));

        // Changed again before a refresh, the table still holds rows of the value it was loaded with.
        await Variables.SetAsync(changed with { Value = "12" });
        Assert.Equal("15", Assert.Single(await Refreshes.GetEarlierValuesAsync(sales.Id)).Value);

        // A refresh loads with the value the variable has now, and nothing of an earlier value is left.
        await Variables.SetAsync(changed);
        await Refreshes.RefreshAsync(sales.Id);
        Assert.Equal(new[] { 1L, 2L }, await OrderIdsAsync(sales));
        Assert.Empty(await Refreshes.GetEarlierValuesAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task TableThatWasNeverLoadedHoldsNoRowsOfAnEarlierValue()
    {
        var orders = await CreateOrdersAsync();
        var minimum = await SetAsync(Unique("minimum"), EnvironmentVariableKind.Decimal, "15");
        var sales = SalesFrom(orders, minimum);
        await Transformations.RegisterAsync(sales);

        await SetAsync(minimum, EnvironmentVariableKind.Decimal, "10");

        Assert.Empty(await Refreshes.GetEarlierValuesAsync(sales.Id));
        await Refreshes.RefreshAsync(sales.Id);
        Assert.Equal(new[] { 1L, 2L }, await OrderIdsAsync(sales));
    }

    [Fact]
    public async Task ValueOfEachKindStandsInTheSqlAsAValueOfThatKind()
    {
        var orders = await CreateOrdersAsync();
        var customer = await SetAsync(Unique("customer"), EnvironmentVariableKind.Text, "acme");
        var label = await SetAsync(Unique("label"), EnvironmentVariableKind.Text, "it's -- 'quoted'");
        var after = await SetAsync(Unique("after"), EnvironmentVariableKind.Integer, "-1");
        var since = await SetAsync(Unique("since"), EnvironmentVariableKind.Date, "2026-01-03");
        var flag = await SetAsync(Unique("flag"), EnvironmentVariableKind.Boolean, "true");
        var rate = await SetAsync(Unique("rate"), EnvironmentVariableKind.Decimal, "-0.5");
        var sql =
            $"SELECT order_id, {{env:{label}}} AS label, {{env:{flag}}} AS flagged, amount -{{env:{rate}}} AS raised, " +
            $"order_id + {{env:{after}}} AS before_it " +
            $"FROM {Dialect.Quote(orders.Dataset)} " +
            $"WHERE customer = {{env:{customer}}} AND ordered_on >= {{env:{since}}} AND order_id > {{env:{after}}}";

        var inspection = await Transformations.InspectAsync(sql);
        var transformation = new DataTransformation
        {
            Id = Unique("kinds"),
            InputSql = sql,
            Columns = inspection.Columns,
            MergeKeyColumns = [new("order_id")],
        };
        await Transformations.RegisterAsync(transformation);
        await Refreshes.RefreshAsync(transformation.Id);

        Assert.Equal(
            [SqlDataKind.Int64, SqlDataKind.String, SqlDataKind.Boolean, SqlDataKind.Decimal, SqlDataKind.Int64],
            inspection.Columns.Select(column => column.DataKind));
        var row = Assert.Single(await RowsAsync(TableOf(transformation), "order_id", "label", "flagged", "before_it"));
        Assert.Equal(new object?[] { 3L, "it's -- 'quoted'", true, 2L }, row);
    }

    [Fact]
    public async Task SqlThatNamesAVariableThereIsNoneOfOrWritesATagOtherwiseIsRefused()
    {
        var orders = await CreateOrdersAsync();
        var missing = Unique("missing");

        var unknown = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.InspectAsync($"{SalesSql(orders)} WHERE amount >= {{env:{missing}}}"));
        var notATag = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.InspectAsync($"{SalesSql(orders)} WHERE amount >= {{ENV:{missing}}}"));
        var unregistered = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.RegisterAsync(SalesFrom(orders, missing)));

        Assert.Equal(
            $"The SQL names the environment variable '{missing}', and there is no variable of that name. Variables are " +
            "set under Environment on the Administration page.",
            unknown.Message);
        Assert.StartsWith($"'{{ENV:{missing}}}' is not a tag that can be read. A tag is written {{env:name}}", notATag.Message);
        Assert.Equal(unknown.Message, unregistered.Message);
    }

    [Fact]
    public async Task VariableThatSomethingNamesKeepsItsKindAndIsNotRemoved()
    {
        var orders = await CreateOrdersAsync();
        var minimum = await SetAsync(Unique("minimum"), EnvironmentVariableKind.Decimal, "15");
        var unused = await SetAsync(Unique("unused"), EnvironmentVariableKind.Decimal, "1");
        var sales = SalesFrom(orders, minimum);
        await Transformations.RegisterAsync(sales);

        var uses = await Variables.GetUsesAsync();
        Assert.Equal([new EnvironmentVariableUse(minimum, sales.Id, null)], uses[minimum]);
        Assert.Empty(uses[unused]);

        var kind = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SetAsync(minimum, EnvironmentVariableKind.Text, "fifteen"));
        var removed = await Assert.ThrowsAsync<InvalidOperationException>(() => Variables.RemoveAsync(minimum));
        Assert.Equal(
            $"Environment variable '{minimum}' holds a value of the kind Decimal, and the SQL of transformation " +
            $"'{sales.Id}' names it. It can hold a value of the kind Text once nothing names it.",
            kind.Message);
        Assert.Equal(
            $"Environment variable '{minimum}' is named by the SQL of transformation '{sales.Id}'. It can be removed " +
            "once nothing names it.",
            removed.Message);

        // What it is for is in no view, so that is changed freely. One nothing names is changed and removed freely.
        await Variables.SetAsync(new EnvironmentVariable
        {
            Name = minimum, Kind = EnvironmentVariableKind.Decimal, Value = "15", Description = "The least amount that counts.",
        });
        await SetAsync(unused, EnvironmentVariableKind.Text, "one");
        await Variables.RemoveAsync(unused);

        // Once the SQL no longer names it, it goes.
        await Transformations.ChangeAsync(Changed(sales, SalesSql(orders)));
        Assert.Empty((await Variables.GetUsesAsync())[minimum]);
        await Variables.RemoveAsync(minimum);
        Assert.Null(await Variables.GetAsync(minimum));
    }

    [Fact]
    public async Task ValidationNamesAVariableAndIsCheckedAgainWithTheValueItIsGiven()
    {
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders);
        await Transformations.RegisterAsync(sales);
        await Refreshes.RefreshAsync(sales.Id);
        var most = await SetAsync(Unique("most"), EnvironmentVariableKind.Decimal, "15");
        var subject = DataValidationSubject.Transformation(sales.Id);

        var added = await Validations.AddAsync(new DataValidation
        {
            Subject = subject,
            Name = "No order is larger than the most",
            Sql = $"SELECT order_id FROM {Published(sales)} WHERE amount > {{env:{most}}}",
        });
        var view = DataValidationView.NameOf(added);
        Assert.Contains("15", (await Controller.QueryAsync(new GetViewQuery(view)))!.Definition);
        Assert.Equal(DataValidationOutcome.Failed, (await Validations.CheckAsync(subject, added.Number)).Outcome);
        Assert.Equal([new EnvironmentVariableUse(most, sales.Id, added.Number)], (await Variables.GetUsesAsync())[most]);

        await SetAsync(most, EnvironmentVariableKind.Decimal, "25");

        // The view has the new value, what was found with the old one is gone, and the table is no worse for it.
        Assert.Contains("25", (await Controller.QueryAsync(new GetViewQuery(view)))!.Definition);
        Assert.Null((await Validations.GetAsync(subject, added.Number))!.Check);
        Assert.Empty(await Refreshes.GetEarlierValuesAsync(sales.Id));
        Assert.Equal(DataValidationOutcome.Passed, (await Validations.CheckAsync(subject, added.Number)).Outcome);

        // The procedure that makes the table again makes the view with the value as well.
        var create = (await Controller.QueryAsync(new GetProcedureQuery(DataTransformationInternalDefinition.CreateProcedureOf(sales.Id))))!;
        Assert.Contains("25", create.Definition);
        Assert.DoesNotContain("{env", create.Definition);
    }

    [Fact]
    public async Task IncrementalRefreshLeavesTheRowsOfAnEarlierValueAndAReloadBringsThemAllToTheValue()
    {
        var orders = await CreateOrdersAsync();
        var minimum = await SetAsync(Unique("minimum"), EnvironmentVariableKind.Decimal, "15");
        var after = await SetAsync(Unique("after"), EnvironmentVariableKind.Integer, "0");
        var plain = SalesFrom(orders, minimum);
        var sales = new DataTransformation
        {
            Id = plain.Id,
            InputSql = $"SELECT * FROM ({plain.InputSql}) AS kept {{incremental}}",
            IncrementalFragments = [new("", $"WHERE order_id > {{env:{after}}}")],
            Columns = plain.Columns,
            MergeKeyColumns = plain.MergeKeyColumns,
        };
        await Transformations.RegisterAsync(sales);
        await Refreshes.RefreshAsync(sales.Id);
        Assert.Equal(new[] { 2L }, await OrderIdsAsync(sales));
        Assert.Equal(
            [new EnvironmentVariableUse(after, sales.Id, null), new EnvironmentVariableUse(minimum, sales.Id, null)],
            (await Variables.GetUsesAsync()).Where(of => of.Key == after || of.Key == minimum).SelectMany(of => of)
                .OrderBy(use => use.Variable == after ? 0 : 1));

        // Both views are made again. An incremental refresh adds the rows the incremental query
        // returns now, and what was loaded before stays, so the table still holds rows of the earlier value.
        await SetAsync(minimum, EnvironmentVariableKind.Decimal, "10");
        await SetAsync(after, EnvironmentVariableKind.Integer, "2");
        var incremental = await Refreshes.RefreshAsync(sales.Id);
        Assert.Equal(DataRefreshType.Incremental, incremental.Executions[0].Load);
        Assert.Equal(new[] { 2L }, await OrderIdsAsync(sales));
        Assert.Equal(
            [(after, "0"), (minimum, "15")],
            (await Refreshes.GetEarlierValuesAsync(sales.Id)).Select(earlier => (earlier.Variable, earlier.Value))
                .OrderBy(earlier => earlier.Variable == after ? 0 : 1));

        // A reload leaves the table holding what the full query returns with the values there are now.
        await Refreshes.RefreshAsync(sales.Id, type: DataRefreshType.Reload);
        Assert.Equal(new[] { 1L, 2L }, await OrderIdsAsync(sales));
        Assert.Empty(await Refreshes.GetEarlierValuesAsync(sales.Id));
    }

    [Fact]
    public async Task RemovedTransformationTakesWhatWasSaidOfItsEarlierValuesAlong()
    {
        var orders = await CreateOrdersAsync();
        var minimum = await SetAsync(Unique("minimum"), EnvironmentVariableKind.Decimal, "15");
        var sales = SalesFrom(orders, minimum);
        await Transformations.RegisterAsync(sales);
        await Refreshes.RefreshAsync(sales.Id);
        await SetAsync(minimum, EnvironmentVariableKind.Decimal, "10");
        Assert.Single(await Refreshes.GetEarlierValuesAsync(sales.Id));

        await Transformations.RemoveAsync(sales.Id);

        Assert.Empty(await Refreshes.GetEarlierValuesAsync(sales.Id));
        Assert.Empty((await Variables.GetUsesAsync())[minimum]);
        await Variables.RemoveAsync(minimum);
    }
}
