using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Deployment;

/// <summary>What the name and the value of a secret must be.</summary>
public sealed class SecretRulesTests
{
    [Theory]
    [InlineData("erp_reader")]
    [InlineData("_internal")]
    [InlineData("s3")]
    public void ANameOfSmallLettersDigitsAndUnderscoresIsTaken(string name)
    {
        Assert.True(SecretRules.IsName(name));
        SecretRules.CheckName(name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Erp_Reader")]
    [InlineData("erp-reader")]
    [InlineData("erp reader")]
    [InlineData("1st")]
    [InlineData("a/b")]
    [InlineData("erp_reader\n")]
    [InlineData("a_name_that_is_longer_than_a_secret_s_name_is_allowed_to_be_x")]
    public void AnyOtherNameIsRefused(string name)
    {
        Assert.False(SecretRules.IsName(name));
        var refusal = Assert.Throws<ArgumentException>(() => SecretRules.CheckName(name));

        Assert.Equal(
            $"The secret name '{name}' must be 1 to 60 characters, start with a lower-case letter or underscore, " +
            "and contain only lower-case ASCII letters, digits, and underscores.",
            refusal.Message);
    }

    [Fact]
    public void ASecretIsOneToEightThousandCharactersAndTheRefusalOfAnotherDoesNotRepeatIt()
    {
        SecretRules.CheckValue(new SqlSecret("p"));
        SecretRules.CheckValue(new SqlSecret(new string('x', SecretRules.MaxValueLength)));
        SecretRules.CheckValue(new SqlSecret("with spaces, line\nbreaks, and 市場"));
        Assert.Equal(60, SecretRules.MaxNameLength);
        Assert.Equal(8000, SecretRules.MaxValueLength);

        foreach (var secret in new[] { "", new string('x', SecretRules.MaxValueLength + 1), "has a null\0character" })
        {
            var refusal = Assert.Throws<ArgumentException>(() => SecretRules.CheckValue(new SqlSecret(secret)));

            Assert.Equal("A secret must be 1 to 8000 characters and hold no null character.", refusal.Message);
        }
    }
}
