using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Which of some relations an input may read, asked after by name: the answer a page of a
/// query is given for the relations its populations are mapped to, which is the same as the
/// list of everything an input may read gives, for less asked of the database.
/// </summary>
public abstract class DataTransformationReadableContractTests(SqlEngineFixture engine) : TransformationContractTests(engine)
{
    [Fact]
    public async Task ARelationAskedAfterIsReadableExactlyWhereItIsListed()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var regions = new ReferenceData
        {
            Id = Unique("region"),
            Columns = [Column("customer", SqlDataKind.String, isNullable: false, maxLength: 40), Column("region", SqlDataKind.String, maxLength: 20)],
            KeyColumns = [new("customer")],
        };
        await new ReferenceDataController(Controller).CreateAsync(regions);
        var published = DataTransformationInternalDefinition.OutputTableOf(sales.Id);

        // A dataset, a reference with the table that records its changes, and a transformation, among relations that
        // are none: what stands behind the dataset, a name nothing has in each schema, and a schema nothing is read from.
        SqlObjectName[] asked =
        [
            regions.Table,
            orders.Table,
            orders.Dataset,
            new(regions.Table.Schema, Unique("nothing")),
            published,
            new(orders.Dataset.Schema, Unique("nothing")),
            regions.AuditTable,
            new(published.Schema, Unique("nothing")),
            new("elsewhere", "anything"),
        ];
        var readable = await Transformations.GetReadableAsync(asked);
        var listed = (await Transformations.GetReadableAsync()).Select(each => each.Dependency).ToArray();

        // The ones that are something, in the order they were asked after, each as what the list says it is.
        Assert.Equal(new[] { regions.Table, orders.Dataset, published, regions.AuditTable }.AsEnumerable(), readable.Select(each => each.Relation));
        Assert.Equal(
            new[]
            {
                DataTransformationDependencyKind.Reference, DataTransformationDependencyKind.SourceDataset,
                DataTransformationDependencyKind.Transformation, DataTransformationDependencyKind.Reference,
            }.AsEnumerable(),
            readable.Select(each => each.Kind));
        Assert.Equal(asked.Where(relation => listed.Any(each => each.Relation == relation)), readable.Select(each => each.Relation));
        Assert.All(readable, each => Assert.Contains(each, listed));

        // Everything the list holds is readable when asked after, and nothing is when nothing is asked after.
        var everything = await Transformations.GetReadableAsync([.. listed.Select(each => each.Relation)]);
        var nothing = await Transformations.GetReadableAsync([]);
        Assert.Equal(listed.AsEnumerable(), everything);
        Assert.Empty(nothing);

        // A transformation that is removed is none from then on, though its name is still asked after.
        await Transformations.RemoveAsync(sales.Id);
        var left = await Transformations.GetReadableAsync([regions.Table, published, orders.Dataset]);
        Assert.Equal(new[] { regions.Table, orders.Dataset }.AsEnumerable(), left.Select(each => each.Relation));
    }

    [Fact]
    public async Task OnlyTheKindsOfThingAskedAfterAreLookedUp()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var regions = new ReferenceData
        {
            Id = Unique("region"),
            Columns = [Column("customer", SqlDataKind.String, isNullable: false, maxLength: 40)],
            KeyColumns = [new("customer")],
        };
        await new ReferenceDataController(Controller).CreateAsync(regions);

        async Task<SqlCommandCount> SentForAsync(params SqlObjectName[] relations)
        {
            using var count = SqlCommandCount.Begin();
            await Transformations.GetReadableAsync(relations);
            return count;
        }

        // Whether the two tables that record the transformations and the datasets are there is asked of each, whatever
        // is asked after. A reference is then found in the list of the tables its schema holds.
        var nothing = await SentForAsync();
        var reference = await SentForAsync(regions.Table, regions.AuditTable);
        var all = await SentForAsync(regions.Table, orders.Dataset, DataTransformationInternalDefinition.OutputTableOf(sales.Id));

        Assert.True(nothing.Sent.Count == 2, $"Asking after nothing sent {nothing.Sent.Count} commands:{Environment.NewLine}{nothing.Listed}");
        Assert.True(reference.Sent.Count == 3, $"Asking after two tables of a reference sent {reference.Sent.Count} commands:{Environment.NewLine}{reference.Listed}");

        // A dataset and a transformation are each found in a table of AbcDw's own, which is read once.
        Assert.True(all.Sent.Count > reference.Sent.Count, $"Asking after all three kinds sent {all.Sent.Count} commands:{Environment.NewLine}{all.Listed}");

        // The list of everything an input may read asks far more: it describes every reference in full.
        using var listing = SqlCommandCount.Begin();
        await Transformations.GetReadableAsync();
        Assert.True(listing.Sent.Count > all.Sent.Count, $"Listing everything sent {listing.Sent.Count} commands, and asking after three relations {all.Sent.Count}.");
    }
}
