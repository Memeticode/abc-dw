using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Sql.Tables;

public sealed class SqlTableCommentTests
{
    private static readonly SqlObjectName Items = new("warehouse", "items");

    private static SqlTable Table(string? comment) => new()
    {
        Name = Items,
        Columns =
        [
            new SqlColumn { Name = new("item_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
            new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String },
        ],
        KeyColumns = [new("item_id")],
        Comment = comment,
    };

    [Fact]
    public void GivingAndTakingAwayTheCommentOfATableAreToldInPlainWords()
    {
        Assert.Equal(
            "Give table warehouse.items the comment \"What is on the shelves.\"",
            SqlCommandDescriptions.Describe(new SetTableCommentCommand(Items, "What is on the shelves.")));
        Assert.Equal(
            "Take the comment of table warehouse.items away",
            SqlCommandDescriptions.Describe(new SetTableCommentCommand(Items, null)));
    }

    [Fact]
    public void ATableIsCreatedWithItsCommentCutShortWhenItIsLong()
    {
        Assert.Equal(
            "Create table warehouse.items with columns item_id, label",
            SqlCommandDescriptions.Describe(new CreateTableCommand(Table(null))));
        Assert.Equal(
            "Create table warehouse.items with columns item_id, label, with the comment \"What is on the shelves.\"",
            SqlCommandDescriptions.Describe(new CreateTableCommand(Table("What is on the shelves."))));
        Assert.Equal(
            $"Create table warehouse.items with columns item_id, label, with the comment \"{new string('x', 57)}...\"",
            SqlCommandDescriptions.Describe(new CreateTableCommand(Table(new string('x', 100)))));
    }
}
