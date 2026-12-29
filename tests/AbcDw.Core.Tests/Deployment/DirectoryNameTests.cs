using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace AbcDw.Core.Tests.Deployment;

/// <summary>
/// Which names a directory is asked about, and which names are counted as one where wrong
/// passwords are counted. The last tests hold both against Windows itself, which compares
/// names for a domain controller: no two names that Windows takes for one are counted apart.
/// </summary>
public sealed class DirectoryNameTests
{
    private const string OnlyOnWindows = "Windows compares names for a domain controller, and only Windows says how.";

    private const string OnlyWithCharacters =
        "This host is run without what its operating system knows of characters, and asks a directory about names in ASCII alone.";

    /// <summary>
    /// Whether this host can take a letter apart from its accents. One that is run without
    /// what its operating system knows of characters cannot, and asks about names in ASCII
    /// alone: the tests of other names are for a host that can.
    /// </summary>
    private static readonly bool HostKnowsCharacters = "\u00C1".Normalize(NormalizationForm.FormKD).Length == 2;

    /// <summary>Every character a name can hold that a directory is asked about.</summary>
    private static readonly char[] Known =
        [.. Enumerable.Range(0, char.MaxValue + 1).Select(code => (char)code).Where(each => each is not ('\\' or ' ') && DirectoryName.IsAskedAbout($"{each}"))];

    [Theory]
    [InlineData("ana")]
    [InlineData("  ana  ")]
    [InlineData("ANA")]
    [InlineData("ana@contoso.local")]
    [InlineData(@"CONTOSO\ana")]
    [InlineData(@"contoso.local\ana")]
    [InlineData("ana.b-c_d'e")]
    [InlineData("svc etl$")]
    [InlineData("jos\u00E9")] // Jose with an accent.
    [InlineData("m\u00FCller@firma.example")] // Mueller with an umlaut.
    [InlineData("\u0141ukasz")] // Lukasz with a stroke through the L.
    [InlineData("nguy\u1EC5n")] // Nguyen, as Vietnamese writes it.
    [InlineData("\u0391\u03BD\u03BD\u03B1")] // Anna in Greek.
    [InlineData("\u0438\u0432\u0430\u043D")] // Ivan in Cyrillic.
    [InlineData("\u0561\u0576\u056B")] // Ani in Armenian.
    [InlineData("\u05D3\u05E0\u05D4")] // Dana in Hebrew.
    [InlineData("\u0623\u062D\u0645\u062F")] // Ahmad in Arabic.
    [InlineData("\u3084\u307E\u3060")] // Yamada in hiragana.
    [InlineData("\u30E4\u30DE\u30C0")] // Yamada in katakana.
    [InlineData("\u5C71\u7530")] // Yamada in Chinese characters.
    [InlineData("\uAE40\uBBFC")] // Kim Min in Korean.
    [InlineData("\uFF41\uFF4E\uFF41\uFF11")] // ana1 drawn wide.
    public void ADirectoryIsAskedAboutAnAccountNameWithItsDomainOrWithout(string typed)
    {
        Assert.SkipUnless(HostKnowsCharacters || Ascii.IsValid(typed), OnlyWithCharacters);
        Assert.True(DirectoryName.IsAskedAbout(typed));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("CN=ana,CN=Users,DC=contoso,DC=local")] // Where her entry is.
    [InlineData(@"CN=an\61,CN=Users,DC=contoso,DC=local")] // The same, with a letter written as its number.
    [InlineData("<GUID=4f0c7b9e-6d1f-4a57-9a50-1f3a2b6c7d8e>")] // The ID of her entry.
    [InlineData("<SID=S-1-5-21-1004336348-1177238915-682003330-1104>")] // Her ID among those who are given rights.
    [InlineData("contoso.local/Users/ana")] // Where her entry is, as a path.
    [InlineData("HOST/pc17.contoso.local")] // A service.
    [InlineData(@"CONTOSO\ana\b")]
    [InlineData(@"\\ana")]
    [InlineData("ana\nben")]
    [InlineData("ana\0")]
    [InlineData("ana\u007F")]
    public void ADirectoryIsNotAskedAboutANameThatIsNoAccountName(string? typed)
    {
        Assert.False(DirectoryName.IsAskedAbout(typed));
    }

    [Theory]
    [InlineData("a\u00ADna")] // A hyphen that is shown only where a line breaks: Windows takes this for ana.
    [InlineData("a\u200Bna")] // A blank of no width.
    [InlineData("a\u200Dna")] // What joins two characters.
    [InlineData("ana\uFEFF")] // What says in which order bytes come.
    [InlineData("ana\u0301")] // An accent on its own, after the letter.
    [InlineData("ana\u00A0b")] // A blank that no line breaks at.
    [InlineData("an\u0251")] // A letter of the alphabet that writes sounds.
    [InlineData("ana\u1C90")] // A Georgian capital of 2018, which a domain controller of before does not know.
    [InlineData("ana\uA74F")] // Two O drawn as one, of 2008.
    [InlineData("\U0001F600")] // A face.
    [InlineData("ana\uFF20contoso.local")] // The sign for at, drawn wide.
    [InlineData("CN\uFF1Dana")] // The sign for equals, drawn wide.
    [InlineData("\u0E01\u0E38\u0E49\u0E07")] // Thai, whose vowels Windows puts in another order to compare.
    [InlineData("\u30B5\u30FC\u30D0")] // Katakana with the mark that lengthens a sound, which Windows compares as the sound before it.
    [InlineData("an\u00D7")] // The sign for times.
    public void ADirectoryIsNotAskedAboutANameInCharactersWhoseComparisonIsNotKnown(string typed)
    {
        Assert.False(DirectoryName.IsAskedAbout(typed));
    }

    [Fact]
    public void ADirectoryIsNotAskedAboutWhatIsNoText()
    {
        // Half of a character that is written as two.
        Assert.False(DirectoryName.IsAskedAbout("ana\uD83D"));
        Assert.False(DirectoryName.IsAskedAbout("\uDE00ana"));
    }

    [Fact]
    public void AHostThatKnowsNoCharactersButThoseOfAsciiAsksAboutNoNameThatHoldsAnother()
    {
        // It could not tell that a name with an accent is the name without it, so such a name is not asked about.
        // What such a host answers can be asked of any host, so this is held on every one.
        Assert.True(DirectoryName.IsAskedAboutInAsciiAlone("ana"));
        Assert.True(DirectoryName.IsAskedAboutInAsciiAlone(@"CONTOSO\ana"));
        Assert.True(DirectoryName.IsAskedAboutInAsciiAlone("ana@contoso.local"));
        Assert.False(DirectoryName.IsAskedAboutInAsciiAlone("an\u00E1"));
        Assert.False(DirectoryName.IsAskedAboutInAsciiAlone("\uFF41\uFF4E\uFF41"));
        Assert.False(DirectoryName.IsAskedAboutInAsciiAlone("CN=ana"));

        var asked = Enumerable.Range(0, char.MaxValue + 1)
            .Select(code => (char)code)
            .Where(each => each is not ('\\' or ' ') && DirectoryName.IsAskedAboutInAsciiAlone($"{each}"))
            .ToArray();
        Assert.All(asked, each => Assert.True(char.IsAscii(each)));
        Assert.True(asked.Length > 80, $"Only {asked.Length} characters were looked at.");

        // And this host asks about a name outside ASCII exactly when it is one that knows characters.
        Assert.Equal(HostKnowsCharacters, DirectoryName.IsAskedAbout("an\u00E1"));
        Assert.Equal(HostKnowsCharacters, Known.Any(each => !char.IsAscii(each)));
    }

    [Fact]
    public void ANameIsAskedAboutUpToItsLongest()
    {
        Assert.True(DirectoryName.IsAskedAbout(new string('a', DirectoryName.MaxLength)));
        Assert.True(DirectoryName.IsAskedAbout($"  {new string('a', DirectoryName.MaxLength)}  "));
        Assert.False(DirectoryName.IsAskedAbout(new string('a', DirectoryName.MaxLength + 1)));
        Assert.Equal(256, DirectoryName.MaxLength);
    }

    [Theory]
    [InlineData("ana", "ana")]
    [InlineData(" ana ", "ana")]
    [InlineData(@"CONTOSO\ana", "ana")]
    [InlineData(@"CONTOSO\ ana ", "ana")]
    [InlineData("ana@contoso.local", "ana")]
    [InlineData("Ana.B@contoso.local", "Ana.B")]
    [InlineData(@"CONTOSO\ana@b", "ana@b")]
    [InlineData("@contoso.local", "@contoso.local")]
    [InlineData("", "")]
    public void TheAccountIsWhatANameIsWithoutItsDomain(string name, string account)
    {
        Assert.Equal(account, DirectoryName.AccountOf(name));
    }

    [Theory]
    [InlineData("ana", "ANA")]
    [InlineData("ana", " ana ")]
    [InlineData("ana", @"CONTOSO\ana")]
    [InlineData("ana", @"contoso.local\ANA")]
    [InlineData("ana", "ana@contoso.local")]
    [InlineData("ana", "Ana@CONTOSO")]
    [InlineData("svc etl", "svc  etl")] // Two blanks for one.
    [InlineData("svc etl", "SVC ETL @contoso.local")]
    [InlineData("ana", "an\u00E1")] // An accent.
    [InlineData("ana", "\u00C3n\u00E4")] // Two others.
    [InlineData("ana", "\uFF41\uFF2E\uFF41")] // Drawn wide.
    [InlineData("ana1", "\uFF41\uFF4E\uFF41\uFF11")]
    [InlineData("strasse", "stra\u00DFe")] // Sharp S is two S.
    [InlineData("aeon", "\u00C6on")] // A and E drawn as one.
    [InlineData("oeuvre", "\u0153uvre")] // O and E drawn as one.
    [InlineData("thor", "\u00DE\u00F3r")] // Thorn is T and H.
    [InlineData("ore", "\u00D8re")] // O with a stroke.
    [InlineData("dorde", "\u0110or\u0111e")] // D with a stroke.
    [InlineData("edda", "e\u00F0\u00D0a")] // Eth.
    [InlineData("lukasz", "\u0141uka\u015Bz")] // L with a stroke.
    [InlineData("hal", "\u0126a\u0142")] // H with a stroke.
    [InlineData("ijs", "\u0133s")] // I and J drawn as one.
    [InlineData("nguyen", "Nguy\u1EC5n")]
    [InlineData("istanbul", "\u0130stanbul")] // I with a dot above.
    [InlineData("isik", "\u0131\u015F\u0131k")] // I without a dot.
    [InlineData("stefan", "\u0218tefan")] // S with a comma below.
    [InlineData("\u03B1\u03BD\u03BD\u03B1", "\u0386\u03BD\u03BD\u03B1")] // Anna in Greek, with and without the accent.
    [InlineData("\u03BF\u03B4\u03BF\u03C3", "\u039F\u0394\u039F\u03A3")] // A Greek word that ends in S, in capitals.
    [InlineData("\u03BF\u03B4\u03BF\u03C3", "\u03BF\u03B4\u03BF\u03C2")] // The same with the S a word ends in.
    [InlineData("\u0435\u043B\u043A\u0430", "\u0401\u043B\u043A\u0430")] // Cyrillic E with two dots.
    [InlineData("\u0438\u043E\u0433\u0430", "\u0419\u043E\u0433\u0430")] // Cyrillic I with a breve.
    [InlineData("\u0456\u0432\u0430\u043D", "\u0407\u0432\u0430\u043D")] // Ukrainian I with two dots.
    [InlineData("\u0561\u0576\u056B", "\u0531\u0546\u053B")] // Armenian in capitals.
    [InlineData("\u05E9\u05DC\u05D5\u05DE", "\u05E9\u05DC\u05D5\u05DD")] // Hebrew with the M a word ends in.
    [InlineData("\u0627\u062D\u0645\u062F", "\u0623\u062D\u0645\u062F")] // Arabic A with and without the sign above it.
    [InlineData("\u304B\u3064\u3053\u3046", "\u30AC\u30C3\u30B3\u30A6")] // Hiragana, and katakana with a voiced and a small one.
    [InlineData("\u3084\u307E\u305F", "\u30E4\u30DE\u30C0")] // Yamada with and without the mark for a voiced sound.
    public void NamesADomainControllerTakesForOneAreCountedAsOne(string name, string written)
    {
        Assert.SkipUnless(HostKnowsCharacters || Ascii.IsValid(written), OnlyWithCharacters);
        Assert.Equal(DirectoryName.CountedAs(name), DirectoryName.CountedAs(written));
    }

    [Theory]
    [InlineData("ana", "anna")]
    [InlineData("ana", "ana1")]
    [InlineData("ana", "ben")]
    [InlineData("ana.b", "anab")]
    [InlineData("ana-b", "ana_b")]
    [InlineData("ana", "\u0430\u043D\u0430")] // Cyrillic letters that look the same.
    [InlineData("\u5C71\u7530", "\u5C71\u672C")] // Yamada and Yamamoto.
    [InlineData("\uAE40\uBBFC", "\uAE40\uBBF8")] // Two Korean syllables that end otherwise.
    public void NamesADomainControllerTellsApartAreCountedApart(string name, string other)
    {
        Assert.NotEqual(DirectoryName.CountedAs(name), DirectoryName.CountedAs(other));
    }

    [Fact]
    public void WhatIsNoTextIsCountedAsWell()
    {
        // Never asked about, and still counted as something, by whoever counts before asking.
        Assert.Equal("", DirectoryName.CountedAs(null));
        Assert.Equal("", DirectoryName.CountedAs("   "));
        Assert.Equal("ANA", DirectoryName.CountedAs("ana\uD83D"));
        Assert.Equal("CN=ANA,CN=USERS", DirectoryName.CountedAs("CN=ana,CN=Users"));
        Assert.Equal("ANA", DirectoryName.CountedAs("a\u00ADn\u200Ba\u2060"));
    }

    [Fact]
    public void WindowsHasAPlaceForEveryCharacterAnAskedNameCanHold()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), OnlyOnWindows);
        AssertWindowsCompares();

        // A character Windows has no place for is not there at all to it: with one, a name would be the same name.
        var withAna = AsWindowsComparesIt("ana");
        var ignored = Known.Where(each => AsWindowsComparesIt($"an{each}a") == withAna).Select(Shown).ToArray();
        Assert.Empty(ignored);
        Assert.True(Known.Length > (HostKnowsCharacters ? 30_000 : 80), $"Only {Known.Length} characters were looked at.");
    }

    [Fact]
    public void WindowsTakesNoTwoNamesForOneThatAreCountedApart()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), OnlyOnWindows);
        AssertWindowsCompares();

        // Each character by itself, and every text of one to three letters and digits of ASCII, which is what
        // Windows takes many a letter for.
        var texts = Known.Select(each => $"{each}").ToList();
        const string Plain = "abcdefghijklmnopqrstuvwxyz0123456789";
        texts.AddRange(from first in Plain from second in Plain select $"{first}{second}");
        texts.AddRange(from first in Plain from second in Plain from third in Plain select $"{first}{second}{third}");

        // Every two characters side by side, of one for each that is counted in a way of its own: of the
        // Chinese characters and the Korean syllables, which are all counted as themselves, a few.
        var one = Known
            .Where(each => each is < '\u4E00' or > '\uD7A3' || each % 499 == 0)
            .GroupBy(each => DirectoryName.CountedAs($"{each}"))
            .Select(counted => counted.First())
            .ToArray();
        texts.AddRange(from first in one from second in one select $"{first}{second}");

        // Whatever Windows takes for one is counted as one.
        var apart = texts
            .GroupBy(AsWindowsComparesIt)
            .Where(same => same.Select(Counted).Distinct().Count() > 1)
            .Select(same => string.Join(" = ", same.Take(6).Select(text => $"{Shown(text)} counted as {Shown(Counted(text))}")))
            .ToArray();
        Assert.True(apart.Length == 0, $"Windows takes these for one, and they are counted apart:\n{string.Join("\n", apart.Take(40))}");

        // And two characters side by side are to Windows what each is by itself, one after the other: no two
        // make something of their own that a third could be taken for, so what holds for two holds for a name.
        var alone = one.ToDictionary(each => each, each => PlaceOf(AsWindowsComparesIt($"{each}")));
        var together = (
            from first in one
            from second in one
            where PlaceOf(AsWindowsComparesIt($"{first}{second}")) != alone[first] + alone[second]
            select Shown($"{first}{second}")).ToArray();
        Assert.True(together.Length == 0, $"Windows compares these as something else than their characters side by side:\n{string.Join(" ", together.Take(80))}");
        Assert.True(one.Length > (HostKnowsCharacters ? 300 : 60), $"Only {one.Length} characters were put side by side.");
    }

    /// <summary>What a text is counted as, when it is the account of a name.</summary>
    private static string Counted(string text) => DirectoryName.CountedAs($@"d\{text}");

    /// <summary>Checks that Windows was asked in a way that it answers: it takes capitals and accents for nothing, and letters for something.</summary>
    private static void AssertWindowsCompares()
    {
        Assert.Equal(AsWindowsComparesIt("ana"), AsWindowsComparesIt("AN\u00C1"));
        Assert.Equal(AsWindowsComparesIt("strasse"), AsWindowsComparesIt("stra\u00DFe"));
        Assert.Equal(AsWindowsComparesIt("ana"), AsWindowsComparesIt("a\u00ADna"));
        Assert.NotEqual(AsWindowsComparesIt("ana"), AsWindowsComparesIt("anb"));
        Assert.NotEqual(AsWindowsComparesIt("ana"), AsWindowsComparesIt("an"));
    }

    private static string Shown(char character) => Shown($"{character}");

    private static string Shown(string text) => string.Concat(text.Select(each => each is > ' ' and < '\u007F' ? $"{each}" : $"\\u{(int)each:X4}"));

    /// <summary>The part of what Windows makes of a text that says which letters it holds, in order.</summary>
    private static string PlaceOf(string made)
    {
        // Written as two digits a byte: the part ends before the first byte that is 01.
        for (var at = 0; at + 1 < made.Length; at += 2)
        {
            if (made[at] == '0' && made[at + 1] == '1')
            {
                return made[..at];
            }
        }

        return made;
    }

    /// <summary>
    /// What Windows makes of a text to compare it as a domain controller compares a name: in
    /// the way of the United States, without regard to capitals, to accents, to the kind of
    /// kana, or to width, and with punctuation as characters like any other. Two texts are
    /// the same to it when what it makes of them is the same.
    /// </summary>
    private static string AsWindowsComparesIt(string text)
    {
        const uint SortKey = 0x400, IgnoreCase = 0x1, IgnoreNonSpace = 0x2, IgnoreKanaType = 0x10000, IgnoreWidth = 0x20000, StringSort = 0x1000;
        var made = new byte[64 + (text.Length * 16)];
        var length = LCMapStringEx(
            "en-US", SortKey | IgnoreCase | IgnoreNonSpace | IgnoreKanaType | IgnoreWidth | StringSort, text, text.Length, made, made.Length, 0, 0, 0);
        Assert.True(length > 0, $"Windows made nothing of '{Shown(text)}' (error {Marshal.GetLastWin32Error()}).");
        return Convert.ToHexString(made, 0, length);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int LCMapStringEx(
        string locale, uint flags, string source, int sourceLength, [Out] byte[] made, int madeLength, nint version, nint reserved, nint sortHandle);
}
