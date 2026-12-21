namespace AbcDw;

// Writing what a command makes as statements that a procedure can hold.
public abstract partial class SqlDbController
{
    public IReadOnlyList<string> ScriptForProcedure(ISqlCommand command, SqlTable table)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(table);
        return command switch
        {
            CreateIndexCommand c => [CreateIndexSql(c.Table, c.Index)],
            CreateUniqueConstraintCommand c => [AddUniqueConstraintSql(c.Table, c.Name, c.Columns)],
            CreateCheckCommand c =>
                [$"ALTER TABLE {Quote(c.Table)} ADD CONSTRAINT {Quote(c.Name)} CHECK ({CheckConditionSql(table, c.Condition)})"],
            CreateForeignKeyCommand c => [$"ALTER TABLE {Quote(c.Table)} ADD {ForeignKeySql(c.ForeignKey)}"],
            CreateOrReplaceViewCommand c => CreateViewInProcedureSql(c.View),
            DropObjectCommand { Kind: SqlObjectKind.View } c => [$"DROP VIEW IF EXISTS {Quote(c.Name)}"],
            _ => throw new NotSupportedException(
                $"{command.GetType().Name} cannot be written as statements of a procedure."),
        };
    }

    /// <summary>
    /// The statements that create a view, which does not exist yet, from inside a procedure,
    /// and give it to its owner when it has one.
    /// </summary>
    /// <remarks>
    /// A view's SQL was written by a user, so it is run as text the procedure hands on, and
    /// nothing in it is taken for a part of the procedure.
    /// </remarks>
    protected abstract IReadOnlyList<string> CreateViewInProcedureSql(SqlView view);
}
