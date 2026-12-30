#nullable enable

using System.Text;

namespace AbcDw;

/// <summary>
/// Text that holds rows of cells, as a CSV file does: a row to a line, and the cells of a row
/// set apart by a delimiter.
/// </summary>
/// <remarks>
/// <para>
/// A cell can be put in quotes. It then holds everything up to its closing quote: the
/// delimiter and the ends of lines too, and the quote itself where that is written twice. A
/// cell that is not in quotes holds the text as it stands, with its spaces, and a quote inside
/// it is a character like any other.
/// </para>
/// <para>
/// A cell with nothing in it holds no value and reads as null. One that is written as two
/// quotes with nothing between them holds text of no length. A line that holds nothing but
/// delimiters and spaces is no row and is passed over.
/// </para>
/// <para>
/// A line ends with a line feed, a carriage return, or the two together. A mark at the start
/// of the text that says how it is encoded is no part of it.
/// </para>
/// </remarks>
public sealed class DelimitedText
{
    /// <summary>The delimiters that are looked for when none is said, in the order that settles a tie.</summary>
    public static IReadOnlyList<char> KnownDelimiters { get; } = [',', ';', '\t', '|'];

    private DelimitedText(
        char delimiter, List<DelimitedTextRow> rows, List<DelimitedTextProblem> problems, bool hasMoreRows)
    {
        Delimiter = delimiter;
        Rows = rows;
        Problems = problems;
        HasMoreRows = hasMoreRows;
    }

    /// <summary>The delimiter the text was read with: the one that was said, or the one that was found.</summary>
    public char Delimiter { get; }

    /// <summary>The rows, in the order the text holds them.</summary>
    public IReadOnlyList<DelimitedTextRow> Rows { get; }

    /// <summary>
    /// What is wrong with the text as it is written, each with the line it is on. Empty when
    /// the text reads without fault. Text with a problem is not to be relied on.
    /// </summary>
    public IReadOnlyList<DelimitedTextProblem> Problems { get; }

    /// <summary>True when the text holds more rows than were asked for, and the others were left unread.</summary>
    public bool HasMoreRows { get; }

    /// <summary>Reads text as rows of cells.</summary>
    /// <param name="text">The text.</param>
    /// <param name="delimiter">
    /// The character between the cells of a row. Null to find it: the one of
    /// <see cref="KnownDelimiters"/> that the first line holds most of, or a comma when it
    /// holds none of them.
    /// </param>
    /// <param name="quote">The character a cell is put in to hold what it otherwise could not, or null when the text uses none.</param>
    /// <param name="maxRows">The most rows to read. Reading stops there, and <see cref="HasMoreRows"/> says whether more were left.</param>
    /// <exception cref="ArgumentException">
    /// The delimiter or the quote is a character that ends a line, or they are the same character.
    /// </exception>
    public static DelimitedText Read(string text, char? delimiter = null, char? quote = '"', int maxRows = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRows, 1);
        if (delimiter is '\r' or '\n' || quote is '\r' or '\n')
        {
            throw new ArgumentException("Neither the delimiter nor the quote can be a character that ends a line.");
        }

        if (delimiter is not null && delimiter == quote)
        {
            throw new ArgumentException("The delimiter and the quote cannot be the same character.");
        }

        var position = text.StartsWith('\uFEFF') ? 1 : 0;
        var between = delimiter ?? FindDelimiter(text, position, quote);
        if (between == quote)
        {
            // A quote that is one of the known delimiters is never found as the delimiter.
            between = KnownDelimiters.First(known => known != quote);
        }

        var rows = new List<DelimitedTextRow>();
        var problems = new List<DelimitedTextProblem>();
        var hasMoreRows = false;
        using var reader = new StringReader(text);
        foreach (var row in ReadRows(reader, between, quote, problems))
        {
            if (rows.Count == maxRows)
            {
                hasMoreRows = true;
                break;
            }

            rows.Add(row);
        }

        return new DelimitedText(between, rows, problems, hasMoreRows);
    }

    /// <summary>
    /// Reads text as rows of cells a row at a time, as the text is read, so that text of any
    /// length is never held as a whole.
    /// </summary>
    /// <param name="text">What the text is read from. It is read as far as the rows are asked for.</param>
    /// <param name="delimiter">The character between the cells of a row.</param>
    /// <param name="quote">The character a cell is put in to hold what it otherwise could not, or null when the text uses none.</param>
    /// <param name="problems">
    /// Takes what is wrong with the text as it is written, each with the line it is on, as it
    /// is found. A row that has a problem is still returned, and text with a problem is not to
    /// be relied on, so whoever reads the rows looks here after each of them and when they have ended.
    /// </param>
    /// <returns>
    /// The rows, in the order the text holds them. They end where the text does, or at a cell
    /// that opens with a quote and is never closed.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The delimiter or the quote is a character that ends a line, or they are the same character.
    /// </exception>
    public static IEnumerable<DelimitedTextRow> ReadRows(
        TextReader text, char delimiter, char? quote, ICollection<DelimitedTextProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(problems);
        if (delimiter is '\r' or '\n' || quote is '\r' or '\n')
        {
            throw new ArgumentException("Neither the delimiter nor the quote can be a character that ends a line.");
        }

        if (delimiter == quote)
        {
            throw new ArgumentException("The delimiter and the quote cannot be the same character.");
        }

        return RowsOf(text, delimiter, quote, problems);
    }

    private static IEnumerable<DelimitedTextRow> RowsOf(
        TextReader text, char between, char? quote, ICollection<DelimitedTextProblem> problems)
    {
        // A mark at the start that says how the text is encoded is no part of it.
        if (text.Peek() == '\uFEFF')
        {
            text.Read();
        }

        var line = 1;
        var cell = new StringBuilder();

        // The end of the text ends a cell as well.
        bool EndsCell(int character) => character == between || character is '\r' or '\n' or -1;

        while (text.Peek() != -1)
        {
            var rowLine = line;
            var cells = new List<string?>();
            var holdsSomething = false;
            var unclosed = false;

            while (true)
            {
                cell.Clear();
                if (quote is { } mark && text.Peek() == mark)
                {
                    var openedOn = line;
                    var closed = false;
                    text.Read();
                    while (text.Peek() != -1 && !closed)
                    {
                        var character = (char)text.Read();
                        if (character != mark)
                        {
                            // A carriage return with a line feed after it is one end of a line, counted at the line feed.
                            if (character == '\n' || (character == '\r' && text.Peek() != '\n'))
                            {
                                line++;
                            }

                            cell.Append(character);
                        }
                        else if (text.Peek() == mark)
                        {
                            cell.Append(mark);
                            text.Read();
                        }
                        else
                        {
                            closed = true;
                        }
                    }

                    if (!closed)
                    {
                        problems.Add(new DelimitedTextProblem(
                            openedOn,
                            "A cell that opens with a quote here is never closed, so the text cannot be read from this line on."));
                        unclosed = true;
                        break;
                    }

                    cells.Add(cell.ToString());
                    holdsSomething = true;
                    if (!EndsCell(text.Peek()))
                    {
                        problems.Add(new DelimitedTextProblem(
                            line,
                            "A cell goes on after its closing quote. A quote inside a cell that is in quotes is written twice."));
                        while (!EndsCell(text.Peek()))
                        {
                            text.Read();
                        }
                    }
                }
                else
                {
                    while (!EndsCell(text.Peek()))
                    {
                        cell.Append((char)text.Read());
                    }

                    var content = cell.ToString();
                    cells.Add(content.Length == 0 ? null : content);
                    holdsSomething |= !string.IsNullOrWhiteSpace(content);
                }

                if (text.Peek() == between)
                {
                    text.Read();
                    continue;
                }

                break;
            }

            if (unclosed)
            {
                yield break;
            }

            // The end of the line, when the text does not end here.
            if (text.Peek() != -1)
            {
                if (text.Read() == '\r' && text.Peek() == '\n')
                {
                    text.Read();
                }

                line++;
            }

            if (holdsSomething)
            {
                yield return new DelimitedTextRow(rowLine, cells);
            }
        }
    }

    /// <summary>
    /// The known delimiter that the first line with anything on it holds most of, outside
    /// quotes, or a comma when it holds none.
    /// </summary>
    private static char FindDelimiter(string text, int start, char? quote)
    {
        var counts = new int[KnownDelimiters.Count];
        var inQuotes = false;
        var holdsSomething = false;
        for (var position = start; position < text.Length; position++)
        {
            var character = text[position];
            if (character == quote)
            {
                // A quote written twice inside a cell closes it and opens it again, which comes to the same.
                inQuotes = !inQuotes;
                holdsSomething = true;
            }
            else if (!inQuotes)
            {
                if (character is '\r' or '\n')
                {
                    if (holdsSomething)
                    {
                        break;
                    }

                    continue;
                }

                holdsSomething |= !char.IsWhiteSpace(character);
                for (var known = 0; known < counts.Length; known++)
                {
                    if (KnownDelimiters[known] == character)
                    {
                        counts[known]++;
                    }
                }
            }
        }

        var most = 0;
        for (var known = 1; known < counts.Length; known++)
        {
            if (counts[known] > counts[most])
            {
                most = known;
            }
        }

        return KnownDelimiters[most];
    }
}

/// <summary>One row of delimited text.</summary>
/// <param name="Line">The line of the text the row starts on, counted from 1.</param>
/// <param name="Cells">The cells of the row, in order. A cell that holds no value is null.</param>
public sealed record DelimitedTextRow(int Line, IReadOnlyList<string?> Cells);

/// <summary>Something that is wrong with delimited text as it is written.</summary>
/// <param name="Line">The line of the text it is on, counted from 1.</param>
/// <param name="Message">What is wrong, as a sentence.</param>
public sealed record DelimitedTextProblem(int Line, string Message);
