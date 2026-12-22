namespace AbcDw;

// Whether the database holds shapes.
public abstract partial class SqlDbController
{
    /// <summary>Whether the database can hold shapes, and why not when it cannot.</summary>
    protected abstract Task<SqlShapeSupport> GetShapeSupportAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Installs what holding shapes needs. It is called when <see cref="GetShapeSupportAsync"/>
    /// says that something is missing that this login can install.
    /// </summary>
    protected abstract Task InstallShapesAsync(CancellationToken cancellationToken);

    private async Task EnableShapesAsync(CancellationToken cancellationToken)
    {
        var support = await GetShapeSupportAsync(cancellationToken);
        if (support.Availability == SqlLinkAvailability.NotAvailable)
        {
            throw new InvalidOperationException($"Shapes cannot be enabled here. {support.Reason}");
        }

        if (support.Availability == SqlLinkAvailability.CanBeEnabled)
        {
            await InstallShapesAsync(cancellationToken);
        }
    }
}
