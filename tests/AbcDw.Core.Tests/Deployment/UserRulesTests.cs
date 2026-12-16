using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Deployment;

/// <summary>What the name and the password of a user must be, and what a role is enough for.</summary>
public sealed class UserRulesTests
{
    [Theory]
    [InlineData("ana")]
    [InlineData("ana.lima")]
    [InlineData("ana_lima-2")]
    [InlineData("ana@example.com")]
    [InlineData("7of9")]
    public void ANameOfSmallLettersDigitsAndAFewMarksIsTaken(string name)
    {
        Assert.True(UserRules.IsName(name));
        UserRules.CheckName(name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ana")]
    [InlineData("ana lima")]
    [InlineData(".ana")]
    [InlineData("@ana")]
    [InlineData("ana\\lima")]
    [InlineData("ana/lima")]
    [InlineData("ana\n")]
    [InlineData("añá")]
    public void AnyOtherNameIsRefused(string name)
    {
        Assert.False(UserRules.IsName(name));
        var refusal = Assert.Throws<ArgumentException>(() => UserRules.CheckName(name));

        Assert.Equal(
            $"The user name '{name}' must be 1 to 100 characters, start with a lower-case letter or a digit, and " +
            "contain only lower-case ASCII letters, digits, and the characters . _ - @",
            refusal.Message);
    }

    [Fact]
    public void ANameIsAtMostAHundredCharacters()
    {
        Assert.True(UserRules.IsName(new string('a', 100)));
        Assert.False(UserRules.IsName(new string('a', 101)));
        Assert.False(UserRules.IsName(null));
    }

    [Theory]
    [InlineData("Ana", "ana")]
    [InlineData("  ana@Example.COM ", "ana@example.com")]
    [InlineData(null, "")]
    public void ANameThatIsTypedIsLookedForWithoutItsCapitalsAndTheBlanksAroundIt(string? typed, string name) =>
        Assert.Equal(name, UserRules.NameAsTyped(typed));

    [Fact]
    public void APasswordIsTwelveToTwoHundredCharactersOfAnyKind()
    {
        UserRules.CheckPassword("ana", new SqlSecret("twelve chars"));
        UserRules.CheckPassword("ana", new SqlSecret(new string('x', 200)));
        UserRules.CheckPassword("ana", new SqlSecret("correct horse battery staple 市場 ✓"));
        Assert.Equal((12, 200), (UserRules.MinPasswordLength, UserRules.MaxPasswordLength));
    }

    [Theory]
    [InlineData("")]
    [InlineData("eleven char")]
    [InlineData("a password with a null \0 in it")]
    public void AnyOtherPasswordIsRefusedWithoutRepeatingIt(string password)
    {
        var refusal = Assert.Throws<ArgumentException>(() => UserRules.CheckPassword("ana", new SqlSecret(password)));

        Assert.Equal("A password must be 12 to 200 characters. A few words in a row make a good one.", refusal.Message);
        Assert.Throws<ArgumentException>(() => UserRules.CheckPassword("ana", new SqlSecret(new string('x', 201))));
    }

    [Theory]
    [InlineData("ana.lima@example.com")]
    [InlineData("ANA.LIMA@EXAMPLE.COM")]
    [InlineData(" ana.lima@example.com ")]
    public void APasswordIsNotTheNameOfItsUser(string password)
    {
        var refusal = Assert.Throws<ArgumentException>(
            () => UserRules.CheckPassword("ana.lima@example.com", new SqlSecret(password)));

        Assert.Equal("A password cannot be the name of its user.", refusal.Message);
    }

    [Fact]
    public void EachRoleIsEnoughForWhatAsksForALesserOne()
    {
        Assert.True(UserRole.Consumer < UserRole.Engineer);
        Assert.True(UserRole.Engineer < UserRole.Administrator);
        Assert.Equal(["Consumer", "Engineer", "Administrator"], Enum.GetNames<UserRole>());
    }
}
