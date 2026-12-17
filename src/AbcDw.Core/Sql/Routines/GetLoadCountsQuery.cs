namespace AbcDw;

/// <summary>
/// Reads how many rows the procedure that loaded a table last in the current batch says it
/// read, added, changed, and deleted. The answer is null when no procedure has said so.
/// </summary>
/// <remarks>
/// <para>
/// A procedure whose body was written by <see cref="ISqlDialect.LoadSql"/> tells the batch it
/// is run in what it did. This query is how the batch hears it: run it through the
/// <see cref="ISqlBatch"/> the procedure was run through, after the procedure. Anywhere else
/// there is nothing to hear, and the answer is null.
/// </para>
/// <para>
/// What a procedure said is read once: reading it forgets it, so that the next load in the
/// batch is not taken to have done what this one did.
/// </para>
/// </remarks>
public sealed record GetLoadCountsQuery : ISqlQuery<SqlLoadCounts?>;

/// <summary>What a procedure that loads a table did to it.</summary>
/// <param name="Read">How many rows the relation returned.</param>
/// <param name="Added">How many of them were added to the table, because it had no row with their key.</param>
/// <param name="Changed">
/// How many rows of the table were given other values. A row that was already there with
/// the same values counts as neither added nor changed.
/// </param>
/// <param name="Deleted">How many rows of the table were deleted, because the relation returned no row with their key.</param>
public sealed record SqlLoadCounts(long Read, long Added, long Changed, long Deleted);
