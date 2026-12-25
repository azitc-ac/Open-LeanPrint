using OpenLeanPrint.App.Localization;
using OpenLeanPrint.Print;

namespace OpenLeanPrint.App;

/// <summary>Says how much paper a print takes, which is what the app is for.</summary>
internal static class PaperText
{
    /// <summary>
    /// The number of sheets of paper, or the range where the printer's own
    /// setting decides whether two printed sides share one.
    /// </summary>
    public static string For(int printedSides, DuplexMode sides) => sides switch
    {
        DuplexMode.Simplex => Strings.Count("PaperSingle", printedSides),
        DuplexMode.LongEdge or DuplexMode.ShortEdge => Strings.Count("PaperDouble", (printedSides + 1) / 2),
        _ when printedSides > 1 => Strings.Format("PaperOpen", (printedSides + 1) / 2, printedSides),
        _ => Strings.Count("Sheets", printedSides),
    };

    /// <summary>A folded sheet carries four pages, so a booklet may end in empty ones.</summary>
    public static int EmptyBookletPages(int pages) => (4 - pages % 4) % 4;
}
