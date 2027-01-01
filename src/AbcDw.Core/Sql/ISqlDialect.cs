namespace AbcDw;

/// <summary>
/// The few pieces of SQL text that differ between database engines and that code outside the
/// engine needs in order to write a definition, such as the statements of a trigger.
/// </summary>
/// <remarks>
/// The definitions of views, routines, and triggers are written in the engine's own SQL. Code
/// that writes one for any engine keeps to statements every engine understands and takes the
/// parts that differ from here.
/// </remarks>
public interface ISqlDialect
{
    /// <summary>Returns the identifier quoted for use in SQL, after checking that it is safe to use.</summary>
    /// <exception cref="ArgumentException">
    /// The identifier is missing, has unsafe characters, or is longer than the engine allows.
    /// </exception>
    string Quote(string identifier);

    /// <summary>Returns the schema and name, each quoted, joined by a dot.</summary>
    string Quote(SqlObjectName name);

    /// <summary>Returns the column name quoted for use in SQL.</summary>
    string Quote(SqlColumnName name);

    /// <summary>
    /// The definition of one column inside CREATE TABLE: its quoted name, its type with the
    /// column's max length or its precision and scale, whether it allows null, and whether it is
    /// an identity column, with its seed and increment.
    /// </summary>
    /// <param name="column">
    /// The column. A text column that is part of the key, of an index's key, or of a foreign
    /// key always arrives with a max length.
    /// </param>
    /// <param name="isKey">True when the column is part of the table's key, which never allows null.</param>
    /// <param name="isIndexed">
    /// True when the column is part of the key, of an index's key, or of a foreign key. Some
    /// engines need such a column to have a bounded size, also when it does not hold text.
    /// </param>
    /// <remarks>
    /// An identity column counts within the whole range of its kind: it can start at any
    /// number the kind holds and goes on, up or down, until the next number is one the kind
    /// cannot hold.
    /// </remarks>
    string ColumnSql(SqlColumn column, bool isKey, bool isIndexed);

    /// <summary>
    /// The term of a SELECT list that reads a column of a relation as a value of its data kind,
    /// under the column's own name. It is what the view of a dataset reads each of its columns
    /// with, so that whoever reads the view finds the type the engine has for the kind, also
    /// where the relation keeps the column as another type that is read as that kind.
    /// </summary>
    /// <param name="column">The column as the dataset has it, with the name it has in the relation.</param>
    /// <param name="reading">
    /// The way the dataset reads the column when that is not as what the relation keeps it as,
    /// which is one of the readings the relation's column offers. The column's kind is then
    /// the kind the reading gives.
    /// </param>
    string ReadAs(SqlColumn column, SqlColumnReading? reading = null);

    /// <summary>
    /// A value written as the engine writes one in SQL, for a value that is to stand in SQL
    /// someone else wrote: text is quoted, with every quote in it doubled, and a value of
    /// another kind is written so that it is of that kind wherever it stands and whatever it
    /// is, so that giving a variable another value does not change the type of what holds it.
    /// </summary>
    /// <param name="value">
    /// The value: a <see cref="string"/>, a <see cref="long"/>, a <see cref="decimal"/>, a
    /// <see cref="DateOnly"/>, or a <see cref="bool"/>.
    /// </param>
    /// <exception cref="NotSupportedException">The value is of another type.</exception>
    string Literal(object value);

    /// <summary>
    /// The statements that load a table from a relation, written as the body of a procedure
    /// that takes no parameters. Every row the relation returns is added to the table, or,
    /// when the table already has a row with the same key, that row is given the values the
    /// relation returns. A row of the table whose key the relation does not return is deleted,
    /// so the table then holds the rows the relation returns and no others. A relation that
    /// returns no rows leaves the table empty.
    /// </summary>
    /// <param name="from">
    /// The relation to read. It has a column for each column of the table, under the same name.
    /// </param>
    /// <param name="into">
    /// The table to load, as a load sees it: its name, the columns the load writes, and the
    /// columns rows are matched on, as its key. Those are unique in the table and never hold
    /// null. None of the columns is an identity column: one the table has beside them is left
    /// to fill itself.
    /// </param>
    /// <remarks>
    /// <para>
    /// The relation is read once, into a table that lasts no longer than the procedure runs,
    /// so the rows that are checked are the rows that are loaded. A value takes the type of
    /// the table's column as it is read. The database refuses text that is longer than the
    /// column holds and a number with more digits before the decimal point, and rounds a
    /// number with more digits after the decimal point than the column keeps.
    /// </para>
    /// <para>
    /// The rows are refused, and the table is left as it was, when one of them has no value in
    /// a column that does not allow null, or when two of them have the same key. Whether two
    /// keys of text are the same is for the database to say, as it is for the table's key: one
    /// that is set up to ignore capitals takes keys that differ only in them for one. Run with
    /// <see cref="ExecuteProcedureCommand"/>, a procedure that refuses fails with
    /// <see cref="SqlLoadException"/>, which says what was wrong.
    /// </para>
    /// <para>
    /// A row that is already in the table with the same values is not written again. Two texts
    /// are the same when they are the same character for character: a change that is only in
    /// capitals, or in the spaces at the end, is a change, also on an engine that takes such
    /// texts for equal when it compares them. The procedure changes the table as one unit,
    /// also when it is run outside a transaction, and it leaves a transaction it is run in open.
    /// </para>
    /// <para>
    /// The procedure says how many rows it read, added, changed, and deleted, to the batch it is run
    /// in. <see cref="GetLoadCountsQuery"/> reads that.
    /// </para>
    /// </remarks>
    string LoadSql(SqlObjectName from, SqlTable into);

    /// <summary>
    /// The statements that add the rows a relation returns to a table and change the rows of
    /// the table it returns with other values, written as the body of a procedure that takes
    /// no parameters. They are the statements of <see cref="LoadSql"/> in everything but one:
    /// no row is deleted. A row of the table whose key the relation does not return stays as
    /// it is, so a relation that returns no rows leaves the table as it was.
    /// </summary>
    /// <param name="from">
    /// The relation to read. It has a column for each column of the table, under the same
    /// name. It may read the table itself: it is read once, before anything is written.
    /// </param>
    /// <param name="into">The table to add to and change, as <see cref="LoadSql"/> takes it.</param>
    /// <remarks>
    /// The rows are read, checked, refused, and counted as <see cref="LoadSql"/> describes, and
    /// the count of rows deleted is always 0.
    /// </remarks>
    string UpsertSql(SqlObjectName from, SqlTable into);

    /// <summary>
    /// The expression for the moment it is evaluated, as a <see cref="SqlDataKind.DateTimeOffset"/> value.
    /// </summary>
    /// <summary>
    /// Whether a schema is one the engine keeps for itself, such as its catalog. What is in
    /// such a schema describes the server, its logins among it, and is no data of anyone's:
    /// nothing that users point at a table or a view may point there.
    /// </summary>
    /// <param name="schema">The schema's name, as the database has it.</param>
    bool IsSystemSchema(string schema);

    /// <summary>
    /// Whether two names are of the same table or view of the database, as the engine tells
    /// names apart: to the letter, or without regard to capitals.
    /// </summary>
    bool IsSameObject(SqlObjectName one, SqlObjectName other);

    /// <summary>
    /// Whether the engine has roles that nobody signs in as, and can run a statement as one
    /// in a way that nothing in the statement can undo: what <see cref="CreateRoleCommand"/>,
    /// <see cref="SqlView.Owner"/>, <see cref="SqlProcedure.RunsAs"/>, and
    /// <see cref="GetRowsQuery.RunAs"/> are for. On an engine that cannot, those are left out,
    /// and every statement runs as the login the controller connects with.
    /// </summary>
    bool RunsAsRoles { get; }

    string CurrentTimestamp { get; }

    /// <summary>
    /// The expression for the <see cref="SqlContext.User"/> of the command that is running, as
    /// a <see cref="SqlDataKind.String"/> value. Null when the command was given none.
    /// </summary>
    string ContextUser { get; }

    /// <summary>
    /// The expression for the <see cref="SqlContext.Comment"/> of the command that is running,
    /// as a <see cref="SqlDataKind.String"/> value. Null when the command was given none.
    /// </summary>
    string ContextComment { get; }
}
