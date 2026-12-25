using System.Globalization;
using OpenLeanPrint.App.Localization;
using OpenLeanPrint.Core;

namespace OpenLeanPrint.App;

/// <summary>
/// Reads what is typed into the boxes. What cannot be read is said, never
/// replaced by a value nobody typed.
/// </summary>
internal static class InputCheck
{
    /// <summary>
    /// A length in millimetres: "8", "8.5", "8,5" or "10 mm". Point and comma are
    /// both the decimal separator whatever the system uses; read as a German
    /// number, "8.5" would be eighty-five.
    /// </summary>
    public static bool TryMillimetres(string text, out double mm)
    {
        string number = text.Trim();
        if (number.EndsWith("mm", StringComparison.OrdinalIgnoreCase)) number = number[..^2].TrimEnd();

        return double.TryParse(number.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                               CultureInfo.InvariantCulture, out mm) && double.IsFinite(mm);
    }

    /// <summary>What is wrong with a page selection for this document, or null.</summary>
    public static string? Pages(string text, string document, int pageCount, out PageSelection selection)
    {
        if (!PageSelection.TryParse(text, out selection)) return Strings.Format("ErrorPages", document);
        return selection.FitsInto(pageCount) ? null : Strings.Count("ErrorPagesMissing", pageCount, document);
    }
}
