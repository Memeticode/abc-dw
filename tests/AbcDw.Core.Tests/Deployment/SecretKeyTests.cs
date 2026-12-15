using System.Security.Cryptography;
using System.Text;
using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Deployment;

/// <summary>The key a deployment encrypts its secrets with: what it makes of a secret, and what opens that again.</summary>
public sealed class SecretKeyTests
{
    private static readonly SecretKey Key = SecretKey.Create();

    [Theory]
    [InlineData("s3cret")]
    [InlineData("p")]
    [InlineData("pässwörd with spaces, 市場 and a \"quote\"")]
    [InlineData("line one\nline two\r\n-----END PRIVATE KEY-----\n")]
    public void WhatIsSealedIsOpenedAgainWithTheKeyUnderTheName(string secret)
    {
        var kept = Key.Seal("erp_reader", new SqlSecret(secret));

        Assert.Equal(secret, Key.Open("erp_reader", kept).Reveal());
    }

    [Fact]
    public void WhatIsKeptOfASecretDoesNotHoldItAndIsNeverTheSameTwice()
    {
        const string secret = "the-same-secret-every-time";
        var plain = Encoding.UTF8.GetBytes(secret);

        var one = Key.Seal("erp_reader", new SqlSecret(secret));
        var other = Key.Seal("erp_reader", new SqlSecret(secret));

        Assert.Equal(-1, one.AsSpan().IndexOf(plain));
        Assert.DoesNotContain(secret, Encoding.UTF8.GetString(one));
        Assert.NotEqual(one, other);

        // A number that is used once, what proves it was not changed, and then the secret itself, encrypted.
        Assert.Equal(12 + 16 + plain.Length, one.Length);
    }

    [Fact]
    public void WhatWasSealedUnderOneNameIsNotOpenedUnderAnother()
    {
        var kept = Key.Seal("erp_reader", new SqlSecret("s3cret"));

        Assert.ThrowsAny<CryptographicException>(() => Key.Open("crm_reader", kept));
        Assert.ThrowsAny<CryptographicException>(() => Key.Open("erp_reader ", kept));
    }

    [Fact]
    public void WhatWasChangedOrSealedWithAnotherKeyIsNotOpened()
    {
        var kept = Key.Seal("erp_reader", new SqlSecret("s3cret"));

        Assert.ThrowsAny<CryptographicException>(() => SecretKey.Create().Open("erp_reader", kept));
        for (var at = 0; at < kept.Length; at++)
        {
            var changed = (byte[])kept.Clone();
            changed[at] ^= 0x01;
            Assert.ThrowsAny<CryptographicException>(() => Key.Open("erp_reader", changed));
        }

        Assert.ThrowsAny<CryptographicException>(() => Key.Open("erp_reader", kept.AsSpan(0, 20)));
        Assert.ThrowsAny<CryptographicException>(() => Key.Open("erp_reader", []));
    }

    [Fact]
    public void AKeyIsToldFromAnotherByAnIdThatSaysNothingOfIt()
    {
        var bytes = RandomNumberGenerator.GetBytes(SecretKey.Length);
        var key = new SecretKey(bytes);

        Assert.Matches("^[0-9a-f]{16}$", key.Id);
        Assert.Equal(key.Id, new SecretKey(bytes).Id);
        Assert.NotEqual(key.Id, SecretKey.Create().Id);
        Assert.Equal($"key {key.Id}", key.ToString());
        Assert.DoesNotContain(key.ToBase64(), key.ToString());
        Assert.DoesNotContain(key.Id, Convert.ToHexStringLower(bytes));
    }

    [Fact]
    public void AKeyIsReadAsItIsSetAndTheSameKeyOpensWhatItSealed()
    {
        var text = Key.ToBase64();

        Assert.Equal(44, text.Length);
        var read = SecretKey.Parse($"  {text}\r\n");
        Assert.Equal(Key.Id, read.Id);
        Assert.Equal("s3cret", read.Open("erp_reader", Key.Seal("erp_reader", new SqlSecret("s3cret"))).Reveal());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64 at all!")]
    [InlineData("c2hvcnQ=")]
    [InlineData("QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVowMTIzNDU2Nzg5QUJDREVGR0g=")]
    public void WhatIsNoKeyIsRefusedWithoutBeingRepeated(string text)
    {
        var refusal = Assert.Throws<FormatException>(() => SecretKey.Parse(text));

        Assert.Equal(
            "The key that secrets are encrypted with is 32 random bytes written as base64, which is 44 characters. " +
            "What was set is not that.",
            refusal.Message);
        Assert.Throws<ArgumentException>(() => new SecretKey(new byte[31]));
    }
}
