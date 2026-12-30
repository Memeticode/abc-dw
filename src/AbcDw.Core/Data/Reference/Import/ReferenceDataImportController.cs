#nullable enable

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AbcDw;

/// <summary>
/// Brings many rows into a reference in one go, and says beforehand what that would do.
/// </summary>
/// <remarks>
/// <para>
/// An import is made as one unit. Either every row given is brought in or, when something is
/// wrong with any of them, none is, and the reference is left as it was. What is wrong is said
/// for each row it is wrong with, up to <see cref="ReferenceDataImportResult.MaxProblems"/>
/// problems, so that the rows can be put right in one go.
/// </para>
/// <para>
/// A row that the reference already holds with the same values is left alone, and nothing is
/// recorded for it in the audit table. Two values of text are the same when they are the same
/// character for character: a change that is only in capitals, or in the spaces at the end, is
/// a change. Whether two keys are the same is for the database to say, as it is for the
/// table's key. A row whose key the database takes for one the reference holds, though it is
/// written differently there, is not brought in: the import says so.
/// </para>
/// <para>
/// <see cref="CheckAsync"/> reads and changes nothing. What it says is what the import would
/// do to the reference as it was when it looked. It does not find what only the database can
/// refuse, such as removing a row that a foreign key refers to. That is found when the import
/// is made, and then nothing is brought in.
/// </para>
/// <para>
/// The <see cref="SqlContext"/> given with an import is what the audit table records for each
/// row the import adds, changes, or removes, as who made the change and why.
/// </para>
/// </remarks>
public sealed class ReferenceDataImportController(ISqlDbController sql)
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Works out what an import would do, without doing it.</summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="import">The rows to bring in and what to do about the ones the reference already holds.</param>
    /// <param name="context">Who is asking and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>How many rows would be added, changed, left alone, and removed, or what keeps the import from being made.</returns>
    /// <exception cref="InvalidOperationException">The reference does not exist.</exception>
    public async Task<ReferenceDataImportResult> CheckAsync(
        string id, ReferenceDataImport import, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var reference = await RequireAsync(id, context, cancellationToken);
        var plan = await PlanAsync(reference, import, batch: null, context, cancellationToken);
        return plan.ToResult(imported: false);
    }

    /// <summary>Brings the rows of an import into a reference, all of them or none.</summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="import">The rows to bring in and what to do about the ones the reference already holds.</param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the import, which then brings in nothing.</param>
    /// <returns>
    /// What the import did. When something keeps it from being made, the answer says what, and
    /// that nothing was imported.
    /// </returns>
    /// <exception cref="InvalidOperationException">The reference does not exist.</exception>
    public async Task<ReferenceDataImportResult> ImportAsync(
        string id, ReferenceDataImport import, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var reference = await RequireAsync(id, context, cancellationToken);

        // The rows are read and written in one unit of work, so what is written is what was planned.
        await using var batch = await sql.BeginBatchAsync(context, cancellationToken: cancellationToken);
        var plan = await PlanAsync(reference, import, batch, context, cancellationToken);
        if (plan.Problems.Count > 0)
        {
            return plan.ToResult(imported: false);
        }

        try
        {
            foreach (var command in plan.Commands)
            {
                await batch.ExecuteAsync(command, cancellationToken);
            }

            await batch.CommitAsync(cancellationToken);
        }
        catch (SqlConstraintException refused)
        {
            // The batch has been undone. Why the database refused is a problem like the others.
            plan.Add(null, null, reference.InWords(refused).Message);
            return plan.ToResult(imported: false);
        }

        return plan.ToResult(imported: true);
    }

    private async Task<ReferenceData> RequireAsync(string id, SqlContext? context, CancellationToken cancellationToken) =>
        await new ReferenceDataController(sql).GetAsync(id, context, cancellationToken)
        ?? throw new InvalidOperationException($"Reference '{id}' does not exist.");

    /// <summary>Reads through the batch when there is one, so that it sees what the batch sees.</summary>
    private Task<TResult> ReadAsync<TResult>(
        ISqlQuery<TResult> query, ISqlBatch? batch, SqlContext? context, CancellationToken cancellationToken) =>
        batch is null ? sql.QueryAsync(query, context, cancellationToken) : batch.QueryAsync(query, cancellationToken);

    // Planning

    /// <summary>What an import comes to: what is wrong with it, or the commands that make it and what they do.</summary>
    private sealed class Plan(int rows)
    {
        public List<ReferenceDataImportProblem> Problems { get; } = [];

        public bool HasMoreProblems { get; private set; }

        public int Added { get; set; }

        public int Changed { get; set; }

        public int Unchanged { get; set; }

        public int Removed { get; set; }

        /// <summary>The commands that make the import, in order. Run only when there is no problem.</summary>
        public List<ISqlCommand> Commands { get; } = [];

        /// <summary>True when as many problems are listed as a result holds, and looking for more is of no use.</summary>
        public bool IsFull => Problems.Count >= ReferenceDataImportResult.MaxProblems;

        public void Add(int? line, string? column, string message)
        {
            if (IsFull)
            {
                HasMoreProblems = true;
                return;
            }

            Problems.Add(new ReferenceDataImportProblem(line, column, message));
        }

        /// <summary>Says that rows were left unlooked at because the list of problems is full.</summary>
        public void LeaveRest() => HasMoreProblems = true;

        public ReferenceDataImportResult ToResult(bool imported)
        {
            var canBeMade = Problems.Count == 0;
            return new ReferenceDataImportResult
            {
                Imported = imported,
                Rows = rows,
                Added = canBeMade ? Added : 0,
                Changed = canBeMade ? Changed : 0,
                Unchanged = canBeMade ? Unchanged : 0,
                Removed = canBeMade ? Removed : 0,
                Problems = Problems,
                HasMoreProblems = HasMoreProblems,
            };
        }
    }

    /// <summary>A row of an import as it was given and as the values its cells stand for.</summary>
    private sealed record ReadRow(int Line, IReadOnlyList<string?> Cells, IReadOnlyList<object?> Values);

    private async Task<Plan> PlanAsync(
        ReferenceData reference,
        ReferenceDataImport import,
        ISqlBatch? batch,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var plan = new Plan(import.Rows.Count);
        foreach (var problem in import.Problems)
        {
            plan.Add(problem.Line, problem.Column, problem.Message);
        }

        if (import.HasMoreRows || import.Rows.Count > ReferenceDataImport.MaxRows)
        {
            var most = ReferenceDataImport.MaxRows.ToString("N0", Invariant);
            plan.Add(null, null, $"More than {most} rows were given. One import takes at most {most} rows.");
            return plan;
        }

        var columns = ResolveColumns(reference, import, plan);
        if (import.Rows.Count == 0)
        {
            plan.Add(null, null, "No rows were given.");
        }

        if (columns is null || import.Rows.Count == 0)
        {
            return plan;
        }

        // Where each key column is among the columns named. A key column that is not named is an
        // identity column, and then no row given can be matched with a row the reference holds.
        var keyAt = reference.KeyColumns.Select(key => columns.FindIndex(column => column.Name == key)).ToArray();
        var isMatched = keyAt.All(at => at >= 0);

        var rows = ReadRows(import, columns, plan);
        var lineOf = new Dictionary<string, int>(StringComparer.Ordinal);
        if (isMatched)
        {
            foreach (var row in rows)
            {
                var key = KeyText(row.Values, keyAt);
                if (!lineOf.TryAdd(key, row.Line))
                {
                    // A row of a file is on a line of it. A row that was typed has a place among the rows.
                    var first = lineOf[key].ToString(Invariant);
                    plan.Add(
                        row.Line,
                        null,
                        $"The row has the same key as {(import.Delimiter is null ? $"row {first}" : $"the row on line {first}")}: " +
                        $"{DescribeKey(reference, row.Cells, keyAt)}.");
                }
            }
        }

        if (plan.Problems.Count > 0)
        {
            return plan;
        }

        // The rows the reference holds under the keys given, with the columns named, by key.
        var names = columns.Select(column => column.Name).ToArray();
        var held = new Dictionary<string, IReadOnlyList<object?>>(StringComparer.Ordinal);
        if (isMatched)
        {
            foreach (var chunk in rows.Chunk(GetRowsByKeyQuery.MaxKeys))
            {
                var keys = chunk
                    .Select(row => (IReadOnlyList<object?>)keyAt.Select(at => row.Values[at]).ToArray())
                    .ToArray();
                var found = await ReadAsync(
                    new GetRowsByKeyQuery(reference.Table, keys) { Columns = names }, batch, context, cancellationToken);
                foreach (var row in found.Rows)
                {
                    held[KeyText(row, keyAt)] = row;
                }
            }

            foreach (var (key, row) in held)
            {
                if (!lineOf.ContainsKey(key))
                {
                    var written = string.Join(
                        ", ", keyAt.Select((at, index) => $"{reference.KeyColumns[index].Name} = {ValueText(row[at])}"));
                    plan.Add(
                        null,
                        null,
                        $"The reference holds a row with {written}, which the database takes for the same key as " +
                        "that of a row given, though it is written differently there. Write the key as the reference holds it.");
                }
            }
        }

        var toWrite = new List<IReadOnlyList<object?>>();
        foreach (var row in rows)
        {
            if (!isMatched || !held.TryGetValue(KeyText(row.Values, keyAt), out var there))
            {
                plan.Added++;
                toWrite.Add(row.Values);
            }
            else if (import.Mode == ReferenceDataImportMode.Add)
            {
                plan.Add(row.Line, null, $"A row with {DescribeKey(reference, row.Cells, keyAt)} is already there.");
            }
            else if (IsSame(row.Values, there, columns, keyAt))
            {
                plan.Unchanged++;
            }
            else
            {
                plan.Changed++;
                toWrite.Add(row.Values);
            }
        }

        if (plan.Problems.Count > 0)
        {
            return plan;
        }

        if (import.Mode == ReferenceDataImportMode.Replace)
        {
            var inKeyOrder = Enumerable.Range(0, reference.KeyColumns.Count).ToArray();
            var toRemove = new List<IReadOnlyList<object?>>();
            for (var offset = 0; ; offset += GetRowsQuery.MaxLimit)
            {
                var page = await ReadAsync(
                    new GetRowsQuery(reference.Table, GetRowsQuery.MaxLimit, offset) { Columns = reference.KeyColumns },
                    batch,
                    context,
                    cancellationToken);
                toRemove.AddRange(page.Rows.Where(key => !lineOf.ContainsKey(KeyText(key, inKeyOrder))));
                if (page.Rows.Count < GetRowsQuery.MaxLimit)
                {
                    break;
                }
            }

            plan.Removed = toRemove.Count;
            foreach (var chunk in toRemove.Chunk(GetRowsByKeyQuery.MaxKeys))
            {
                plan.Commands.Add(new DeleteRowsByKeyCommand(reference.Table, chunk));
            }
        }

        foreach (var chunk in toWrite.Chunk(InsertRowsCommand.MaxRows))
        {
            // A row that is to be changed is there, so adding it or changing it changes it.
            plan.Commands.Add(import.Mode == ReferenceDataImportMode.Add
                ? new InsertRowsCommand(reference.Table, names, chunk)
                : new UpsertRowsCommand(reference.Table, names, chunk));
        }

        return plan;
    }

    /// <summary>
    /// Finds the columns of the reference that the import names, in the order it names them.
    /// Null, with the reasons added to the plan, when the columns named cannot be used.
    /// </summary>
    private static List<SqlColumn>? ResolveColumns(ReferenceData reference, ReferenceDataImport import, Plan plan)
    {
        var label = $"Reference '{reference.Id}'";
        if (import.Columns.Count == 0)
        {
            plan.Add(null, null, "No columns were named.");
            return null;
        }

        var columns = new List<SqlColumn>(import.Columns.Count);
        var canBeUsed = true;
        for (var place = 0; place < import.Columns.Count; place++)
        {
            var name = (import.Columns[place] ?? "").Trim();
            if (name.Length == 0)
            {
                plan.Add(null, null, $"The column in place {(place + 1).ToString(Invariant)} has no name.");
                canBeUsed = false;
                continue;
            }

            var column = reference.Columns.FirstOrDefault(each => each.Name.Name == name);
            if (column is null
                && reference.Columns
                    .Where(each => string.Equals(each.Name.Name, name, StringComparison.OrdinalIgnoreCase))
                    .ToList() is [var onlyOneSoClose])
            {
                column = onlyOneSoClose;
            }

            if (column is null)
            {
                plan.Add(null, name, $"{label} has no column named '{name}'.");
                canBeUsed = false;
            }
            else if (columns.Contains(column))
            {
                plan.Add(null, column.Name.Name, $"Column '{column.Name.Name}' is named more than once.");
                canBeUsed = false;
            }
            else if (column.IsIdentity)
            {
                plan.Add(
                    null,
                    column.Name.Name,
                    $"Column '{column.Name.Name}' is an identity column, which the database fills in, so no values can be given for it.");
                canBeUsed = false;
            }
            else
            {
                columns.Add(column);
            }
        }

        if (!canBeUsed)
        {
            return null;
        }

        var identityKey = reference.Columns
            .FirstOrDefault(column => column.IsIdentity && reference.KeyColumns.Contains(column.Name));
        if (identityKey is not null && import.Mode != ReferenceDataImportMode.Add)
        {
            plan.Add(
                null,
                identityKey.Name.Name,
                $"Rows of {label} can only be added, because its key column '{identityKey.Name.Name}' is an identity " +
                "column: the database fills it in, so a row given cannot be matched with the row it would change.");
            canBeUsed = false;
        }

        var missing = reference.Columns
            .Where(column => !column.IsNullable && !column.IsIdentity && !columns.Contains(column))
            .Select(column => column.Name.Name)
            .ToList();
        if (missing.Count > 0)
        {
            plan.Add(
                null,
                null,
                $"The rows need a value for every column that does not allow null: {string.Join(", ", missing)}.");
            canBeUsed = false;
        }

        return canBeUsed ? columns : null;
    }

    /// <summary>
    /// Reads the cells of every row as values of their columns, and adds what cannot be read to
    /// the plan. Only the rows that read without fault are returned.
    /// </summary>
    private static List<ReadRow> ReadRows(ReferenceDataImport import, List<SqlColumn> columns, Plan plan)
    {
        var rows = new List<ReadRow>(import.Rows.Count);
        foreach (var row in import.Rows)
        {
            if (plan.IsFull)
            {
                plan.LeaveRest();
                break;
            }

            var cells = row.Cells ?? [];
            if (cells.Count != columns.Count)
            {
                plan.Add(
                    row.Line,
                    null,
                    $"The row has {Count(cells.Count, "cell")}, but {Count(columns.Count, "column")} " +
                    $"{(columns.Count == 1 ? "is" : "are")} named.");
                continue;
            }

            var values = new object?[columns.Count];
            var isRead = true;
            for (var at = 0; at < columns.Count; at++)
            {
                try
                {
                    values[at] = ReadCell(cells[at], columns[at]);
                }
                catch (ArgumentException unreadable)
                {
                    plan.Add(row.Line, columns[at].Name.Name, unreadable.Message);
                    isRead = false;
                }
            }

            if (isRead)
            {
                rows.Add(new ReadRow(row.Line, cells, values));
            }
        }

        return rows;
    }

    /// <summary>The value a cell stands for, as its column stores it.</summary>
    /// <exception cref="ArgumentException">The cell does not hold a value the column can store.</exception>
    internal static object? ReadCell(string? cell, SqlColumn column)
    {
        var holdsText = column.DataKind is SqlDataKind.String or SqlDataKind.JSON;
        var value = cell is null || (!holdsText && string.IsNullOrWhiteSpace(cell))
            ? null
            : SqlValueText.Read(cell, column);
        return SqlRowRules.CheckValue(value, column);
    }

    private static string Count(int count, string noun) =>
        count == 1 ? $"1 {noun}" : $"{count.ToString(Invariant)} {noun}s";

    // Telling rows apart and alike

    /// <summary>The key of a row as its cells give it, in words, such as <c>code = NO</c>.</summary>
    private static string DescribeKey(ReferenceData reference, IReadOnlyList<string?> cells, int[] keyAt) =>
        string.Join(", ", keyAt.Select((at, index) => $"{reference.KeyColumns[index].Name} = {cells[at]?.Trim()}"));

    /// <summary>What stands between the values of a key in its text: a character no value is written with.</summary>
    private const char BetweenKeyValues = '\u001f';

    /// <summary>Text that is the same for two keys exactly when their values are the same.</summary>
    private static string KeyText(IReadOnlyList<object?> values, int[] keyAt) =>
        string.Join(BetweenKeyValues, keyAt.Select(at => KeyPart(values[at])));

    private static string KeyPart(object? value) => value switch
    {
        null => "",
        string text => text,
        // Written without zeros that carry no value, so 1.50 and 1.5 are one key.
        decimal number => number.ToString("0.############################", Invariant),
        DateTime moment => moment.Ticks.ToString(Invariant),
        DateTimeOffset instant => instant.UtcTicks.ToString(Invariant),
        TimeOnly time => time.Ticks.ToString(Invariant),
        DateOnly date => date.DayNumber.ToString(Invariant),
        byte[] bytes => Convert.ToHexString(bytes),
        IFormattable formattable => formattable.ToString(null, Invariant),
        _ => value.ToString() ?? "",
    };

    /// <summary>A value of a key as a message writes it.</summary>
    private static string ValueText(object? value) => value switch
    {
        null => "null",
        DateOnly date => date.ToString("yyyy-MM-dd", Invariant),
        DateTime moment => moment.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", Invariant),
        DateTimeOffset instant => instant.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", Invariant),
        byte[] bytes => Convert.ToBase64String(bytes),
        IFormattable formattable => formattable.ToString(null, Invariant),
        _ => value.ToString() ?? "",
    };

    /// <summary>
    /// Whether a row given holds the same values as the row the reference holds under its key,
    /// in the columns named. The key columns are not looked at: the database has said they are the same.
    /// </summary>
    private static bool IsSame(
        IReadOnlyList<object?> given, IReadOnlyList<object?> held, List<SqlColumn> columns, int[] keyAt)
    {
        for (var at = 0; at < columns.Count; at++)
        {
            if (Array.IndexOf(keyAt, at) < 0 && !IsSameValue(given[at], held[at], columns[at].DataKind))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSameValue(object? given, object? held, SqlDataKind kind)
    {
        if (given is null || held is null)
        {
            return given is null && held is null;
        }

        return kind switch
        {
            SqlDataKind.String => string.Equals((string)given, (string)held, StringComparison.Ordinal),
            SqlDataKind.Binary => ((byte[])given).AsSpan().SequenceEqual((byte[])held),
            SqlDataKind.JSON => IsSameJson((string)given, (string)held),
            _ => given.Equals(held),
        };
    }

    /// <summary>
    /// Whether two JSON texts say the same. A database can keep JSON in a form of its own and
    /// write it back with other spacing and its names in another order, which is no change.
    /// </summary>
    private static bool IsSameJson(string given, string held)
    {
        try
        {
            return JsonNode.DeepEquals(JsonNode.Parse(given), JsonNode.Parse(held));
        }
        catch (JsonException)
        {
            return string.Equals(given, held, StringComparison.Ordinal);
        }
    }
}
