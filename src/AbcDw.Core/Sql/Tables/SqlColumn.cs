#nullable enable

namespace AbcDw;

/// <summary>A column of a table, a view, or a function's result set.</summary>
/// <remarks>
/// <see cref="IsIdentity"/>, <see cref="IdentitySeed"/>, <see cref="IdentityIncrement"/>,
/// <see cref="MaxLength"/>, <see cref="Precision"/>, and <see cref="Scale"/> describe a column
/// of a table. A column of a view or of a function's result set never has them: read from the
/// database, they are left unset there. A column of a query has its size where
/// <see cref="GetQueryColumnsQuery"/> can report it. <see cref="SqlColumnRules"/> lists what
/// is allowed.
/// </remarks>
public sealed class SqlColumn
{
    public required SqlColumnName Name { get; init; }
    public required SqlDataKind DataKind { get; init; }
    public bool IsNullable { get; init; } = true;

    /// <summary>
    /// True for an identity column, which the database fills in: the first row added to the
    /// table gets the <see cref="IdentitySeed"/>, and each row after it gets a number that is
    /// one <see cref="IdentityIncrement"/> further on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An identity column holds <see cref="SqlDataKind.Int16"/>, <see cref="SqlDataKind.Int32"/>,
    /// or <see cref="SqlDataKind.Int64"/> values and never allows null, whatever
    /// <see cref="IsNullable"/> says. A table can have one, and it can be the table's key. No
    /// command can give it a value or change it. <see cref="AlterTableCommand"/> cannot add one
    /// to an existing table, make an existing column one, or change its seed or increment.
    /// <see cref="AddIdentityKeyCommand"/> adds one to an existing table as the table's key.
    /// </para>
    /// <para>
    /// The numbers are not without gaps: a row that was not kept in the end still used one up.
    /// They follow the order in which rows were added, not the order in which the changes that
    /// added them were committed. Once the next number would be one the column's kind cannot
    /// hold, no more rows can be added.
    /// </para>
    /// </remarks>
    public bool IsIdentity { get; init; }

    /// <summary>
    /// The number the first row gets in an identity column: any whole number the column's kind
    /// holds. Left out, it is <see cref="SqlColumnRules.DefaultIdentitySeed"/>. Only an
    /// identity column has one.
    /// </summary>
    public long? IdentitySeed { get; init; }

    /// <summary>
    /// How much further on each row's number is than that of the row before it, in an identity
    /// column: any whole number the column's kind holds, other than 0. A negative one counts
    /// down. Left out, it is <see cref="SqlColumnRules.DefaultIdentityIncrement"/>. Only an
    /// identity column has one.
    /// </summary>
    public long? IdentityIncrement { get; init; }

    /// <summary>
    /// The most characters a <see cref="SqlDataKind.String"/> column holds, from 1 to
    /// <see cref="SqlColumnRules.LongestMaxLength"/>, or null for text of any length.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The length is counted as .NET counts the length of a string. Most characters count as
    /// one; a character outside the Basic Multilingual Plane, such as most emoji, counts as two.
    /// The row commands refuse text that is longer.
    /// </para>
    /// <para>
    /// A text column that is part of the table's key, of an index's key, or of a foreign key
    /// can hold at most <see cref="SqlColumnRules.MaxIndexedLength"/> characters. One that is
    /// created with its table and has no max length is given one: that of the column it
    /// refers to when it is part of a foreign key, and
    /// <see cref="SqlColumnRules.MaxIndexedLength"/> otherwise.
    /// </para>
    /// </remarks>
    public int? MaxLength { get; init; }

    /// <summary>
    /// How many digits a <see cref="SqlDataKind.Decimal"/> column holds in all, from 1 to
    /// <see cref="SqlColumnRules.MaxPrecision"/>. Given together with <see cref="Scale"/>, or
    /// not at all.
    /// </summary>
    /// <remarks>
    /// A decimal column that is created without a precision and scale has
    /// <see cref="SqlColumnRules.DefaultPrecision"/> digits, of which
    /// <see cref="SqlColumnRules.DefaultScale"/> are after the decimal point. The row commands
    /// refuse a number with more digits on either side of the decimal point than the column holds.
    /// </remarks>
    public int? Precision { get; init; }

    /// <summary>
    /// How many of a <see cref="SqlDataKind.Decimal"/> column's digits are after the decimal
    /// point, from 0 to its <see cref="Precision"/>.
    /// </summary>
    public int? Scale { get; init; }

    /// <summary>
    /// What the column holds, in the words of whoever made it, or null when nothing was said.
    /// It is kept in the database with the column, where other tools that read the database
    /// can find it too. At most <see cref="SqlColumnRules.MaxCommentLength"/> characters.
    /// </summary>
    /// <remarks>
    /// Only a column of a table has one. Read from the database, a column of a view or of a
    /// function's result set never does. A comment says nothing about the values: changing it
    /// never touches a row, and it can change on any column, a key column, a column an index
    /// or a foreign key uses, or one that a view reads included.
    /// </remarks>
    public string? Comment { get; init; }

    /// <summary>A copy of the column that holds text of another length.</summary>
    internal SqlColumn WithMaxLength(int? maxLength) => new()
    {
        Name = Name,
        DataKind = DataKind,
        IsNullable = IsNullable,
        IsIdentity = IsIdentity,
        IdentitySeed = IdentitySeed,
        IdentityIncrement = IdentityIncrement,
        MaxLength = maxLength,
        Precision = Precision,
        Scale = Scale,
        Comment = Comment,
    };
}
