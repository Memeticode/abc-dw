namespace AbcDw;

/// <summary>
/// Shares the lock on a name for as long as the batch the command is run in lasts. While a
/// lock is shared nobody can take it for themselves, and any number can share it.
/// </summary>
/// <param name="Name">The lock's name: letters, digits, and underscores, as in an identifier.</param>
/// <param name="Refusal">What to say when someone holds the lock for themselves.</param>
/// <remarks>
/// <para>
/// The command does not wait. When the lock is held by one holder alone, as
/// <see cref="ISqlDbController.TryLockAsync"/> gives it, the command fails at once with
/// <see cref="InvalidOperationException"/>, whose message is the refusal.
/// </para>
/// <para>
/// It is for a batch, whose transaction holds the share until the batch is committed or
/// undone. Run on its own it lets its share go as soon as it has it, which tells only that
/// nobody held the lock for themselves at that moment.
/// </para>
/// </remarks>
public sealed record ShareLockCommand(string Name, string Refusal) : ISqlCommand;
