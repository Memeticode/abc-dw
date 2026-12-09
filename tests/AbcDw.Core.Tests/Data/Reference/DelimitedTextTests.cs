using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Reference;

public sealed class DelimitedTextTests
{
    private static string?[][] Cells(DelimitedText text) => text.Rows.Select(row => row.Cells.ToArray()).ToArray();

    private static int[] Lines(DelimitedText text) => text.Rows.Select(row => row.Line).ToArray();

    [Fact]
    public void RowsAreReadLineByLineAndCellByCell()
    {
        var text = DelimitedText.Read("code,label\nNO,Norway\nSE,Sweden\n");

        Assert.Equal(
            new string?[][] { ["code", "label"], ["NO", "Norway"], ["SE", "Sweden"] },
            Cells(text));
        Assert.Equal(new[] { 1, 2, 3 }, Lines(text));
        Assert.Equal(',', text.Delimiter);
        Assert.Empty(text.Problems);
        Assert.False(text.HasMoreRows);
    }

    [Fact]
    public void ALineEndsWithALineFeedACarriageReturnOrBoth()
    {
        var text = DelimitedText.Read("a,b\r\nc,d\re,f\ng,h");

        Assert.Equal(new string?[][] { ["a", "b"], ["c", "d"], ["e", "f"], ["g", "h"] }, Cells(text));
        Assert.Equal(new[] { 1, 2, 3, 4 }, Lines(text));
    }

    [Fact]
    public void ACellInQuotesHoldsTheDelimiterTheEndsOfLinesAndTheQuoteWrittenTwice()
    {
        var text = DelimitedText.Read(
            "id,note\n1,\"a, b\"\n2,\"line one\r\nline two\"\n3,\"say \"\"hi\"\"\"\n4,plain\n");

        Assert.Equal(
            new string?[][]
            {
                ["id", "note"], ["1", "a, b"], ["2", "line one\r\nline two"], ["3", "say \"hi\""], ["4", "plain"],
            },
            Cells(text));

        // A row is on the line it starts on, and a line inside a cell counts like any other.
        Assert.Equal(new[] { 1, 2, 3, 5, 6 }, Lines(text));
        Assert.Empty(text.Problems);
    }

    [Fact]
    public void ACellWithNothingInItHoldsNoValueAndTwoQuotesHoldTextOfNoLength()
    {
        var text = DelimitedText.Read("a,,\"\",\n");

        Assert.Equal(new string?[][] { ["a", null, "", null] }, Cells(text));
    }

    [Fact]
    public void ALineThatHoldsNothingButDelimitersAndSpacesIsNoRow()
    {
        var text = DelimitedText.Read("a,b\n\n , \n,,\n\nc,d\n\n");

        Assert.Equal(new string?[][] { ["a", "b"], ["c", "d"] }, Cells(text));
        Assert.Equal(new[] { 1, 6 }, Lines(text));
    }

    [Fact]
    public void TheSpacesOfACellAreKeptAndAQuoteInsideItIsACharacter()
    {
        var text = DelimitedText.Read(" a , 5\" nail \n");

        Assert.Equal(new string?[][] { [" a ", " 5\" nail "] }, Cells(text));
        Assert.Empty(text.Problems);
    }

    [Theory]
    [InlineData("a;b;c\n1;2;3\n", ';')]
    [InlineData("a\tb\n1\t2\n", '\t')]
    [InlineData("a|b\n", '|')]
    [InlineData("a,b;c,d\n", ',')]
    [InlineData("\n\na;b\n1,2,3,4\n", ';')]
    [InlineData("\"a;b;c\",d\n", ',')]
    [InlineData("a;b,c\n", ',')]
    [InlineData("abc\n", ',')]
    [InlineData("", ',')]
    public void TheDelimiterIsTheKnownOneTheFirstLineHoldsMostOf(string content, char expected)
    {
        Assert.Equal(expected, DelimitedText.Read(content).Delimiter);
    }

    [Fact]
    public void ADelimiterThatIsSaidIsTheOneThatIsUsed()
    {
        var text = DelimitedText.Read("a;b,c\n", delimiter: ',');

        Assert.Equal(new string?[][] { ["a;b", "c"] }, Cells(text));
        Assert.Equal(',', text.Delimiter);
    }

    [Fact]
    public void AnotherQuoteCanBeSaidOrNone()
    {
        Assert.Equal(new string?[][] { ["a,b", "it's"] }, Cells(DelimitedText.Read("'a,b','it''s'\n", quote: '\'')));
        Assert.Equal(new string?[][] { ["\"a", "b\"", "c"] }, Cells(DelimitedText.Read("\"a,b\",c\n", quote: null)));
    }

    [Fact]
    public void AMarkAtTheStartThatSaysHowTheTextIsEncodedIsNoPartOfIt()
    {
        var text = DelimitedText.Read("\uFEFFcode;label\nNO;Norway\n");

        Assert.Equal(new string?[][] { ["code", "label"], ["NO", "Norway"] }, Cells(text));
        Assert.Equal(';', text.Delimiter);
    }

    [Fact]
    public void ADelimiterAtTheEndOfALineMakesOneMoreCellAndTextNeedNotEndWithALineEnd()
    {
        Assert.Equal(new string?[][] { ["a", "b", null] }, Cells(DelimitedText.Read("a,b,")));
        Assert.Equal(new string?[][] { ["a"], ["b"] }, Cells(DelimitedText.Read("a\nb")));
    }

    [Fact]
    public void ACellThatIsNeverClosedIsAProblemOnTheLineItOpensOnAndEndsTheReading()
    {
        var text = DelimitedText.Read("a,b\n1,\"open\n2,x\n3,y\n");

        Assert.Equal(new string?[][] { ["a", "b"] }, Cells(text));
        var problem = Assert.Single(text.Problems);
        Assert.Equal(2, problem.Line);
        Assert.Contains("never closed", problem.Message);
    }

    [Fact]
    public void TextAfterAClosingQuoteIsAProblemAndTheRowsAfterItAreStillRead()
    {
        var text = DelimitedText.Read("a,b\n\"x\"y,2\n3,4\n");

        Assert.Equal(new string?[][] { ["a", "b"], ["x", "2"], ["3", "4"] }, Cells(text));
        var problem = Assert.Single(text.Problems);
        Assert.Equal(2, problem.Line);
        Assert.Contains("after its closing quote", problem.Message);
    }

    [Fact]
    public void ReadingStopsAtTheMostRowsAskedForAndSaysWhetherMoreWereLeft()
    {
        var cut = DelimitedText.Read("a\nb\nc\n", maxRows: 2);
        var whole = DelimitedText.Read("a\nb\n\n ,\n", delimiter: ',', maxRows: 2);

        Assert.Equal(new string?[][] { ["a"], ["b"] }, Cells(cut));
        Assert.True(cut.HasMoreRows);
        Assert.Equal(new string?[][] { ["a"], ["b"] }, Cells(whole));
        Assert.False(whole.HasMoreRows);
    }

    [Fact]
    public void TheDelimiterAndTheQuoteAreNeitherTheSameNorTheEndOfALine()
    {
        Assert.Throws<ArgumentException>(() => DelimitedText.Read("a", delimiter: '"'));
        Assert.Throws<ArgumentException>(() => DelimitedText.Read("a", delimiter: '\n'));
        Assert.Throws<ArgumentException>(() => DelimitedText.Read("a", quote: '\r'));
        Assert.Throws<ArgumentOutOfRangeException>(() => DelimitedText.Read("a", maxRows: 0));
    }

    [Fact]
    public void AQuoteThatIsAKnownDelimiterIsNotFoundAsTheDelimiter()
    {
        // Every semicolon here opens or closes a cell, so the cells are set apart by something else.
        var text = DelimitedText.Read(";a;,;b;\n", quote: ';');

        Assert.Equal(',', text.Delimiter);
        Assert.Equal(new string?[][] { ["a", "b"] }, Cells(text));

        // With none of the known ones in the text, the first that is not the quote is taken.
        var commas = DelimitedText.Read(",a b,\n", quote: ',');
        Assert.Equal(';', commas.Delimiter);
        Assert.Equal(new string?[][] { ["a b"] }, Cells(commas));
    }
}
