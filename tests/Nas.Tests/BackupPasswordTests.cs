using Nas.Backup;

namespace Nas.Tests;

/// <summary>The shape of the password the app makes for the backup user: 40 characters, upper case, lower case and digits, and a new one every time.</summary>
public class BackupPasswordTests
{
    [Fact]
    public void A_password_is_40_letters_and_digits_with_all_three_kinds_and_never_the_same_twice()
    {
        var seen = new HashSet<string>();
        for (var i = 0; i < 500; i++)
        {
            var p = BackupPassword.Make();
            Assert.Equal(40, p.Length);
            Assert.Matches("^[A-Za-z0-9]{40}$", p);
            Assert.Contains(p, char.IsAsciiLetterUpper);
            Assert.Contains(p, char.IsAsciiLetterLower);
            Assert.Contains(p, char.IsAsciiDigit);
            Assert.True(seen.Add(p));
        }
    }

    [Fact]
    public void The_characters_are_spread_over_the_whole_alphabet()
    {
        // 62 symbols, 20 000 draws: every symbol turns up (a broken generator that used a few would not)
        var counts = new Dictionary<char, int>();
        for (var i = 0; i < 500; i++) foreach (var c in BackupPassword.Make()) counts[c] = counts.GetValueOrDefault(c) + 1;
        Assert.Equal(62, counts.Count);
        Assert.All(counts.Values, n => Assert.InRange(n, 150, 550));          // about 323 each; a wide band, so the test never flakes
    }
}
