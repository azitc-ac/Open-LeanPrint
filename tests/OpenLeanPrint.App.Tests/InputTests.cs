using System.Globalization;
using System.IO;
using System.Reflection;
using System.Xml.Linq;
using OpenLeanPrint.Core;
using OpenLeanPrint.Print;
using Xunit;

namespace OpenLeanPrint.App.Tests;

public class InputTests
{
    [Theory]
    [InlineData("8", 8)]
    [InlineData("0", 0)]
    [InlineData("8.5", 8.5)]
    [InlineData("8,5", 8.5)]
    [InlineData(" 10 mm ", 10)]
    [InlineData("10MM", 10)]
    public void Lengths_are_read_the_same_on_every_system(string text, double expected)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "de-DE", "en-US", "fr-CH" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                Assert.True(InputCheck.TryMillimetres(text, out double mm));
                Assert.Equal(expected, mm);
            }
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData("1.000,5")]
    [InlineData("10 cm")]
    [InlineData("mm")]
    [InlineData("NaN")]
    public void Nonsense_is_no_length(string text) => Assert.False(InputCheck.TryMillimetres(text, out _));

    [Theory]
    [InlineData("", true)]
    [InlineData("1-5", true)]
    [InlineData("3-", true)]
    [InlineData("1–2", true)]   // the dash Word makes of it
    [InlineData("99", false)]
    [InlineData("2-99", false)]
    [InlineData("6-", false)]
    [InlineData("1;2", false)]
    [InlineData("abc", false)]
    public void Pages_a_document_does_not_have_are_said(string text, bool fine)
    {
        string? problem = InputCheck.Pages(text, "Rechnung.pdf", 5, out _);

        Assert.Equal(fine, problem is null);
        if (text.Contains("99")) { Assert.Contains("Rechnung.pdf", problem); Assert.Contains("5", problem); }
    }

    [Fact]
    public void Pages_that_make_no_sense_stay_a_problem_until_corrected()
    {
        var job = new JobItem { FilePath = "Protokoll.pdf", Pdf = Array.Empty<byte>(), PageCount = 5 };

        job.EnterPages("1 bis 2");
        // Selecting another job and coming back reads it from here again.
        Assert.Equal("1 bis 2", job.PagesText);
        Assert.Contains("Protokoll.pdf", job.PagesProblem);

        job.EnterPages("1-2");
        Assert.Null(job.PagesProblem);
        Assert.Equal("1-2", job.PagesText);

        job.EnterPages("99");
        job.Pages = PageSelection.All;
        Assert.Null(job.PagesProblem);
        Assert.Equal(string.Empty, job.PagesText);
    }

    [Theory]
    [InlineData(3, DuplexMode.Simplex, "3")]
    [InlineData(3, DuplexMode.LongEdge, "2")]
    [InlineData(6, DuplexMode.ShortEdge, "3")]
    [InlineData(1, DuplexMode.Default, "1")]
    public void Paper_is_counted_in_sheets(int printedSides, DuplexMode sides, string sheets) =>
        Assert.StartsWith(sheets + " ", PaperText.For(printedSides, sides));

    [Fact]
    public void Left_to_the_printer_the_paper_is_a_range()
    {
        string text = PaperText.For(5, DuplexMode.Default);
        Assert.Contains("3", text);
        Assert.Contains("5", text);
    }

    [Theory]
    [InlineData(8, 0)]
    [InlineData(9, 3)]
    [InlineData(10, 2)]
    [InlineData(11, 1)]
    public void A_booklet_is_filled_up_to_a_multiple_of_four(int pages, int empty) =>
        Assert.Equal(empty, PaperText.EmptyBookletPages(pages));

    /// <summary>With it, typing an existing name selects it and undoes the settings about to be saved.</summary>
    [Fact]
    public void Typing_a_profile_name_does_not_apply_it()
    {
        string app = typeof(InputTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "AppSources").Value!;
        var box = XDocument.Load(Path.Combine(app, "MainWindow.xaml")).Descendants()
            .Single(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "ProfileBox"));

        Assert.Equal("False", (string?)box.Attribute("IsTextSearchEnabled"));
    }

    [Fact]
    public void A_booklet_is_printed_on_both_sides_over_the_short_edge()
    {
        var sides = new BookletSides();

        Assert.Equal(DuplexMode.ShortEdge, sides.Switch(false, true, DuplexMode.LongEdge));
        Assert.Equal(DuplexMode.ShortEdge, sides.Switch(true, true, DuplexMode.ShortEdge));
        Assert.Equal(DuplexMode.LongEdge, sides.Switch(true, false, DuplexMode.ShortEdge));
    }

    [Fact]
    public void Leaving_a_booklet_keeps_a_choice_made_meanwhile_and_never_the_short_edge()
    {
        Assert.Equal(DuplexMode.Simplex, new BookletSides().Switch(true, false, DuplexMode.Simplex));
        // Started as a booklet: what was chosen before it is not known.
        Assert.Equal(DuplexMode.Default, new BookletSides().Switch(true, false, DuplexMode.ShortEdge));
        // No booklet involved: a short edge chosen by hand is nobody else's business.
        Assert.Equal(DuplexMode.ShortEdge, new BookletSides().Switch(false, false, DuplexMode.ShortEdge));
    }

    [Theory]
    [InlineData(DuplexMode.Default, false)]
    [InlineData(DuplexMode.Simplex, false)]
    [InlineData(DuplexMode.LongEdge, false)]
    [InlineData(DuplexMode.ShortEdge, true)]
    public void Only_the_short_edge_suits_a_booklet(DuplexMode sides, bool suits)
    {
        Assert.Equal(suits, BookletSides.Suits(true, sides));
        Assert.True(BookletSides.Suits(false, sides));
    }
}
