using System.Text.RegularExpressions;
using OfficeBooking.Localization;
using OfficeBooking.Scheduling;

namespace OfficeBooking.Tests;

public sealed partial class LocalizationTests
{
    [GeneratedRegex(@"\{(\d+)\}")]
    private static partial Regex Placeholder();

    [Fact]
    public void Finnish_and_English_have_the_same_keys_and_placeholders()
    {
        var en = Text.All("en");
        var fi = Text.All("fi");

        Assert.Equal(en.Keys.Order(), fi.Keys.Order());
        foreach (var (key, value) in en)
        {
            var expected = Placeholder().Matches(value).Select(m => m.Value).Distinct().Order();
            var actual = Placeholder().Matches(fi[key]).Select(m => m.Value).Distinct().Order();
            Assert.True(expected.SequenceEqual(actual), $"Placeholders differ for {key}");
            Assert.False(string.IsNullOrWhiteSpace(fi[key]), key);
        }
    }

    [Fact]
    public void Every_booking_problem_has_a_message()
    {
        foreach (var problem in Enum.GetValues<BookingProblem>())
        {
            Assert.True(Text.All("fi").ContainsKey($"booking.problem.{problem}"), problem.ToString());
        }
    }

    [Fact]
    public void Every_razor_and_code_key_exists()
    {
        var root = FindRoot();
        var source = Path.Combine(root, "src", "OfficeBooking");
        var keys = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => KeyPattern().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .Distinct();

        var missing = keys.Where(k => !Text.All("en").ContainsKey(k)).ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Language_names_are_normalized()
    {
        Assert.Equal("fi", Text.Normalize("fi-FI"));
        Assert.Equal("en", Text.Normalize("sv"));
        Assert.Equal("en", Text.Normalize(null));
    }

    // Literal keys such as T["nav.find"] or Text.Get(language, "email.footer").
    [GeneratedRegex("""(?:T\[|Text\.(?:Get|Format)\([a-zA-Z.]+, )"((?:app|nav|error|availability|resource|booking|bookings|find|schedule|calendar|email|account|admin|login|setup|password|user|language|sso|isolated|suite)\.[a-zA-Z_.]+)"[,\]\)]""")]
    private static partial Regex KeyPattern();

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "OfficeBooking.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
