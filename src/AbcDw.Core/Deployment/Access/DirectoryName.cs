using System.Globalization;
using System.Text;

namespace AbcDw;

/// <summary>
/// What is known of a name that someone types to sign in at an Active Directory domain,
/// before its directory is asked: whether the directory is asked about the name at all, which
/// account it names, and what the name is counted as where wrong passwords are counted.
/// </summary>
/// <remarks>
/// <para>
/// A domain controller takes one account under many names. It takes it by where its entry is
/// in the directory and by the IDs of that entry, which can be written in ways without
/// number. And it compares names as Windows compares text: without regard to capitals, to
/// accents, or to how wide a character is drawn, so that <c>ANA</c>, <c>an&#225;</c>, and
/// <c>&#65345;&#65358;&#65345;</c> are all <c>ana</c> to it and <c>&#223;</c> is <c>ss</c>,
/// and a character its tables do not know is not there at all to it. Whoever counts wrong
/// passwords by the name that was typed has to take the same names for one. Otherwise the
/// count is got round by writing the name another way each time.
/// </para>
/// <para>
/// So a directory is asked about a name only when the name is an account name, with its
/// domain or without (<c>ana</c>, <c>ana@contoso.local</c>, <c>CONTOSO\ana</c>), and is
/// written in characters of which it is known how a domain controller compares them: the
/// characters of ASCII, and those letters of the Latin, Greek, Cyrillic, Armenian, Hebrew,
/// and Arabic alphabets, Japanese kana, Chinese characters, and Korean syllables that
/// computers have had for decades, so that every version of Windows knows them. Any other
/// name is answered as a wrong one is, without the directory being asked. And two names are
/// counted as one whenever a domain controller takes them for one, which the tests hold
/// against the tables of Windows itself.
/// </para>
/// </remarks>
public static class DirectoryName
{
    /// <summary>The longest name a directory is asked about.</summary>
    public const int MaxLength = 256;

    /// <summary>
    /// Whether this host can take a letter apart from its accents, for which it goes by what
    /// its operating system knows of characters. A host that is run without that knowledge
    /// takes every character for one of its own, so it asks a directory about no name that
    /// holds a character outside ASCII.
    /// </summary>
    private static readonly bool TakesLettersApart = TakesApart();

    /// <summary>
    /// Whether a directory is asked about a name: 1 to <see cref="MaxLength"/> characters
    /// between the blanks around it, each of them one whose comparison by a domain controller
    /// is known, with no more than one <c>\</c>, which ends a domain, and with neither
    /// <c>=</c> nor <c>/</c>, which only a name has that says where an entry is or what its
    /// ID is.
    /// </summary>
    public static bool IsAskedAbout(string? typed) => IsAskedAbout(typed, TakesLettersApart);

    /// <summary>
    /// Whether a host that cannot take a letter apart from its accents asks a directory about
    /// a name: as <see cref="IsAskedAbout(string?)"/> says, and in the characters of ASCII
    /// alone. It is what every host answers that is run without what its operating system
    /// knows of characters, and can be asked of any host.
    /// </summary>
    public static bool IsAskedAboutInAsciiAlone(string? typed) => IsAskedAbout(typed, takesLettersApart: false);

    private static bool IsAskedAbout(string? typed, bool takesLettersApart)
    {
        var name = (typed ?? "").Trim();
        if (name.Length is 0 or > MaxLength)
        {
            return false;
        }

        var domains = 0;
        foreach (var character in name)
        {
            if (character is '=' or '/' || !IsKnown(character, takesLettersApart))
            {
                return false;
            }

            if (character == '\\')
            {
                domains++;
            }
        }

        return domains <= 1;
    }

    /// <summary>
    /// The account in a name that may say its domain too: <c>ana</c> of <c>CONTOSO\ana</c> and
    /// of <c>ana@contoso.local</c>.
    /// </summary>
    public static string AccountOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var afterDomain = name.LastIndexOf('\\');
        if (afterDomain >= 0)
        {
            return name[(afterDomain + 1)..].Trim();
        }

        var beforeDomain = name.IndexOf('@');
        return (beforeDomain > 0 ? name[..beforeDomain] : name).Trim();
    }

    /// <summary>
    /// What a name is counted as: its account, without what a domain controller does not tell
    /// names apart by. Two names a directory is asked about that a domain controller takes for
    /// one are counted as one. Names it tells apart can be counted as one too, where they
    /// differ by no more than a letter's form, or by blanks, which a directory may take any
    /// number of for one.
    /// </summary>
    public static string CountedAs(string? typed)
    {
        var account = AccountOf(typed ?? "");
        var counted = new StringBuilder(account.Length);
        foreach (var character in Apart(account))
        {
            Count(counted, character);
        }

        return counted.ToString();
    }

    private static bool TakesApart()
    {
        try
        {
            // A with an accent, A drawn wide, a voiced kana, and an Arabic A with a sign above it.
            return "\u00C1\uFF21\u30AC\u0623".Normalize(NormalizationForm.FormKD) == "A\u0301A\u30AB\u3099\u0627\u0654";
        }
        catch (Exception unknown) when (unknown is ArgumentException or PlatformNotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>A name with each letter apart from its accents, and each character that is another one drawn otherwise as that one.</summary>
    private static string Apart(string account)
    {
        try
        {
            return account.Normalize(NormalizationForm.FormKD);
        }
        catch (ArgumentException)
        {
            // Half of a pair of characters, which is no text: nothing a directory is asked about.
            return account;
        }
    }

    private static void Count(StringBuilder counted, char character)
    {
        if (character < '\u0080')
        {
            if (character != ' ')
            {
                counted.Append(char.ToUpperInvariant(character));
            }

            return;
        }

        switch (CharUnicodeInfo.GetUnicodeCategory(character))
        {
            // An accent, or what stands for one: a domain controller does not look at it.
            case UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
                or UnicodeCategory.ModifierLetter:
                return;

            case UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
                or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber:
                break;

            // What is left of a letter that is drawn with a dot beside it, say: not a part of a name on its own.
            default:
                return;
        }

        switch (character)
        {
            // Letters a domain controller takes for one or two letters of ASCII, which no accent taken away leaves.
            case '\u00C6' or '\u00E6': // A and E drawn as one letter.
                counted.Append("AE");
                return;
            case '\u00D0' or '\u00F0' or '\u0110' or '\u0111': // Eth, and D with a stroke.
                counted.Append('D');
                return;
            case '\u00D8' or '\u00F8': // O with a stroke.
                counted.Append('O');
                return;
            case '\u00DE' or '\u00FE': // Thorn.
                counted.Append("TH");
                return;
            case '\u00DF': // Sharp S.
                counted.Append("SS");
                return;
            case '\u0126' or '\u0127': // H with a stroke.
                counted.Append('H');
                return;
            case '\u0131': // I without its dot, which is no capital to the way capitals are made here.
                counted.Append('I');
                return;
            case '\u0138': // Kra.
                counted.Append('K');
                return;
            case '\u0141' or '\u0142': // L with a stroke.
                counted.Append('L');
                return;
            case '\u0152' or '\u0153': // O and E drawn as one letter.
                counted.Append("OE");
                return;

            // The form five Hebrew letters have at the end of a word.
            case '\u05DA': // Kaf.
                counted.Append('\u05DB');
                return;
            case '\u05DD': // Mem.
                counted.Append('\u05DE');
                return;
            case '\u05DF': // Nun.
                counted.Append('\u05E0');
                return;
            case '\u05E3': // Pe.
                counted.Append('\u05E4');
                return;
            case '\u05E5': // Tsadi.
                counted.Append('\u05E6');
                return;

            // Katakana as hiragana, and the small kana as the large ones.
            case >= '\u30A1' and <= '\u30F6':
                Count(counted, (char)(character - 0x60));
                return;
            case '\u3041' or '\u3043' or '\u3045' or '\u3047' or '\u3049' or '\u3063' or '\u3083' or '\u3085' or '\u3087' or '\u308E':
                counted.Append((char)(character + 1));
                return;
            case '\u3095':
                counted.Append('\u304B');
                return;
            case '\u3096':
                counted.Append('\u3051');
                return;

            default:
                counted.Append(char.ToUpperInvariant(character));
                return;
        }
    }

    /// <summary>
    /// Whether a character is one whose comparison by a domain controller is known: one that
    /// has been in use for so long that every version of Windows gives it a place among the
    /// others, and of which the tests say what Windows takes it for.
    /// </summary>
    private static bool IsKnown(char character, bool takesLettersApart) => character switch
    {
        // ASCII, but for what is no character to be seen.
        >= ' ' and <= '~' => true,

        // Nothing else on a host that cannot take a letter apart from its accents.
        _ when !takesLettersApart => false,

        // Latin letters with accents, as the languages of Europe and Vietnamese have them.
        >= '\u00C0' and <= '\u017F' => character is not ('\u00D7' or '\u00F7'), // But for the signs for times and divided by.
        >= '\u0218' and <= '\u021B' => true,
        >= '\u1E00' and <= '\u1E99' => true,
        >= '\u1EA0' and <= '\u1EF9' => true,

        // Greek.
        '\u0386' or '\u038C' => true,
        >= '\u0388' and <= '\u038A' => true,
        >= '\u038E' and <= '\u03A1' => true,
        >= '\u03A3' and <= '\u03CE' => true,

        // Cyrillic.
        >= '\u0401' and <= '\u040C' => true,
        >= '\u040E' and <= '\u044F' => true,
        >= '\u0451' and <= '\u045C' => true,
        '\u045E' or '\u045F' or '\u0490' or '\u0491' => true,

        // Armenian.
        >= '\u0531' and <= '\u0556' => true,
        >= '\u0561' and <= '\u0586' => true,

        // Hebrew and Arabic letters, without the marks for vowels.
        >= '\u05D0' and <= '\u05EA' => true,
        >= '\u0621' and <= '\u063A' => true,
        >= '\u0641' and <= '\u064A' => true,

        // Hiragana and katakana, without the marks that lengthen or repeat a sound.
        >= '\u3041' and <= '\u3094' => true,
        >= '\u30A1' and <= '\u30F4' => true,

        // Chinese characters, and Korean syllables.
        >= '\u4E00' and <= '\u9FA5' => true,
        >= '\uAC00' and <= '\uD7A3' => true,

        // Digits and Latin letters drawn wide, as a Japanese keyboard writes them.
        >= '\uFF10' and <= '\uFF19' => true,
        >= '\uFF21' and <= '\uFF3A' => true,
        >= '\uFF41' and <= '\uFF5A' => true,

        _ => false,
    };
}
