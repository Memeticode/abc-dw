namespace AbcDw;

/// <summary>
/// Reads, sets, and removes the deployment's <see cref="EnvironmentVariable"/>s.
/// </summary>
/// <remarks>
/// <para>
/// The variables are kept in the deployment's database, every change to each with who made it,
/// when, and why, in a table that setting the database up creates. Until then there is nothing
/// to read them from, and none can be set.
/// </para>
/// <para>
/// A change is one <see cref="BatchCommand"/>, which the <c>Plan</c> methods return without
/// running it, for use with <see cref="PreviewBatchQuery"/>.
/// </para>
/// <para>
/// The SQL of a transformation or a validation names a variable with a tag, as
/// <see cref="EnvironmentValues"/> describes, and the view that is made of the SQL holds the
/// value the variable had then. So giving a variable another value makes those views again, in
/// the same batch: either the variable and everything that names it have the new value, or
/// nothing has changed. The table of a transformation is left as it is, and is recorded as
/// holding rows of the earlier value until it is loaded whole. A variable that something names
/// keeps its kind and cannot be removed.
/// </para>
/// </remarks>
public sealed class EnvironmentVariableController(ISqlDbController sql)
{
    /// <summary>
    /// The variables there are now, in order of their names. Empty for a deployment that has
    /// been given none.
    /// </summary>
    /// <remarks>
    /// The order is worked out here and not by the database, because the engines do not agree
    /// on where an underscore or a digit comes among letters.
    /// </remarks>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the variables is missing.</exception>
    public async Task<IReadOnlyList<EnvironmentVariableChange>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default) =>
        (await ReadAsync([], context, cancellationToken))
        .GroupBy(change => change.Name, StringComparer.Ordinal)
        .Select(changes => changes.MaxBy(change => change.Revision)!)
        .Where(latest => latest.Variable is not null)
        .OrderBy(latest => latest.Name, StringComparer.Ordinal)
        .ToArray();

    /// <summary>
    /// Reads a variable as it is now, with the change that made it so, or null when there is
    /// none of that name.
    /// </summary>
    /// <exception cref="ArgumentException">The name is not one a variable can have.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the variables is missing.</exception>
    public async Task<EnvironmentVariableChange?> GetAsync(
        string name, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        EnvironmentVariable.CheckName(name);
        var latest = (await ReadAsync(DeploymentRegistry.VariableIs(name), context, cancellationToken))
            .MaxBy(change => change.Revision);
        return latest?.Variable is null ? null : latest;
    }

    /// <summary>
    /// Every change to every variable, the latest first: what each was given each time, and
    /// that it was removed when it was. Changes made at the same moment come in order of their
    /// variables, and then the later change first.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the variables is missing.</exception>
    public async Task<IReadOnlyList<EnvironmentVariableChange>> GetChangesAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default) =>
        (await ReadAsync([], context, cancellationToken))
        .OrderByDescending(change => change.ChangedAt)
        .ThenBy(change => change.Name, StringComparer.Ordinal)
        .ThenByDescending(change => change.Revision)
        .ToArray();

    /// <summary>
    /// What names each variable in its SQL, by the variable's name: transformations and their
    /// validations. A variable nothing names has nothing in the answer.
    /// </summary>
    public async Task<ILookup<string, EnvironmentVariableUse>> GetUsesAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var uses = new List<EnvironmentVariableUse>();
        try
        {
            uses.AddRange(await new DataTransformationController(sql).FindVariableUsesAsync(context, cancellationToken));
        }
        catch (DatabaseNotSetUpException)
        {
            // A database that has no transformations to keep has no SQL that names a variable.
        }

        // A data source of files names a variable in its directory or in a folder, and is told once whichever it is.
        foreach (var (sourceId, path) in await FileSourceRegistry.PathsWithVariablesAsync(sql, context, cancellationToken))
        {
            foreach (var name in NamesIn(path))
            {
                if (!uses.Any(use => use.Variable == name && use.DataSourceId == sourceId))
                {
                    uses.Add(new EnvironmentVariableUse(name, null, null) { DataSourceId = sourceId });
                }
            }
        }

        return uses.ToLookup(use => use.Variable);
    }

    /// <summary>The variables a path names. None for one whose tags cannot be read, which nothing resolves either.</summary>
    private static IReadOnlyList<string> NamesIn(string path)
    {
        try
        {
            return EnvironmentValues.NamesIn(path);
        }
        catch (ArgumentException)
        {
            return [];
        }
    }

    /// <summary>What names a variable, in words: the SQL of transformations and validations, and the directories of data sources.</summary>
    private static string Named(IReadOnlyList<EnvironmentVariableUse> uses)
    {
        var sql = uses.Where(use => use.DataSourceId is null).ToArray();
        var sources = uses.Where(use => use.DataSourceId is not null).ToArray();
        return string.Join(
            " and ",
            new[] { sql.Length == 0 ? null : $"the SQL of {Listed(sql)}", sources.Length == 0 ? null : Listed(sources) }.OfType<string>());
    }

    /// <summary>
    /// Sets a variable: makes one of its name when there is none, and otherwise gives the one
    /// there is the kind, the value, and the description given, in place of what it had. Each
    /// time is kept as a change. Setting a variable to what it is already does nothing, and is
    /// no change. A variable that is given another value has the views of what names it made
    /// again with that value, in the same batch.
    /// </summary>
    /// <param name="variable">
    /// The variable as it is to be, all of it: a description that is left out is taken away.
    /// Its value is kept as <see cref="EnvironmentVariable.Written"/> writes it.
    /// </param>
    /// <param name="context">Who is setting it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">The variable breaks a rule that <see cref="EnvironmentVariable.Check"/> checks.</exception>
    /// <exception cref="InvalidOperationException">The variable is to hold another kind of value, and something names it.</exception>
    /// <exception cref="DatabaseNotSetUpException">
    /// The table that keeps the variables is missing, or a table that was loaded names the
    /// variable and the database was set up before it kept which tables hold rows of an earlier value.
    /// </exception>
    /// <exception cref="SqlBatchException">
    /// Another change to the variable was recorded since it was read, or a view that names it
    /// cannot be made with the new value.
    /// </exception>
    public async Task SetAsync(
        EnvironmentVariable variable, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanSetAsync(variable, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that sets the variable, or none when it is that already.</summary>
    public async Task<BatchCommand> PlanSetAsync(
        EnvironmentVariable variable, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(variable);
        variable.Check();
        var written = variable.Written();
        var latest = (await ReadAsync(DeploymentRegistry.VariableIs(variable.Name), context, cancellationToken))
            .MaxBy(change => change.Revision);
        if (latest?.Variable == written)
        {
            return new BatchCommand([]);
        }

        var now = DateTimeOffset.UtcNow;
        var record = DeploymentRegistry.Record(new EnvironmentVariableChange(
            written.Name, (latest?.Revision ?? 0) + 1, written, now, context?.User, context?.Comment));

        // Nothing names a variable that is new, and what a variable is for is in no view.
        if (latest?.Variable is not { } was || (was.Kind == written.Kind && was.Value == written.Value))
        {
            return new BatchCommand([record]);
        }

        // A view keeps the type of each of its columns, and a table was made for values of
        // one kind. So a variable that something names stays of its kind.
        var named = (await GetUsesAsync(context, cancellationToken))[was.Name].ToArray();
        if (was.Kind != written.Kind && named.Where(use => use.DataSourceId is null).ToArray() is { Length: > 0 } uses)
        {
            throw new InvalidOperationException(
                $"Environment variable '{was.Name}' holds a value of the kind {was.Kind}, and the SQL of {Listed(uses)} " +
                $"names it. It can hold a value of the kind {written.Kind} once nothing names it.");
        }

        var others = (await ListAsync(context, cancellationToken))
            .Select(each => each.Variable!)
            .Where(each => each.Name != written.Name);
        var values = new EnvironmentValues([.. others, written], sql.Dialect);

        // A directory reads the value as it is from then on, so the value has to be one a directory can have there.
        if (named.Any(use => use.DataSourceId is not null))
        {
            foreach (var (sourceId, path) in await FileSourceRegistry.PathsWithVariablesAsync(sql, context, cancellationToken))
            {
                if (!NamesIn(path).Contains(written.Name))
                {
                    continue;
                }

                try
                {
                    AllowedDirectories.CheckRelative(values.ApplyAsText(path, "directory"));
                }
                catch (ArgumentException refused)
                {
                    throw new InvalidOperationException(
                        $"Environment variable '{written.Name}' is named by the directory '{path}' of data source '{sourceId}', " +
                        $"which the value '{written.Value}' cannot be a part of. {refused.Message}");
                }
            }
        }

        var follow = await new DataTransformationController(sql).PlanFollowVariableAsync(
            was, values, now, context, cancellationToken);
        return new BatchCommand([record, .. follow]);
    }

    /// <summary>What names a variable, as a message lists it: the first few, and how many more there are.</summary>
    private static string Listed(IReadOnlyList<EnvironmentVariableUse> uses) =>
        string.Join(", ", uses.Take(5).Select(use => use.ToString())) + (uses.Count > 5 ? $", and {uses.Count - 5} more" : "");

    /// <summary>
    /// Removes a variable. What it was, and that it was removed, stays among the changes, and a
    /// variable of the same name can be set again later.
    /// </summary>
    /// <exception cref="ArgumentException">The name is not one a variable can have.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is no variable of that name, or the SQL of a transformation or a validation names it.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the variables is missing.</exception>
    /// <exception cref="SqlBatchException">Another change to the variable was recorded since it was read.</exception>
    public async Task RemoveAsync(string name, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanRemoveAsync(name, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that removes the variable.</summary>
    public async Task<BatchCommand> PlanRemoveAsync(
        string name, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var latest = await GetAsync(name, context, cancellationToken)
            ?? throw new InvalidOperationException($"There is no environment variable '{name}'.");
        if ((await GetUsesAsync(context, cancellationToken))[name].ToArray() is { Length: > 0 } uses)
        {
            throw new InvalidOperationException(
                $"Environment variable '{name}' is named by {Named(uses)}. It can be removed once nothing " +
                "names it.");
        }

        return new BatchCommand(
        [
            DeploymentRegistry.Record(new EnvironmentVariableChange(
                name, latest.Revision + 1, null, DateTimeOffset.UtcNow, context?.User, context?.Comment)),
        ]);
    }

    private async Task<IReadOnlyList<EnvironmentVariableChange>> ReadAsync(
        IReadOnlyList<SqlFilter> filters, SqlContext? context, CancellationToken cancellationToken)
    {
        await DeploymentRegistry.RequireAsync(sql, DeploymentRegistry.Variables, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(sql, DeploymentRegistry.Variables, filters, [], context, cancellationToken);
        return rows.Select(DeploymentRegistry.ToVariableChange).ToArray();
    }
}
