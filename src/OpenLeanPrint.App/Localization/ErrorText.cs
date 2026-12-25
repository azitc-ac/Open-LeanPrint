using System.IO;
using OpenLeanPrint.Core;

namespace OpenLeanPrint.App.Localization;

/// <summary>
/// What the user reads when something fails.
/// <para>
/// The libraries underneath speak English and to developers, .NET itself as
/// well. The failures a user can do something about get a sentence that says
/// what; everything else keeps the original message as a detail, because it is
/// all there is to go on.
/// </para>
/// </summary>
internal static class ErrorText
{
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    public static string For(Exception error) => error switch
    {
        KnownProblemException { Problem: KnownProblem.NoRoomForCells } => Strings.Get("ErrorNoRoom"),
        KnownProblemException { Problem: KnownProblem.NoPagesSelected } => Strings.Get("ErrorNoPages"),
        KnownProblemException { Problem: KnownProblem.EmptyDocument } => Strings.Get("ErrorEmptyPdf"),
        KnownProblemException { Problem: KnownProblem.PrinterNotInstalled } => Strings.Get("ErrorPrinterGone"),
        FileNotFoundException or DirectoryNotFoundException => Strings.Get("ErrorNotFound"),
        UnauthorizedAccessException => Strings.Get("ErrorAccessDenied"),
        IOException { HResult: SharingViolation or LockViolation } => Strings.Get("ErrorInUse"),
        _ => Strings.Format("ErrorOther", error.Message),
    };

    /// <summary>For a file that was read but not understood: that is what is wrong. What the parser calls it goes to the log.</summary>
    public static string ForPdf(Exception error) => error is IOException or UnauthorizedAccessException
        ? For(error)
        : Strings.Get("ErrorUnreadablePdf");
}
