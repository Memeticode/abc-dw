namespace AbcDw;

/// <summary>
/// A value that must never be shown, logged, or recorded, such as the password of a link. It
/// is handed to the database and to nothing else.
/// </summary>
/// <remarks>
/// The value is kept out of everything that turns an object into text or data: it is no
/// property, so it is not serialized, and <see cref="ToString"/> does not give it away, so a
/// command that carries it can be described or printed without it. An engine sends the value
/// apart from the text of every statement, so that it is in no statement the database could
/// log or remember.
/// </remarks>
public sealed class SqlSecret
{
    private readonly string _value;

    public SqlSecret(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>The value itself. Only code that hands it to the database asks for it.</summary>
    public string Reveal() => _value;

    /// <summary>Text that stands for a secret and says nothing about it, not even its length.</summary>
    public override string ToString() => "***";
}
