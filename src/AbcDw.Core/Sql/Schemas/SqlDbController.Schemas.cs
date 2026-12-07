namespace AbcDw;

// Creating schemas and checking that they exist.
public abstract partial class SqlDbController
{
    /// <summary>The statement that creates a schema, and does nothing when it already exists.</summary>
    protected abstract string CreateSchemaSql(string schema);

    /// <summary>Whether a schema of that name exists.</summary>
    protected abstract Task<bool> SchemaExistsAsync(string schema, CancellationToken cancellationToken);

    /// <summary>
    /// Drops a schema when it exists. Returns false, having dropped nothing, when the schema
    /// still holds something.
    /// </summary>
    protected abstract Task<bool> TryDropSchemaAsync(string schema, CancellationToken cancellationToken);

    private async Task DropSchemaAsync(string schema, CancellationToken cancellationToken)
    {
        if (!await TryDropSchemaAsync(schema, cancellationToken))
        {
            throw new InvalidOperationException(
                $"Schema {schema} cannot be dropped because it still holds something.");
        }
    }
}
