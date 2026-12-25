// WPF implicitly imports System.Windows.Shapes, whose Path would clash with
// System.IO.Path - the alias keeps the file-system one unambiguous.
using System.ComponentModel;
using OpenLeanPrint.App.Localization;
using OpenLeanPrint.Core;
using Path = System.IO.Path;

namespace OpenLeanPrint.App;

/// <summary>One PDF in the job pool, held in memory so re-imposing is instant.</summary>
public sealed class JobItem : INotifyPropertyChanged
{
    private PageSelection _pages = PageSelection.All;
    private string? _rejectedPages;

    /// <summary>
    /// Takes over what was typed for this job. What makes no sense is kept as
    /// it is and stands in the way of printing until it is corrected - also
    /// after another job was selected, or this one would go out with pages
    /// nobody asked for.
    /// </summary>
    public void EnterPages(string text)
    {
        if (InputCheck.Pages(text, Name, PageCount, out var selection) is null) Pages = selection;
        else _rejectedPages = text;
        NotifySummaryChanged();
    }

    /// <summary>What the "Pages" box shows for this job.</summary>
    public string PagesText => _rejectedPages ?? (_pages.IsAll ? string.Empty : _pages.ToString());

    /// <summary>What is wrong with the pages typed for this job, or null.</summary>
    public string? PagesProblem =>
        _rejectedPages is null ? null : InputCheck.Pages(_rejectedPages, Name, PageCount, out _);

    /// <summary>Turns the user asked for, by 1-based page number.</summary>
    public Dictionary<int, int> Rotations { get; } = new();

    public required string FilePath { get; init; }
    public required byte[] Pdf { get; init; }
    public required int PageCount { get; init; }

    /// <summary>Which of this job's pages to print. Defaults to all of them.</summary>
    public PageSelection Pages
    {
        get => _pages;
        set
        {
            _pages = value;
            _rejectedPages = null;
            // The list shows the selection, so it has to hear about the change.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Pages)));
            NotifySummaryChanged();
        }
    }

    public string Name => Path.GetFileName(FilePath);

    /// <summary>What a screen reader announces for a row; the type name otherwise.</summary>
    public override string ToString() => Name;

    public string Summary
    {
        get
        {
            string pages = Strings.Count("Pages", PageCount);
            if (_rejectedPages is not null) return pages + " · " + Strings.Get("PagesUnclear");
            if (!_pages.IsAll) pages += " · " + Strings.Format("Printing", _pages);
            if (Rotations.Count > 0) pages += " · " + Strings.Format("Turned", Rotations.Count);
            return pages;
        }
    }

    /// <summary>The list shows the summary, so it has to hear when it changes.</summary>
    public void NotifySummaryChanged() =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));

    public event PropertyChangedEventHandler? PropertyChanged;
}
