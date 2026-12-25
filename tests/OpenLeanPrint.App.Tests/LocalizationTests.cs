using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpenLeanPrint.App.Localization;
using OpenLeanPrint.Core;
using OpenLeanPrint.Core.Imposition;
using OpenLeanPrint.Print;
using Xunit;

namespace OpenLeanPrint.App.Tests;

public class LocalizationTests
{
    private static string Source(string name) => typeof(LocalizationTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == name).Value!;

    private static string App => Source("AppSources");

    private static Dictionary<string, string> Texts(string file) =>
        XDocument.Load(Path.Combine(App, "Localization", file)).Root!.Elements("data")
            .ToDictionary(e => (string)e.Attribute("name")!, e => (string)e.Element("value")!);

    private static readonly Dictionary<string, string> English = Texts("Strings.resx");

    private static IEnumerable<(string Name, string Text)> Files(string pattern) =>
        Directory.EnumerateFiles(App, pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\"))
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f)));

    /// <summary>Every translation there is, so a new language is covered without touching the tests.</summary>
    public static TheoryData<string> Translations()
    {
        var data = new TheoryData<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(App, "Localization"), "Strings.*.resx"))
            data.Add(Path.GetFileName(file));
        return data;
    }

    [Fact]
    public void German_is_there() => Assert.True(File.Exists(Path.Combine(App, "Localization", "Strings.de.resx")));

    [Theory, MemberData(nameof(Translations))]
    public void Every_key_exists_in_both_languages(string file)
    {
        var translated = Texts(file);
        Assert.Empty(English.Keys.Except(translated.Keys));
        Assert.Empty(translated.Keys.Except(English.Keys));
        Assert.Empty(translated.Where(t => string.IsNullOrWhiteSpace(t.Value)).Select(t => t.Key));
    }

    [Theory, MemberData(nameof(Translations))]
    public void Placeholders_and_file_patterns_match(string file)
    {
        static string Marks(string text) => string.Join(" ",
            Regex.Matches(text, @"\{\d+[^}]*\}|\*\.[\w*]+(?=[|;]|$)").Select(m => m.Value).Distinct().Order());

        var translated = Texts(file);
        foreach (var (key, text) in English)
            Assert.True(Marks(text) == Marks(translated[key]), $"{key}: \"{Marks(text)}\" / \"{Marks(translated[key])}\"");
    }

    [Fact]
    public void Every_key_used_exists_and_every_key_is_used()
    {
        var used = new HashSet<string>();
        foreach (var (_, text) in Files("*.xaml"))
            foreach (Match m in Regex.Matches(text, @"\{l:Loc (\w+)\}")) used.Add(m.Groups[1].Value);
        foreach (var (_, text) in Files("*.cs"))
        {
            foreach (Match m in Regex.Matches(text, @"Strings\.(?:Get|Format)\(""(\w+)""")) used.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(text, @"Strings\.Count\(""(\w+)"""))
            {
                used.Add(m.Groups[1].Value + "_One");
                used.Add(m.Groups[1].Value + "_Other");
            }
        }

        Assert.Empty(used.Except(English.Keys));
        Assert.Empty(English.Keys.Except(used));
    }

    [Fact]
    public void The_installer_has_every_text_in_both_languages()
    {
        XNamespace wxl = "http://wixtoolset.org/schemas/v4/wxl";
        string folder = Source("InstallerSources");
        Dictionary<string, string> Load(string file) => XDocument.Load(Path.Combine(folder, file)).Root!.Elements(wxl + "String")
            .ToDictionary(e => (string)e.Attribute("Id")!, e => (string)e.Attribute("Value")!);

        var english = Load("Package.en-us.wxl");
        var german = Load("Package.de-de.wxl");
        var used = Regex.Matches(File.ReadAllText(Path.Combine(folder, "Package.wxs")), @"!\(loc\.(\w+)\)")
            .Select(m => m.Groups[1].Value).Distinct().Order();

        Assert.Equal(used, english.Keys.Order());
        Assert.Equal(used, german.Keys.Order());
        Assert.All(german, text => Assert.NotEqual(english[text.Key], text.Value));
    }

    /// <summary>A text written straight into the window or the code is one that no translation reaches.</summary>
    [Fact]
    public void No_text_bypasses_the_resources()
    {
        var found = new List<string>();
        foreach (var (name, text) in Files("*.xaml"))
            foreach (Match m in Regex.Matches(text, @"\s(?:Text|Content|ToolTip|Header|AutomationProperties\.Name)=""([^{""][^""]*)"""))
                if (Regex.IsMatch(m.Groups[1].Value, @"\p{L}{3,}")) found.Add($"{name}: {m.Groups[1].Value}");

        // A literal starting with a capital and containing a space reads like a sentence; what the log and
        // PowerShell get is not shown to anybody.
        foreach (var (name, text) in Files("*.cs"))
            foreach (string line in text.Split('\n'))
            {
                string code = line.TrimStart();
                if (code.StartsWith("//") || code.Contains("Log(") || code.Contains("RunElevated(") || code.Contains("throw new")) continue;
                // Short ones like "2-up" count too where they are put on screen.
                if (Regex.IsMatch(code, @"\.(Text|Content|Header|Title|ToolTip)\s*=\s[^;]*""[^""{}]*\p{L}{2,}[^""]*""") && !code.Contains("Strings."))
                    found.Add($"{name}: {code.Trim()}");
                foreach (Match m in Regex.Matches(code, @"""(\p{Lu}[^""]*\s[^""]+)"""))
                    if (!m.Groups[1].Value.StartsWith("Open-LeanPrint")) found.Add($"{name}: {m.Groups[1].Value}");
            }

        Assert.Empty(found);
    }

    [Theory]
    [InlineData("de-DE", "Drucken")]
    [InlineData("de-AT", "Drucken")]
    [InlineData("en-US", "Print")]
    [InlineData("fr-FR", "Print")]
    public void The_language_follows_Windows_and_falls_back_to_English(string culture, string print) =>
        In(culture, () => Assert.Equal(print, Strings.Get("Print")));

    [Fact]
    public void Numbers_choose_the_right_word() => In("de-DE", () =>
    {
        Assert.Equal("1 Blattseite", Strings.Count("Sheets", 1));
        Assert.Equal("5 Blattseiten", Strings.Count("Sheets", 5));
        Assert.Equal("0 Seiten", Strings.Count("Pages", 0));
    });

    [Fact]
    public void Failures_a_user_can_fix_are_explained_in_their_language() => In("de-DE", () =>
    {
        var noRoom = Record.Exception(() => (ImpositionSettings.NUp(2, 2) with { Margins = PtMargins.UniformMm(500) }).Validate());
        Assert.Equal(Strings.Get("ErrorNoRoom"), ErrorText.For(noRoom!));

        string path = Path.GetTempFileName();
        try
        {
            using var open = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            var inUse = Record.Exception(() => File.ReadAllBytes(path));
            Assert.Equal(Strings.Get("ErrorInUse"), ErrorText.For(inUse!));
        }
        finally { File.Delete(path); }

        var missing = Record.Exception(() => File.ReadAllBytes(path + ".missing"));
        Assert.Equal(Strings.Get("ErrorNotFound"), ErrorText.For(missing!));

        var notPdf = Record.Exception(() => Compose.PdfImposer.ReadPageSizes("not a pdf"u8.ToArray()));
        Assert.StartsWith("Diese Datei lässt sich nicht als PDF lesen", ErrorText.ForPdf(notPdf!));

        foreach (KnownProblem problem in Enum.GetValues<KnownProblem>())
            Assert.DoesNotContain("library text", ErrorText.For(new KnownProblemException(problem, "library text")));
    });

    private static void In(string culture, Action check)
    {
        var (ui, format) = (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture);
        CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try { check(); }
        finally { (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture) = (ui, format); }
    }
}
