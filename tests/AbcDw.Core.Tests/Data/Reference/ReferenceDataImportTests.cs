using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Reference;

/// <summary>Reading text as an import. What an import does to a reference is in the engines' tests.</summary>
public sealed class ReferenceDataImportTests
{
    private static string?[][] Cells(ReferenceDataImport import) => import.Rows.Select(row => row.Cells.ToArray()).ToArray();

    [Fact]
    public void TheFirstRowOfTheTextNamesTheColumnsAndIsNoRowToBringIn()
    {
        var import = ReferenceDataImport.FromText(
            ReferenceDataImportMode.AddOrChange, "code;label;rank\nNO;Norway;1\n\nSE;Sweden;\n");

        Assert.Equal(ReferenceDataImportMode.AddOrChange, import.Mode);
        Assert.Equal(new[] { "code", "label", "rank" }, import.Columns);
        Assert.Equal(new string?[][] { ["NO", "Norway", "1"], ["SE", "Sweden", null] }, Cells(import));

        // A row keeps the line of the text it was read from.
        Assert.Equal(new[] { 2, 4 }, import.Rows.Select(row => row.Line).ToArray());
        Assert.Equal(';', import.Delimiter);
        Assert.Empty(import.Problems);
        Assert.False(import.HasMoreRows);
    }

    [Fact]
    public void WhenTheColumnsAreSaidEveryRowOfTheTextIsARowToBringIn()
    {
        var import = ReferenceDataImport.FromText(
            ReferenceDataImportMode.Add, "NO,Norway\nSE,Sweden\n", columns: ["code", "label"]);

        Assert.Equal(new[] { "code", "label" }, import.Columns);
        Assert.Equal(new string?[][] { ["NO", "Norway"], ["SE", "Sweden"] }, Cells(import));
        Assert.Equal(new[] { 1, 2 }, import.Rows.Select(row => row.Line).ToArray());
    }

    [Fact]
    public void TheDelimiterAndTheQuoteCanBeSaid()
    {
        var import = ReferenceDataImport.FromText(
            ReferenceDataImportMode.Add, "code|label\nNO|'Norway | Norge'\n", delimiter: '|', quote: '\'');

        Assert.Equal(new string?[][] { ["NO", "Norway | Norge"] }, Cells(import));
        Assert.Equal('|', import.Delimiter);
    }

    [Fact]
    public void RowsThatWereTypedKeepTheirPlacesAndARowWithNothingInItIsNoRow()
    {
        var import = ReferenceDataImport.FromCells(
            ReferenceDataImportMode.Replace,
            ["code", "label"],
            [["NO", "Norway"], [null, null], null, ["SE", null], ["", null], []]);

        Assert.Equal(ReferenceDataImportMode.Replace, import.Mode);
        Assert.Equal(new[] { "code", "label" }, import.Columns);

        // Text of no length is a value, so a row that holds it is a row.
        Assert.Equal(new string?[][] { ["NO", "Norway"], ["SE", null], ["", null] }, Cells(import));
        Assert.Equal(new[] { 1, 4, 5 }, import.Rows.Select(row => row.Line).ToArray());
        Assert.Null(import.Delimiter);
        Assert.Empty(import.Problems);
    }

    [Fact]
    public void WhatIsWrongWithTheTextComesWithTheImport()
    {
        var import = ReferenceDataImport.FromText(ReferenceDataImportMode.Add, "code,label\nNO,\"Norway\nSE,Sweden\n");

        var problem = Assert.Single(import.Problems);
        Assert.Equal(2, problem.Line);
        Assert.Null(problem.Column);
        Assert.Contains("never closed", problem.Message);
    }

    [Fact]
    public void TextThatHoldsNothingNamesNoColumnsAndGivesNoRows()
    {
        var import = ReferenceDataImport.FromText(ReferenceDataImportMode.Add, "\n\n");

        Assert.Empty(import.Columns);
        Assert.Empty(import.Rows);
    }

    [Fact]
    public void TextHoldsAsManyRowsAsAnImportTakesAndSaysWhenItHoldsMore()
    {
        var lines = string.Concat(Enumerable.Range(1, ReferenceDataImport.MaxRows + 1).Select(number => $"{number}\n"));
        var most = lines[..lines.LastIndexOf('\n', lines.Length - 2)];

        var whole = ReferenceDataImport.FromText(ReferenceDataImportMode.Add, "code\n" + most);
        var tooMany = ReferenceDataImport.FromText(ReferenceDataImportMode.Add, "code\n" + lines);
        var unnamed = ReferenceDataImport.FromText(ReferenceDataImportMode.Add, lines, columns: ["code"]);

        Assert.Equal(ReferenceDataImport.MaxRows, whole.Rows.Count);
        Assert.False(whole.HasMoreRows);
        Assert.Equal(ReferenceDataImport.MaxRows, tooMany.Rows.Count);
        Assert.True(tooMany.HasMoreRows);
        Assert.Equal(ReferenceDataImport.MaxRows, unnamed.Rows.Count);
        Assert.True(unnamed.HasMoreRows);
    }
}
