using OpenLeanPrint.App.Localization;
using OpenLeanPrint.Print;

namespace OpenLeanPrint.App;

/// <summary>Says how much paper a print takes, which is what the app is for.</summary>
internal static class PaperText
{
    /// <summary>
    /// The number of sheets of paper, or of printed sides where the printer's
    /// own setting decides whether two of them share a sheet.
    /// </summary>
    public static string For(int printedSides, DuplexMode sides) => sides switch
    {
        DuplexMode.Simplex => Strings.Count("PaperSingle", printedSides),
        DuplexMode.LongEdge or DuplexMode.ShortEdge => Strings.Count("PaperDouble", (printedSides + 1) / 2),
        _ => Strings.Count("Sheets", printedSides),
    };

    /// <summary>A folded sheet carries four pages, so a booklet may end in empty ones.</summary>
    public static int EmptyBookletPages(int pages) => (4 - pages % 4) % 4;
}
