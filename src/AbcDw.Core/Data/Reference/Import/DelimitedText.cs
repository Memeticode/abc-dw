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
        var line = 1;
        var cell = new StringBuilder();

        bool EndsCell(int at) => text[at] == between || text[at] is '\r' or '\n';

        while (position < text.Length)
        {
            var rowLine = line;
            var cells = new List<string?>();
            var holdsSomething = false;
            var unclosed = false;

            while (true)
            {
                if (quote is { } mark && position < text.Length && text[position] == mark)
                {
                    var openedOn = line;
                    var closed = false;
                    position++;
                    cell.Clear();
                    while (position < text.Length && !closed)
                    {
                        var character = text[position];
                        if (character != mark)
                        {
                            // A carriage return with a line feed after it is one end of a line, counted at the line feed.
                            if (character == '\n'
                                || (character == '\r' && !(position + 1 < text.Length && text[position + 1] == '\n')))
                            {
                                line++;
                            }

                            cell.Append(character);
                            position++;
                        }
                        else if (position + 1 < text.Length && text[position + 1] == mark)
                        {
                            cell.Append(mark);
                            position += 2;
                        }
                        else
                        {
                            closed = true;
                            position++;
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
                    if (position < text.Length && !EndsCell(position))
                    {
                        problems.Add(new DelimitedTextProblem(
                            line,
                            "A cell goes on after its closing quote. A quote inside a cell that is in quotes is written twice."));
                        while (position < text.Length && !EndsCell(position))
                        {
                            position++;
                        }
                    }
                }
                else
                {
                    var start = position;
                    while (position < text.Length && !EndsCell(position))
                    {
                        position++;
                    }

                    var content = text[start..position];
                    cells.Add(content.Length == 0 ? null : content);
                    holdsSomething |= !string.IsNullOrWhiteSpace(content);
                }

                if (position < text.Length && text[position] == between)
                {
                    position++;
                    continue;
                }

                break;
            }

            if (unclosed)
            {
                break;
            }

            // The end of the line, when the text does not end here.
            if (position < text.Length)
            {
                position += text[position] == '\r' && position + 1 < text.Length && text[position + 1] == '\n' ? 2 : 1;
                line++;
            }

            if (!holdsSomething)
            {
                continue;
            }

            if (rows.Count == maxRows)
            {
                hasMoreRows = true;
                break;
            }

            rows.Add(new DelimitedTextRow(rowLine, cells));
        }

        return new DelimitedText(between, rows, problems, hasMoreRows);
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
