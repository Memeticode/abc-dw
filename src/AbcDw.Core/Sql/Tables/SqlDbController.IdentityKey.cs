using System.Data.Common;

namespace AbcDw;

// Giving an existing table an identity column as its key.
public abstract partial class SqlDbController
{
    private async Task AddIdentityKeyAsync(AddIdentityKeyCommand command, CancellationToken cancellationToken)
    {
        var label = Label(command.Table);
        var column = command.Column;
        var cannot = $"Cannot give table {label} the identity column '{column.Name.Name}' as its key";
        var table = await GetTableAsync(command.Table, cancellationToken)
            ?? throw new InvalidOperationException($"{cannot} because the table does not exist.");
        if (!column.IsIdentity)
        {
            throw new ArgumentException($"{cannot} because the column is not an identity column.");
        }

        if (table.Columns.Any(has => string.Equals(has.Name.Name, column.Name.Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"{cannot} because it has a column of that name already.");
        }

        if (table.Columns.FirstOrDefault(has => has.IsIdentity) is { } identity)
        {
            throw new InvalidOperationException($"{cannot} because it has an identity column already, '{identity.Name.Name}'.");
        }

        var keyName = await GetKeyNameAsync(command.Table, cancellationToken);
        if (table.KeyColumns.Count == 0 || keyName is null)
        {
            throw new InvalidOperationException($"{cannot} because it has no key whose columns are to stay unique.");
        }

        if (!table.KeyColumns.SequenceEqual(command.UniqueColumns))
        {
            throw new InvalidOperationException(
                $"{cannot} because its key is {string.Join(", ", table.KeyColumns.Select(key => key.Name))}, and not " +
                $"{string.Join(", ", command.UniqueColumns.Select(key => key.Name))}.");
        }

        // The rules of the column itself: a kind an identity column can have, and a seed and increment it can hold.
        SqlColumnRules.CheckColumn(command.Table, column);

        // Every engine understands these as they are written. Adding the column numbers the
        // rows that are there. The key goes before the new one comes, since a table has one.
        var quoted = Quote(command.Table);
        string[] statements =
        [
            $"ALTER TABLE {quoted} ADD {Dialect.ColumnSql(column, isKey: true, isIndexed: true)}",
            $"ALTER TABLE {quoted} DROP CONSTRAINT {Quote(keyName)}",
            $"ALTER TABLE {quoted} ADD PRIMARY KEY ({Quote(column.Name)})",
            $"ALTER TABLE {quoted} ADD UNIQUE ({string.Join(", ", command.UniqueColumns.Select(Quote))})",
        ];
        try
        {
            foreach (var statement in statements)
            {
                await RunAsync(statement, cancellationToken);
            }
        }
        catch (DbException refused)
        {
            throw new InvalidOperationException($"{cannot}. {refused.Message}", refused);
        }
    }
}
