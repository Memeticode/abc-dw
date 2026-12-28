namespace AbcDw;

/// <summary>
/// Creates, changes, and deletes the tags transformations can be marked with, and reads them.
/// </summary>
/// <remarks>
/// <para>
/// A tag is created under a number of its own, the one after the highest there is, and keeps
/// it when it is given another name. No two tags have names that count as the same, which
/// names that differ only in their capitals do.
/// </para>
/// <para>
/// A change is one <see cref="BatchCommand"/>, which the method that begins with <c>Plan</c>
/// returns without running it, for use with <see cref="PreviewBatchQuery"/>.
/// </para>
/// </remarks>
/// <param name="sql">The controller that reaches the deployment's database.</param>
/// <param name="clock">What tells the time, or null for the time it is.</param>
public sealed class DataTransformationTagController(ISqlDbController sql, TimeProvider? clock = null)
{
    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    /// <summary>Reads the tags, in order of their names, capitals aside.</summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the tags is missing.</exception>
    public async Task<IReadOnlyList<DataTransformationTag>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DataTransformationTagRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(sql, DataTransformationTagRegistry.Tags, [], [], context, cancellationToken);

        // Ordered here and not by the database, so that the order is the same on every engine.
        return rows
            .Select(DataTransformationTagRegistry.ToTag)
            .OrderBy(tag => DataTransformationTag.KeyOf(tag.Name), StringComparer.Ordinal)
            .ThenBy(tag => tag.Id)
            .ToArray();
    }

    /// <summary>Reads one tag, or null when there is none of that number.</summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the tags is missing.</exception>
    public async Task<DataTransformationTag?> FindAsync(
        int id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DataTransformationTagRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, DataTransformationTagRegistry.Tags, DataTransformationTagRegistry.TagIs(id), [], context, cancellationToken);
        return rows.Select(DataTransformationTagRegistry.ToTag).FirstOrDefault();
    }

    /// <summary>Creates a tag, and answers with it as it is kept: under the number it was given.</summary>
    /// <param name="tag">The tag. The number it says it has is not looked at, nor when and by whom it says it was saved.</param>
    /// <param name="context">Who is creating it, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">The tag breaks a rule that <see cref="DataTransformationTag.Check"/> checks.</exception>
    /// <exception cref="InvalidOperationException">There is a tag already whose name counts as the same.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the tags is missing.</exception>
    /// <exception cref="SqlBatchException">Another tag was created at the same moment.</exception>
    public async Task<DataTransformationTag> CreateAsync(
        DataTransformationTag tag, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var (plan, kept) = await PrepareCreateAsync(tag, context, cancellationToken);
        await sql.ExecuteAsync(plan, context, cancellationToken);
        return kept;
    }

    /// <summary>The commands that create the tag.</summary>
    public async Task<BatchCommand> PlanCreateAsync(
        DataTransformationTag tag, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        (await PrepareCreateAsync(tag, context, cancellationToken)).Plan;

    private async Task<(BatchCommand Plan, DataTransformationTag Kept)> PrepareCreateAsync(
        DataTransformationTag tag, SqlContext? context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tag);
        tag.Check();
        var tags = await ListAsync(context, cancellationToken);
        var now = Now;
        var kept = tag with
        {
            Id = tags.Select(each => each.Id).DefaultIfEmpty(0).Max() + 1,
            ChangedAt = now,
            ChangedBy = context?.User,
        };
        RequireNameIsFree(kept, tags);
        return (new BatchCommand([DataTransformationTagRegistry.Create(kept, now, context?.User)]), kept);
    }

    /// <summary>
    /// Changes a tag: the tag of that number becomes what is given, whole. Given as it already
    /// is, nothing is changed.
    /// </summary>
    /// <param name="tag">What the tag of that number is to be. When and by whom it says it was saved is not looked at.</param>
    /// <param name="context">Who is changing it, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">The tag breaks a rule that <see cref="DataTransformationTag.Check"/> checks.</exception>
    /// <exception cref="InvalidOperationException">There is no tag of that number, or another tag has a name that counts as the same.</exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps the tags is missing.</exception>
    public async Task ChangeAsync(
        DataTransformationTag tag, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanChangeAsync(tag, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that change the tag, or none when it is that already.</summary>
    public async Task<BatchCommand> PlanChangeAsync(
        DataTransformationTag tag, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tag);
        tag.Check();
        var tags = await ListAsync(context, cancellationToken);
        var current = tags.FirstOrDefault(each => each.Id == tag.Id) ?? throw NoSuchTag(tag.Id);
        if (current.SaysWhat(tag))
        {
            return new BatchCommand([]);
        }

        RequireNameIsFree(tag, tags);
        return new BatchCommand([DataTransformationTagRegistry.Change(tag, Now, context?.User)]);
    }

    /// <summary>
    /// How many transformations are marked with each tag, by the tag's number. A tag that
    /// marks none is not among them.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps the tags is missing.</exception>
    public async Task<IReadOnlyDictionary<int, int>> CountTransformationsAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DataTransformationTagRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, DataTransformationTagRegistry.Assignments, [], [], context, cancellationToken);
        return rows
            .GroupBy(row => DataTransformationTagRegistry.ToAssignment(row).TagId)
            .ToDictionary(group => group.Key, group => group.Count());
    }

    /// <summary>
    /// Deletes a tag, and takes it from every transformation that is marked with it first:
    /// each of them gets an entry in the record of its changes that says the tag was taken
    /// from it, by the name the tag had.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no tag of that number.</exception>
    /// <exception cref="DatabaseNotSetUpException">A table that keeps the tags or the transformations is missing.</exception>
    /// <exception cref="SqlBatchException">A transformation that is marked with it was changed since it was read.</exception>
    public async Task DeleteAsync(int id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanDeleteAsync(id, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that delete the tag.</summary>
    public async Task<BatchCommand> PlanDeleteAsync(
        int id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var tag = await FindAsync(id, context, cancellationToken) ?? throw NoSuchTag(id);
        return new BatchCommand(
        [
            .. await new DataTransformationController(sql).PlanUntagAsync(tag, Now, context, cancellationToken),
            DataTransformationTagRegistry.Delete(id),
        ]);
    }

    /// <summary>Checks that no other tag has a name that counts as the name of this one.</summary>
    private static void RequireNameIsFree(DataTransformationTag tag, IReadOnlyList<DataTransformationTag> tags)
    {
        var key = DataTransformationTag.KeyOf(tag.Name);
        if (tags.FirstOrDefault(each => each.Id != tag.Id && DataTransformationTag.KeyOf(each.Name) == key) is { } taken)
        {
            throw new InvalidOperationException(taken.Name == tag.Name
                ? $"There is a tag '{taken.Name}' already."
                : $"There is a tag '{taken.Name}' already. Names that differ only in their capitals count as the same.");
        }
    }

    private static InvalidOperationException NoSuchTag(int id) => new($"There is no tag with the number {id}.");
}
