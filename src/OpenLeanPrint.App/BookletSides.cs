using OpenLeanPrint.Print;

namespace OpenLeanPrint.App;

/// <summary>
/// Keeps the "Sides" choice in step with the booklet layout. A booklet only
/// works printed on both sides and flipped on the short edge, so choosing it
/// chooses that as well, and leaving it brings the earlier choice back.
/// </summary>
internal sealed class BookletSides
{
    private DuplexMode _before = DuplexMode.Default;

    /// <summary>The sides to select when the layout changes.</summary>
    public DuplexMode Switch(bool wasBooklet, bool isBooklet, DuplexMode current)
    {
        if (isBooklet && !wasBooklet)
        {
            _before = current;
            return DuplexMode.ShortEdge;
        }

        // Anything but the short edge was picked by hand meanwhile, so it stays.
        return wasBooklet && !isBooklet && current == DuplexMode.ShortEdge ? _before : current;
    }

    /// <summary>Whether a sheet printed like this can be folded into a booklet.</summary>
    public static bool Suits(bool booklet, DuplexMode sides) => !booklet || sides == DuplexMode.ShortEdge;
}
