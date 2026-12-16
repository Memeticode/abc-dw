using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Source;

public sealed class DataConnectionTests
{
    private static DataConnection To(string server, int port = 5432, string database = "postgres", string login = "reader") =>
        new() { Id = "pg", Server = server, Port = port, Database = database, Login = login };

    [Fact]
    public void TwoConnectionsGoToTheSameServerByItsNameAndPortWhateverElseTheySay()
    {
        var connection = To("erp.example.com");

        Assert.True(connection.IsToSameServerAs(To("ERP.Example.com", database: "crm", login: "other")));
        Assert.False(connection.IsToSameServerAs(To("crm.example.com")));
        Assert.False(connection.IsToSameServerAs(To("erp.example.com", port: 5433)));
    }
}
