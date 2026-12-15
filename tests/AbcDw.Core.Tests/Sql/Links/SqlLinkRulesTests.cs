using System.Text.Json;
using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Sql.Links;

public sealed class SqlLinkRulesTests
{
    [Fact]
    public void ALinkIsEncryptedInOneOfThreeWaysAndSaysNothingElseOfIt()
    {
        var link = new SqlLink
        {
            Name = "connection_pg01", Kind = SqlLinkKind.Postgres, Server = "db01", Port = 5432, Database = "erp", User = "reader",
        };

        // A link that says nothing is as a link was before this could be said.
        Assert.Equal(SqlLinkEncryption.Prefer, link.Encryption);
        foreach (var encryption in new[] { SqlLinkEncryption.Prefer, SqlLinkEncryption.Require, SqlLinkEncryption.VerifyFull })
        {
            SqlLinkRules.Check(link with { Encryption = encryption });
        }

        // What a link that was changed by other means is read as is nothing to ask for.
        foreach (var encryption in new[] { SqlLinkEncryption.Other, (SqlLinkEncryption)42 })
        {
            var refusal = Assert.Throws<ArgumentException>(() => SqlLinkRules.Check(link with { Encryption = encryption }));
            Assert.Equal(
                "A link is encrypted in one of three ways: Prefer, when the other server offers it, Require, always, or " +
                $"VerifyFull, always and with the server's certificate checked. '{encryption}' is none of them.",
                refusal.Message);
        }

        // Two links that differ only in it are not the same link.
        Assert.NotEqual(link, link with { Encryption = SqlLinkEncryption.Require });
    }

    [Theory]
    [InlineData("pg_catalog", true)]
    [InlineData("pg_toast", true)]
    [InlineData("pg_temp_3", true)]
    [InlineData("information_schema", true)]
    [InlineData("public", false)]
    [InlineData("landed", false)]
    [InlineData("pgbench", false)]
    [InlineData("page_views", false)]
    // A schema that only looks like one of them by its capitals is a schema of someone's own.
    [InlineData("PG_CATALOG", false)]
    [InlineData("Information_Schema", false)]
    public void TheSchemasAPostgresServerKeepsForItselfAreItsCatalogAndEveryOneNamedForIt(string schema, bool isKept)
    {
        Assert.Equal(isKept, SqlLinkRules.IsSystemSchema(SqlLinkKind.Postgres, schema));
    }

    private static SqlLink Link(
        string name = "connection_pg01",
        string server = "db01.example.com",
        int port = 5432,
        string database = "erp",
        string user = "reader") =>
        new() { Name = name, Kind = SqlLinkKind.Postgres, Server = server, Port = port, Database = database, User = user };

    [Theory]
    [InlineData("db01")]
    [InlineData("db01.example.com")]
    [InlineData("db-01_replica.internal")]
    [InlineData("10.0.0.12")]
    [InlineData("::1")]
    [InlineData("2001:db8::12")]
    public void AHostNameOrAnAddressIsAccepted(string server)
    {
        SqlLinkRules.Check(Link(server: server));
    }

    [Theory]
    [InlineData("")]
    [InlineData("db01 ")]
    [InlineData("db 01")]
    [InlineData("/var/run/postgresql")]
    [InlineData("db01'--")]
    [InlineData("db01\n")]
    [InlineData("dbé")]
    public void WhatIsNotAHostNameOrAnAddressIsRefused(string server)
    {
        var refusal = Assert.Throws<ArgumentException>(() => SqlLinkRules.Check(Link(server: server)));

        Assert.Contains("is not a host name or an address", refusal.Message);
    }

    [Fact]
    public void TheLongestServerIsAcceptedAndALongerOneIsNot()
    {
        SqlLinkRules.Check(Link(server: new string('a', SqlLinkRules.MaxServerLength)));

        Assert.Throws<ArgumentException>(() => SqlLinkRules.Check(Link(server: new string('a', SqlLinkRules.MaxServerLength + 1))));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5432)]
    [InlineData(65535)]
    public void APortInRangeIsAccepted(int port)
    {
        SqlLinkRules.Check(Link(port: port));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5432)]
    [InlineData(65536)]
    public void APortOutOfRangeIsRefused(int port)
    {
        var refusal = Assert.Throws<ArgumentException>(() => SqlLinkRules.Check(Link(port: port)));

        Assert.Equal($"The port {port} is not between 1 and 65535.", refusal.Message);
    }

    // A database or a login is named by the other server, which lets a name hold almost anything.
    [Theory]
    [InlineData("erp")]
    [InlineData("ERP Production")]
    [InlineData("erp-2026")]
    [InlineData("données")]
    [InlineData("it's")]
    public void ANameTheOtherServerGaveIsAcceptedAsItIs(string name)
    {
        SqlLinkRules.Check(Link(database: name, user: name));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" erp")]
    [InlineData("erp ")]
    [InlineData("er\np")]
    [InlineData("er\tp")]
    public void ANameThatIsSurelyAMistakeIsRefused(string name)
    {
        Assert.Contains("database name", Assert.Throws<ArgumentException>(() => SqlLinkRules.Check(Link(database: name))).Message);
        Assert.Contains("login", Assert.Throws<ArgumentException>(() => SqlLinkRules.Check(Link(user: name))).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1st")]
    [InlineData("has space")]
    [InlineData("connection-pg01")]
    [InlineData("connection_pg01\n")]
    public void ALinkNameThatIsNotAnIdentifierIsRefused(string name)
    {
        Assert.Throws<ArgumentException>(() => SqlLinkRules.CheckName(name));
        Assert.Throws<ArgumentException>(() => SqlLinkRules.Check(Link(name: name)));
    }

    // PostgreSQL cuts a longer name short without saying so, and two links would then share a name.
    [Fact]
    public void TheLongestLinkNameIsTheLongestNamePostgreSqlKeeps()
    {
        SqlLinkRules.CheckName(new string('a', 63));

        Assert.Equal(63, SqlLinkRules.MaxNameLength);
        Assert.Throws<ArgumentException>(() => SqlLinkRules.CheckName(new string('a', 64)));
    }

    [Fact]
    public void AKindThatIsNotOneOfTheKindsIsRefused()
    {
        var refusal = Assert.Throws<ArgumentException>(() => SqlLinkRules.Check(Link() with { Kind = (SqlLinkKind)99 }));

        Assert.Equal("The kind of link '99' is not known.", refusal.Message);
    }

    [Fact]
    public void EveryKindHasAPortOfItsOwnAndAName()
    {
        Assert.Equal(5432, SqlLinkRules.DefaultPort(SqlLinkKind.Postgres));
        Assert.Equal("a PostgreSQL server", SqlLinkRules.Describe(SqlLinkKind.Postgres));
        Assert.All(Enum.GetValues<SqlLinkKind>(), kind =>
        {
            Assert.InRange(SqlLinkRules.DefaultPort(kind), 1, 65535);
            Assert.False(string.IsNullOrWhiteSpace(SqlLinkRules.Describe(kind)));
        });
    }

    // The password

    [Theory]
    [InlineData("a")]
    [InlineData("correct horse battery staple")]
    [InlineData(" spaces at both ends ")]
    [InlineData("quotes ' and \" and \\ and ; and $1")]
    [InlineData("pässwörd")]
    public void APasswordCanHoldAnythingThatCanBeTyped(string password)
    {
        SqlLinkRules.CheckPassword(new SqlSecret(password));
    }

    [Theory]
    [InlineData("")]
    [InlineData("two\nlines")]
    [InlineData("ends with a line break\r\n")]
    [InlineData("a\ttab")]
    public void APasswordThatIsEmptyOrHasAControlCharacterIsRefusedWithoutBeingRepeated(string password)
    {
        var refusal = Assert.Throws<ArgumentException>(() => SqlLinkRules.CheckPassword(new SqlSecret(password)));

        Assert.Equal(
            "The password must be 1 to 1000 characters and have no line break or other control character.",
            refusal.Message);
    }

    [Fact]
    public void TheLongestPasswordIsAcceptedAndALongerOneIsNot()
    {
        SqlLinkRules.CheckPassword(new SqlSecret(new string('p', SqlLinkRules.MaxPasswordLength)));

        Assert.Throws<ArgumentException>(
            () => SqlLinkRules.CheckPassword(new SqlSecret(new string('p', SqlLinkRules.MaxPasswordLength + 1))));
    }

    // A secret

    [Fact]
    public void ASecretGivesItsValueOnlyWhenAskedForIt()
    {
        var secret = new SqlSecret("s3cret-value");

        Assert.Equal("s3cret-value", secret.Reveal());
        Assert.Equal("***", secret.ToString());
        Assert.Equal("***", $"{secret}");
        Assert.DoesNotContain("s3cret-value", JsonSerializer.Serialize(secret));
    }

    [Fact]
    public void ACommandThatCarriesASecretCanBePrintedSerializedAndDescribedWithoutIt()
    {
        var create = new CreateLinkCommand(Link(), new SqlSecret("s3cret-value"));
        var change = new AlterLinkCommand(Link(), new SqlSecret("s3cret-value"));

        Assert.All(
            [
                create.ToString(),
                change.ToString(),
                JsonSerializer.Serialize(create),
                JsonSerializer.Serialize(change),
                SqlCommandDescriptions.Describe(create),
                SqlCommandDescriptions.Describe(change),
                new BatchCommand([create, change]).ToString(),
            ],
            text => Assert.DoesNotContain("s3cret-value", text));
    }

    // What a link command says it does

    [Fact]
    public void LinkCommandsAreDescribedByWhereTheLinkGoes()
    {
        var link = Link();

        Assert.Equal(
            "Create link connection_pg01 to a PostgreSQL server at db01.example.com:5432, database erp, as reader, " +
            "encrypted when the server offers it",
            SqlCommandDescriptions.Describe(new CreateLinkCommand(link, new SqlSecret("p"))));
        Assert.Equal(
            "Change link connection_pg01 to go to a PostgreSQL server at db01.example.com:5432, database erp, " +
            "as reader, encrypted when the server offers it, keeping its password",
            SqlCommandDescriptions.Describe(new AlterLinkCommand(link)));
        Assert.Equal(
            "Change link connection_pg01 to go to a PostgreSQL server at db01.example.com:5432, database erp, " +
            "as reader, always encrypted, with the server's certificate checked, with a new password",
            SqlCommandDescriptions.Describe(
                new AlterLinkCommand(link with { Encryption = SqlLinkEncryption.VerifyFull }, new SqlSecret("p"))));
        Assert.Equal(
            "Create link connection_pg01 to a PostgreSQL server at db01.example.com:5432, database erp, as reader, " +
            "always encrypted",
            SqlCommandDescriptions.Describe(
                new CreateLinkCommand(link with { Encryption = SqlLinkEncryption.Require }, new SqlSecret("p"))));
        Assert.Equal("Drop link connection_pg01 if it exists", SqlCommandDescriptions.Describe(new DropLinkCommand("connection_pg01")));
        Assert.Equal(
            "Install what a link to a PostgreSQL server needs",
            SqlCommandDescriptions.Describe(new EnableLinkKindCommand(SqlLinkKind.Postgres)));
    }
}
