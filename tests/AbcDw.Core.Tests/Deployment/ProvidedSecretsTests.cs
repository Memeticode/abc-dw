using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Deployment;

/// <summary>The secrets a deployment is given from outside: variables of the environment, and files in a folder.</summary>
public sealed class ProvidedSecretsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("abcdw-secrets-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void Write(string name, string text) => File.WriteAllText(Path.Combine(_folder, name), text);

    private static KeyValuePair<string, string>[] Variables(params (string Name, string Value)[] variables) =>
        variables.Select(variable => KeyValuePair.Create(variable.Name, variable.Value)).ToArray();

    [Fact]
    public void ADeploymentThatWasGivenNothingHasNoSecrets()
    {
        Assert.Empty(ProvidedSecrets.None.Names());
        Assert.Null(ProvidedSecrets.None.Find("erp_reader"));
        Assert.Null(ProvidedSecrets.None.Directory);
        Assert.Null(new ProvidedSecrets("  ").Directory);
    }

    [Fact]
    public void AVariableWhoseNameBeginsAsASecretsDoesIsOneUnderItsNameInSmallLetters()
    {
        var provided = new ProvidedSecrets(variables: Variables(
            ("ABCDW_SECRET_ERP_READER", "from the environment"),
            ("abcdw_secret_crm_reader", "whatever the capitals"),
            ("PATH", "/usr/bin"),
            ("ABCDW_SECRETS", "not one"),
            ("ABCDW_SECRET_", "no name"),
            ("ABCDW_SECRET_EMPTY", ""),
            ("ABCDW_SECRET_HAS-HYPHEN", "no name a secret can have")));

        Assert.Equal(["crm_reader", "erp_reader"], provided.Names());
        Assert.Equal("from the environment", provided.Find("erp_reader")!.Reveal());
        Assert.Equal("whatever the capitals", provided.Find("crm_reader")!.Reveal());
        Assert.Null(provided.Find("empty"));
        Assert.Null(provided.Find("path"));
        Assert.Null(provided.Find("ERP_READER"));
    }

    [Fact]
    public void AFileInTheFolderIsASecretUnderItsNameAndIsReadEachTimeItIsAskedFor()
    {
        Write("erp_reader", "first value\n");
        Write("with_windows_ending", "value\r\n");
        Write("keeps_inner_lines", "line one\nline two\n\n");
        Write("empty", "");
        Write("Readme.txt", "no secret: its name could not be one");
        Write("..data", "no secret");
        var provided = new ProvidedSecrets(_folder);

        Assert.Equal(_folder, provided.Directory);
        Assert.Equal(["erp_reader", "keeps_inner_lines", "with_windows_ending"], provided.Names());
        Assert.Equal("first value", provided.Find("erp_reader")!.Reveal());
        Assert.Equal("value", provided.Find("with_windows_ending")!.Reveal());

        // One line break at the end is the tool's that wrote the file. Any other is the secret's.
        Assert.Equal("line one\nline two\n", provided.Find("keeps_inner_lines")!.Reveal());
        Assert.Null(provided.Find("empty"));
        Assert.Null(provided.Find("Readme.txt"));

        // Given a new value while the host runs, it has it from then on.
        Write("erp_reader", "second value");
        Assert.Equal("second value", provided.Find("erp_reader")!.Reveal());
        File.Delete(Path.Combine(_folder, "erp_reader"));
        Assert.Null(provided.Find("erp_reader"));
        Assert.DoesNotContain("erp_reader", provided.Names());
    }

    [Fact]
    public void WhereThereIsBothAFileAndAVariableTheFileIsTheOne()
    {
        Write("erp_reader", "from the file");
        var provided = new ProvidedSecrets(_folder, Variables(
            ("ABCDW_SECRET_ERP_READER", "from the environment"), ("ABCDW_SECRET_ONLY_HERE", "variable")));

        Assert.Equal(["erp_reader", "only_here"], provided.Names());
        Assert.Equal("from the file", provided.Find("erp_reader")!.Reveal());
        Assert.Equal("variable", provided.Find("only_here")!.Reveal());
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("..")]
    [InlineData("sub/file")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("")]
    public void ANameThatCouldLeadOutOfTheFolderIsNoSecret(string name)
    {
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(_folder)!, "outside"), "not to be read");
        try
        {
            Assert.Null(new ProvidedSecrets(_folder).Find(name));
        }
        finally
        {
            File.Delete(Path.Combine(Path.GetDirectoryName(_folder)!, "outside"));
        }
    }

    [Fact]
    public void AFolderThatIsNotThereGivesNoSecrets()
    {
        var provided = new ProvidedSecrets(Path.Combine(_folder, "missing"));

        Assert.Empty(provided.Names());
        Assert.Null(provided.Find("erp_reader"));
    }
}
