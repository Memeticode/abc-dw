namespace AbcDw.Engine.SqlServer;

// Triggers. A SQL Server AFTER trigger already runs once per statement and reads the changed
// rows from the inserted and deleted tables, so one SqlTrigger is one SQL Server trigger.
public sealed partial class SqlServerSqlDbController
{
    protected override Task CreateOrReplaceTriggerCoreAsync(SqlTrigger trigger, CancellationToken cancellationToken)
    {
        var events = string.Join(
            ", ", SqlTriggerRules.Split(trigger.Events).Select(single => single.ToString().ToUpperInvariant()));
        return RunAsync(
            $"CREATE OR ALTER TRIGGER {Quote(trigger.Name)} ON {Quote(trigger.Table)} AFTER {events}" +
            $"{BodyStart}{ProcedureOpen}{trigger.Definition.Trim()}{ProcedureClose}",
            cancellationToken);
    }

    protected override Task<bool> RoutineHasNameAsync(SqlObjectName name, CancellationToken cancellationToken) =>
        ObjectExistsAsync(name, [.. ProcedureTypes, .. FunctionTypes], cancellationToken);

    protected override async Task<SqlTrigger?> GetTriggerAsync(SqlObjectName name, CancellationToken cancellationToken)
    {
        var definition = await GetDefinitionAsync(name, TriggerTypes, cancellationToken);
        if (definition is null)
        {
            return null;
        }

        // The events of every trigger are kept together, and those of a trigger that another
        // transaction has created or changed are locked until it ends. They are read without
        // waiting for those locks: the trigger read here is not among them, since changing a
        // trigger locks its table whole. Two batches that each create triggers and then read
        // one would otherwise each wait for the other.
        var label = $"Trigger {name.Schema}.{name.Name}";
        var rows = await ReadAsync(
            """
            SELECT ps.name, po.name, t.is_instead_of_trigger, te.type_desc
            FROM sys.triggers t
            JOIN sys.objects o ON o.object_id = t.object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            JOIN sys.objects po ON po.object_id = t.parent_id
            JOIN sys.schemas ps ON ps.schema_id = po.schema_id
            JOIN sys.trigger_events te WITH (NOLOCK) ON te.object_id = t.object_id
            WHERE s.name = @schema AND o.name = @name AND t.parent_class = 1
              AND t.object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
            """,
            reader => (
                Table: new SqlObjectName(reader.GetString(0), reader.GetString(1)),
                InsteadOf: reader.GetBoolean(2),
                Event: reader.GetString(3)),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name));

        if (rows.Count == 0 || rows[0].InsteadOf)
        {
            throw new NotSupportedException(
                $"{label} runs in place of the change or is not on a table, which ABCDw does not support.");
        }

        var events = SqlTriggerEvents.None;
        foreach (var row in rows)
        {
            events |= row.Event switch
            {
                "INSERT" => SqlTriggerEvents.Insert,
                "UPDATE" => SqlTriggerEvents.Update,
                "DELETE" => SqlTriggerEvents.Delete,
                _ => throw new NotSupportedException(
                    $"{label} runs on {row.Event}, which ABCDw does not support."),
            };
        }

        return new SqlTrigger
        {
            Name = name,
            Table = rows[0].Table,
            Events = events,
            Definition = Body(definition, ProcedureOpen, ProcedureClose),
        };
    }
}
