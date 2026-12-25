namespace OpenLeanPrint.Core;

/// <summary>The failures a user can do something about.</summary>
public enum KnownProblem
{
    /// <summary>Margins and gutters are larger than the sheet.</summary>
    NoRoomForCells,

    /// <summary>The page selection excludes every page.</summary>
    NoPagesSelected,

    /// <summary>The document has no pages.</summary>
    EmptyDocument,

    /// <summary>The chosen printer does not exist on this machine.</summary>
    PrinterNotInstalled,
}

/// <summary>
/// An argument the user chose and can change. It says which problem it is, so an
/// app can word it in the user's language instead of matching message texts.
/// </summary>
public sealed class KnownProblemException : ArgumentException
{
    public KnownProblemException(KnownProblem problem, string message, string? paramName = null)
        : base(message, paramName) => Problem = problem;

    public KnownProblem Problem { get; }
}
