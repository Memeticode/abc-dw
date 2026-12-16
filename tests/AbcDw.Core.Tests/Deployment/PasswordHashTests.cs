using System.Security.Cryptography;
using System.Text;
using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Deployment;

/// <summary>What is kept of a password in place of the password.</summary>
public sealed class PasswordHashTests
{
    private static readonly SqlSecret Password = new("correct horse battery staple");

    /// <summary>A hash as an earlier version would have made it: the same way, worked through fewer times.</summary>
    private static string MadeWith(int iterations, SqlSecret password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password.Reveal()), salt, iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    [Fact]
    public void AHashSaysHowItWasMadeAndIsNotThePassword()
    {
        var hash = PasswordHash.Of(Password);

        var parts = hash.Split('$');
        Assert.Equal(4, parts.Length);
        Assert.Equal(("pbkdf2-sha256", "600000"), (parts[0], parts[1]));
        Assert.Equal(16, Convert.FromBase64String(parts[2]).Length);
        Assert.Equal(32, Convert.FromBase64String(parts[3]).Length);
        Assert.DoesNotContain(Password.Reveal(), hash);
        Assert.True(hash.Length <= PasswordHash.MaxLength);
        Assert.True(PasswordHash.IsCurrent(hash));
    }

    [Fact]
    public void AHashIsOfItsPasswordAndOfNoOther()
    {
        var hash = PasswordHash.Of(Password);

        Assert.True(PasswordHash.Matches(hash, Password));
        Assert.False(PasswordHash.Matches(hash, new SqlSecret("correct horse battery stapl")));
        Assert.False(PasswordHash.Matches(hash, new SqlSecret("Correct horse battery staple")));
        Assert.False(PasswordHash.Matches(hash, new SqlSecret("")));
    }

    [Fact]
    public void TwoHashesOfOnePasswordDifferSoThatNobodyCanTellTwoUsersHaveTheSame()
    {
        var first = PasswordHash.Of(Password);
        var second = PasswordHash.Of(Password);

        Assert.NotEqual(first, second);
        Assert.True(PasswordHash.Matches(first, Password));
        Assert.True(PasswordHash.Matches(second, Password));
    }

    [Fact]
    public void AHashThatWasWorkedThroughFewerTimesIsStillCheckedAndToldFromOneMadeNow()
    {
        var earlier = MadeWith(1000, Password);

        Assert.True(PasswordHash.Matches(earlier, Password));
        Assert.False(PasswordHash.Matches(earlier, new SqlSecret("another password altogether")));
        Assert.False(PasswordHash.IsCurrent(earlier));
    }

    [Theory]
    [InlineData("")]
    [InlineData("correct horse battery staple")]
    [InlineData("pbkdf2-sha256$600000$only-three-parts")]
    [InlineData("bcrypt$600000$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("pbkdf2-sha256$0$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("pbkdf2-sha256$-5$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("pbkdf2-sha256$99999999999$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("pbkdf2-sha256$600000$not base64!$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("pbkdf2-sha256$600000$$")]
    public void WhatIsNoHashIsTheHashOfNoPassword(string hash)
    {
        Assert.False(PasswordHash.Matches(hash, Password));
        Assert.False(PasswordHash.Matches(hash, new SqlSecret("")));
        Assert.False(PasswordHash.IsCurrent(hash));
    }
}
