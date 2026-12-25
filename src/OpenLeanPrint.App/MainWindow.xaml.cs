using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenLeanPrint.App.Localization;
using OpenLeanPrint.Capture;
using OpenLeanPrint.Compose;
using OpenLeanPrint.Core;
using OpenLeanPrint.Core.Imposition;
using OpenLeanPrint.Print;
// WPF implicitly imports System.Windows.Shapes, whose Path would clash with
// System.IO.Path - the alias keeps the file-system one unambiguous.
using Path = System.IO.Path;

namespace OpenLeanPrint.App;

/// <summary>
/// The whole app in one window: a job pool on the left, the imposed sheet in
/// the middle, and the actions that let it leave the app along the bottom.
/// Every change re-imposes in the background and repaints the preview, so what
/// you see is what the printer gets.
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>Preview resolution. Enough to read the layout, cheap to render.</summary>
    private const int PreviewDpi = 120;

    /// <summary>Resolution the printer path rasterises at.</summary>
    private const int PrintDpi = 200;

    private static readonly string[] Papers = { "A4", "A5", "A3", "A6", "Letter", "Legal", "Tabloid" };

    /// <summary>One entry in the "Sides" box; ToString is what the box shows.</summary>
    private sealed record DuplexChoice(string Label, DuplexMode Mode)
    {
        public override string ToString() => Label;
    }

    private readonly DuplexChoice[] DuplexChoices =
    {
        new(Strings.Get("DuplexDefault"), DuplexMode.Default),
        new(Strings.Get("DuplexSimplex"), DuplexMode.Simplex),
        new(Strings.Get("DuplexLong"), DuplexMode.LongEdge),
        new(Strings.Get("DuplexShort"), DuplexMode.ShortEdge),
    };

    private readonly ObservableCollection<JobItem> _jobs = new();
    private readonly ObservableCollection<LayoutProfile> _profiles = new();
    private readonly DispatcherTimer _debounce;

    private byte[]? _imposed;
    private int _sheetIndex;
    private int _sheetCount;
    private CancellationTokenSource? _work;
    private readonly List<CapturedFolderWatcher> _capture = new();
    private readonly CaptureService _service = new();
    private bool _suppressPagesEdit;
    private bool _suppressGridEdit;
    private bool _suppressProfile;
    private bool _printerSetupOffered;

    private bool _showOnCapture = true;

    /// <summary>
    /// Jobs that were already waiting when collecting started. They go into the
    /// pool but must not raise the window: at login that would mean a window in
    /// your face for something you printed yesterday.
    /// </summary>
    private readonly HashSet<string> _backlog = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Jobs left in the folder because one start found more than it is willing
    /// to take at once. They are neither loaded nor deleted; the next start
    /// picks them up.
    /// </summary>
    private readonly HashSet<string> _tooMany = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The layout behind the picture, so a click can be traced back to a page.</summary>
    private ImpositionResult? _layout;
    private readonly TrayPresence _tray;
    private bool _exiting;

    private int _rows = 2;
    private int _columns = 2;
    private bool _booklet;

    /// <summary>The last margin and gutter that made sense, kept while a box holds something else.</summary>
    private double _marginMm = 8;
    private double _gutterMm = 2;

    /// <summary>Why there is no sheet. Shown instead of the usual summary until it is put right.</summary>
    private string? _problem;

    private readonly BookletSides _bookletSides = new();

    /// <summary>
    /// The gutter is kept in points, like the rest of the geometry, but shown in
    /// millimetres: having the margin in mm and the gutter in points next to it
    /// invited reading "1" as a millimetre and getting a third of one.
    /// </summary>
    private const double PointsPerMm = 72.0 / 25.4;

    private static double PointsFromMm(double mm) => mm * PointsPerMm;

    private static double MmFromPoints(double points) => Math.Round(points / PointsPerMm, 1);

    public MainWindow()
    {
        InitializeComponent();

        JobList.ItemsSource = _jobs;
        PaperBox.ItemsSource = Papers;
        PaperBox.SelectedIndex = 0;

        PrinterBox.ItemsSource = PdfPrinter.InstalledPrinters();
        PrinterBox.SelectedItem = PdfPrinter.DefaultPrinter();
        DuplexBox.ItemsSource = DuplexChoices;
        DuplexBox.SelectedIndex = 0;

        ProfileBox.ItemsSource = _profiles;
        ProfileBox.DisplayMemberPath = nameof(LayoutProfile.Name);

        // Typing in a number box should not re-impose on every keystroke.
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            _ = RefreshAsync();
        };

        _tray = new TrayPresence();
        _tray.ShowRequested += (_, _) => Dispatcher.Invoke(RestoreFromTray);
        _tray.ExitRequested += (_, _) => Dispatcher.Invoke(ExitForGood);
        _tray.CollectingChanged += (_, collecting) => Dispatcher.Invoke(() => SetCollecting(collecting));
        _tray.ShowOnCaptureChanged += (_, show) => Dispatcher.Invoke(() => SetShowOnCapture(show));

        var settings = AppSettings.Load();
        ApplySettings(settings);
        UpdatePrinterSetupButton();
        UpdateControls();

        // Ask once, after the window is up - a dialog during construction would
        // appear before anything is on screen.
        Loaded += (_, _) => OfferPrinterSetup(settings);

        // Said out loud rather than left to be noticed: nothing here needs
        // administrator rights, and a window with a file dialog that has them is
        // a way to reach the whole machine as administrator - for example when
        // an installer starts the app and hands it its own token.
        if (App.RunningElevated)
            Loaded += (_, _) => StatusText.Text =
                Strings.Get("RunningElevated");

        // "OpenLeanPrint a.pdf b.pdf" (or "Open with…") starts with a filled pool.
        var startupFiles = Environment.GetCommandLineArgs().Skip(1)
            .Where(path => File.Exists(path)).ToList();
        if (startupFiles.Count > 0) Loaded += (_, _) => LoadFiles(startupFiles);
    }

    // ---------- settings ----------

    private void ApplySettings(AppSettings settings)
    {
        _printerSetupOffered = settings.PrinterSetupOffered;
        MoreToggle.IsChecked = settings.MoreSettings;
        SetShowOnCapture(settings.ShowOnCapture);
        _booklet = settings.Booklet;
        _rows = Math.Max(1, settings.Rows);
        _columns = Math.Max(1, settings.Columns);

        if (Papers.Contains(settings.Paper)) PaperBox.SelectedItem = settings.Paper;
        _marginMm = settings.MarginMm;
        _gutterMm = MmFromPoints(settings.Gutter);
        MarginBox.Text = settings.MarginMm.ToString(CultureInfo.CurrentCulture);
        GutterBox.Text = MmFromPoints(settings.Gutter).ToString(CultureInfo.CurrentCulture);
        BorderToggle.IsChecked = settings.PageBorders;

        if (settings.Printer is not null && PrinterBox.Items.Contains(settings.Printer))
            PrinterBox.SelectedItem = settings.Printer;

        WatermarkBox.Text = settings.Watermark ?? string.Empty;

        _profiles.Clear();
        foreach (var profile in settings.Profiles) _profiles.Add(profile);

        if (DuplexModes.TryParse(settings.Duplex, out var duplex))
            DuplexBox.SelectedItem = DuplexChoices.FirstOrDefault(choice => choice.Mode == duplex) ?? DuplexChoices[0];

        CheckMatchingPreset();

        // Restoring this means the app picks up where it left off: still collecting.
        if (settings.CollectCapturedJobs) SetCollecting(true);
    }

    private AppSettings CurrentSettings() => new()
    {
        Rows = _rows,
        Columns = _columns,
        Booklet = _booklet,
        Paper = (string)PaperBox.SelectedItem,
        MarginMm = MarginMm(),
        Gutter = GutterPoints(),
        PageBorders = BorderToggle.IsChecked == true,
        Printer = PrinterBox.SelectedItem as string,
        Duplex = SelectedDuplex().ToString(),
        PrinterSetupOffered = _printerSetupOffered,
        Watermark = string.IsNullOrWhiteSpace(WatermarkBox.Text) ? null : WatermarkBox.Text.Trim(),
        Profiles = _profiles.ToList(),
        CollectCapturedJobs = CollectToggle.IsChecked == true,
        ShowOnCapture = _showOnCapture,
        MoreSettings = MoreToggle.IsChecked == true,
    };

    private DuplexMode SelectedDuplex() =>
        DuplexBox.SelectedItem is DuplexChoice choice ? choice.Mode : DuplexMode.Default;

    /// <summary>
    /// Closing the window while collecting only hides it — the whole point of
    /// collecting is that jobs keep arriving. "Exit" in the tray menu is how you
    /// really quit.
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing the window ends the session, pool and all. Coming back to a
        // list of documents dealt with days ago is not picking up where you left
        // off - it is a stack of things waiting to be printed a second time by
        // accident. The captured files themselves stay where they are.
        ClearPool();

        if (!_exiting && _capture.Count > 0)
        {
            e.Cancel = true;
            Hide();
            _tray.Notify(Strings.Get("StillCollectingTitle"), Strings.Get("StillCollecting"));
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        CurrentSettings().Save();
        StopCollecting();
        _service.Dispose();
        _tray.Dispose();
        base.OnClosed(e);

        // ShutdownMode is OnExplicitShutdown so hiding to the tray cannot end the
        // app; that makes this the one place that ends it.
        Application.Current?.Shutdown();
    }

    /// <summary>
    /// Starts hidden with collecting already on - what the login shortcut uses,
    /// so print jobs are caught without a window appearing at every boot.
    /// </summary>
    public void StartInTray()
    {
        SetCollecting(true);
        UpdateControls();
        // Never shown, so nothing to hide: the tray icon is the whole presence.
    }

    /// <summary>
    /// Another copy of the app was started - which means "show me", plus
    /// whatever it was asked to open.
    /// </summary>
    public void BringToFront(IReadOnlyList<string> files)
    {
        if (files.Count > 0) LoadFiles(files);
        RestoreFromTray();
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitForGood()
    {
        _exiting = true;
        Close();
    }

    /// <summary>
    /// Stop for real, from outside - the uninstaller. Going through the normal
    /// exit is the point: it disposes the tray icon, which a terminated process
    /// never gets to do, leaving the icon on screen until someone hovers over it.
    /// </summary>
    public void QuitForGood() => ExitForGood();

    /// <summary>
    /// Lights up the preset button that matches the current layout, if any, and
    /// keeps the grid box showing the same thing. A grid with no preset - 2x3,
    /// say - simply leaves them all unlit.
    /// </summary>
    /// <summary>Lights the matching preset and writes the grid box to match.</summary>
    private void CheckMatchingPreset()
    {
        HighlightPresets();
        ShowGrid();
    }

    /// <summary>
    /// Lights the preset that matches the current layout, without touching the
    /// grid box - which matters while the box is the thing being typed into.
    /// </summary>
    private void HighlightPresets()
    {
        string tag = _booklet ? "booklet" : NUpGrid.Format(_rows, _columns);
        foreach (var preset in Presets)
            preset.IsChecked = (string)preset.Tag == tag;
    }

    private ToggleButton[] Presets => new[] { Preset1Up, Preset2Up, Preset4Up, Preset9Up, PresetBooklet };

    // ---------- collecting captured jobs ----------

    private void Collect_Click(object sender, RoutedEventArgs e) => SetCollecting(CollectToggle.IsChecked == true);

    private void Border_Changed(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    /// <summary>The gutter box in millimetres, as the points the engine works in.</summary>
    private double GutterPoints() =>
        PointsFromMm(InputCheck.TryMillimetres(GutterBox.Text, out double mm) ? mm : _gutterMm);

    /// <summary>Single entry point, so the toolbar toggle and the tray menu cannot drift apart.</summary>
    private void SetCollecting(bool collecting)
    {
        if (collecting) StartCollecting();
        else StopCollecting();

        bool actuallyCollecting = _capture.Count > 0;
        CollectToggle.IsChecked = actuallyCollecting;
        _tray.SetCollecting(actuallyCollecting);
    }

    private void StartCollecting()
    {
        if (_capture.Count > 0) return;

        // Two places, because jobs can arrive from two directions: the Windows
        // service writes to the machine-wide folder (it runs as LocalSystem and
        // has no per-user one), while a console host or this app writes to the
        // per-user folder.
        string[] folders = new[] { CaptureLocations.DefaultFolder, CaptureLocations.SharedFolder }
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        foreach (string folder in folders) CapturedFolder.Prune(folder);

        int skipped = LimitInitialIntake(folders);

        foreach (string folder in folders)
        {
            try
            {
                // Jobs already lying in the folder count too. The capture service
                // runs whether or not this app does, so anything printed while it
                // was closed is waiting there - and passing those over would look
                // exactly like a printer that swallows everything. LastCollectedUtc
                // is what keeps a job from being shown twice.
                var watcher = new CapturedFolderWatcher(folder);
                watcher.JobArrived += (_, path) => Dispatcher.Invoke(() => CollectJob(path));
                watcher.Start(includeExisting: true);
                _capture.Add(watcher);
            }
            catch (Exception ex)
            {
                App.Log($"cannot watch {folder}: {ex.GetType().Name}: {ex.Message}");
                StatusText.Text = Strings.Format("CannotWatch", folder);
            }
        }

        if (_capture.Count == 0) return;

        // Host the loopback IPP service ourselves when nothing else does, so a
        // copy without the Windows service still captures. Jobs land in a
        // watched folder either way.
        try
        {
            _service.Start();
            StatusText.Text = Strings.Format("Listening", _service.Port);
        }
        catch (Exception)
        {
            // Normally the Windows service already owns the port - then it does
            // the listening and the watchers feed the pool.
            StatusText.Text = PrinterSetup.IsCaptureServiceRunning()
                ? Strings.Get("CollectingFromService")
                : Strings.Format("PortInUse", CaptureService.DefaultPort);
        }

        if (skipped > 0)
            StatusText.Text += " " + Strings.Format("OlderJobsLeft", skipped);
    }

    /// <summary>
    /// Caps what a first start pulls in. A machine that has been capturing for
    /// weeks with nobody looking can have a lot waiting, and filling the pool
    /// with months of history helps no one. The rest stay in the folder and are
    /// skipped for now; the number is reported rather than swallowed. Returns how
    /// many were passed over.
    /// </summary>
    private int LimitInitialIntake(IEnumerable<string> folders)
    {
        const int mostToTakeAtOnce = 20;

        _backlog.Clear();
        _tooMany.Clear();
        var waiting = folders
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.pdf"))
            .Select(path => new FileInfo(path))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ToList();

        foreach (var file in waiting.Take(mostToTakeAtOnce)) _backlog.Add(file.FullName);
        foreach (var file in waiting.Skip(mostToTakeAtOnce)) _tooMany.Add(file.FullName);
        return _tooMany.Count;
    }

    /// <summary>Single entry point, so the tray menu and this cannot drift apart.</summary>
    private void SetShowOnCapture(bool show)
    {
        _showOnCapture = show;
        _tray.SetShowOnCapture(show);
    }

    /// <summary>
    /// Takes one captured file into the pool and makes it visible - a job you
    /// just printed landing in a hidden window is the same experience as nothing
    /// happening at all.
    /// <para>
    /// The file is deleted straight afterwards, because that was all it was for.
    /// A captured job is spool output on its way from the print queue into this
    /// window, not a document: the real one is still open in whatever you printed
    /// from. The pool holds the bytes, so nothing here needs the file again.
    /// </para>
    /// </summary>
    private void CollectJob(string path)
    {
        string full = Path.GetFullPath(path);
        if (_tooMany.Contains(full)) return;   // backlog this start is not taking

        bool wasWaiting = _backlog.Remove(full);

        int before = _jobs.Count;
        LoadFiles(new[] { path });
        if (_jobs.Count == before) return; // unreadable; LoadFiles has said so, and it stays

        DiscardCapturedFile(full);

        if (_showOnCapture && !wasWaiting) RestoreFromTray();
        else if (!IsVisible) _tray.Notify(Strings.Get("JobCollectedTitle"), Path.GetFileName(path));
    }

    /// <summary>
    /// Removes a captured file now that the pool has its contents.
    /// <para>
    /// The guard is the whole point: only files inside a capture folder are ever
    /// deleted. The pool also holds PDFs dragged in from someone's own documents,
    /// and for those the file <em>is</em> the document - deleting one would be
    /// data loss rather than housekeeping.
    /// </para>
    /// </summary>
    private static void DiscardCapturedFile(string path)
    {
        if (!CapturedFolder.Holds(path)) return;

        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
            // Locked, or a folder that will not have it. The service prunes by
            // age and size, so nothing accumulates for ever either way.
        }
    }

    private void StopCollecting()
    {
        foreach (var watcher in _capture) watcher.Dispose();
        _capture.Clear();
        _service.Stop();
    }

    // ---------- drag & drop ----------

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedPdfs(e.Data).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        var paths = DroppedPdfs(e.Data);
        if (paths.Count > 0) LoadFiles(paths);
        e.Handled = true;
    }

    private static List<string> DroppedPdfs(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop) || data.GetData(DataFormats.FileDrop) is not string[] files)
            return new List<string>();

        return files
            .Where(file => File.Exists(file) &&
                           Path.GetExtension(file).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    // ---------- job pool ----------

    private void AddJobs_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Strings.Get("AddPdfsTitle"),
            Filter = Strings.Get("FilterPdfAll"),
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) != true) return;

        LoadFiles(dialog.FileNames);
    }

    private void LoadFiles(IEnumerable<string> paths)
    {
        var failed = new List<string>();
        foreach (string path in paths)
        {
            try
            {
                byte[] pdf = File.ReadAllBytes(path);
                _jobs.Add(new JobItem
                {
                    FilePath = path,
                    Pdf = pdf,
                    PageCount = PdfImposer.ReadPageSizes(pdf).Count,
                });
            }
            catch (Exception ex)
            {
                // One unreadable file must not lose the others.
                failed.Add($"{Path.GetFileName(path)}: {ErrorText.ForPdf(ex)}");
                App.Log($"could not add a file: {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (failed.Count > 0)
            MessageBox.Show(this, string.Join(Environment.NewLine, failed), Strings.Get("AddFailedTitle"),
                            MessageBoxButton.OK, MessageBoxImage.Warning);

        if (JobList.SelectedIndex < 0 && _jobs.Count > 0) JobList.SelectedIndex = 0;
        _ = RefreshAsync();
    }

    /// <summary>Whether the last right-click landed on a job rather than below them.</summary>
    private bool _rightClickedAJob;

    /// <summary>
    /// Right-clicking a job selects it first.
    /// <para>
    /// WPF opens the menu without selecting anything, so it would appear over
    /// one job while its commands acted on whichever was selected before - and
    /// "Remove" would take away the wrong one.
    /// </para>
    /// </summary>
    private void JobList_RightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var row = ItemsControl.ContainerFromElement(JobList, (DependencyObject)e.OriginalSource) as ListBoxItem;
        _rightClickedAJob = row is not null;
        if (row is not null) row.IsSelected = true;
    }

    /// <summary>Right-clicking the empty space below the jobs offers nothing.</summary>
    private void JobList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (!_rightClickedAJob) e.Handled = true;
    }

    /// <summary>Puts every page of the selected job back into the printing.</summary>
    private void RestoreJobPages_Click(object sender, RoutedEventArgs e)
    {
        if (JobList.SelectedItem is not JobItem job) return;
        if (job.Pages.IsAll && job.PagesProblem is null && job.Rotations.Count == 0) return;

        job.Pages = PageSelection.All;
        job.Rotations.Clear();
        job.NotifySummaryChanged();

        ShowPages();
        _ = RefreshAsync();
    }

    private void RemoveJob_Click(object sender, RoutedEventArgs e)
    {
        int index = JobList.SelectedIndex;
        if (index < 0) return;

        _jobs.RemoveAt(index);
        JobList.SelectedIndex = Math.Min(index, _jobs.Count - 1);
        _ = RefreshAsync();
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => ClearPool();

    /// <summary>Empties the pool and the preview with it.</summary>
    private void ClearPool()
    {
        if (_jobs.Count == 0) return;

        _jobs.Clear();
        ShowPages();
        _imposed = null;
        _layout = null;
        _sheetIndex = 0;
        _sheetCount = 0;
        _ = RefreshAsync();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => Move(-1);

    private void MoveDown_Click(object sender, RoutedEventArgs e) => Move(+1);

    private void Move(int delta)
    {
        int index = JobList.SelectedIndex;
        int target = index + delta;
        if (index < 0 || target < 0 || target >= _jobs.Count) return;

        _jobs.Move(index, target);
        JobList.SelectedIndex = target;
        _ = RefreshAsync();
    }

    private void JobList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Show the selected job's own page range without treating it as an edit.
        ShowPages();

        ShowSheetOf(JobList.SelectedIndex);
        UpdateControls();
    }

    /// <summary>Writes the selected job's pages into the box without it counting as an edit.</summary>
    private void ShowPages()
    {
        _suppressPagesEdit = true;
        var job = JobList.SelectedItem as JobItem;
        PagesBox.Text = job?.PagesText ?? string.Empty;
        _suppressPagesEdit = false;
        Mark(PagesBox, job?.PagesProblem is null);
    }

    /// <summary>Applies the "Pages" box to the selected job, e.g. 1-4,7 or 3-.</summary>
    private void Pages_Changed(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded || _suppressPagesEdit) return;
        if (JobList.SelectedItem is not JobItem job) return;

        // What does not make sense is explained by the refresh - and never
        // silently prints the wrong pages.
        job.EnterPages(PagesBox.Text);
        _sheetIndex = 0;
        _debounce.Stop();
        _debounce.Start();
    }

    // ---------- layout settings ----------

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked || clicked.Tag is not string tag) return;

        foreach (var preset in Presets)
            preset.IsChecked = ReferenceEquals(preset, clicked);

        SelectDuplex(_bookletSides.Switch(_booklet, tag == "booklet", SelectedDuplex()));

        if (tag == "booklet")
        {
            _booklet = true;
        }
        else
        {
            var parts = tag.Split('x');
            _booklet = false;
            _rows = int.Parse(parts[0], CultureInfo.InvariantCulture);
            _columns = int.Parse(parts[1], CultureInfo.InvariantCulture);
        }

        // The box is meant to show the layout in force; without this the buttons
        // would change the layout and leave it showing a stale value.
        ShowGrid();

        _sheetIndex = 0;
        _ = RefreshAsync();
    }

    /// <summary>
    /// The grid box is the way to any layout the presets do not cover - 2x3,
    /// 1x4, 4x4. Presets write into it, so the two never disagree.
    /// </summary>
    private void Grid_Changed(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded || _suppressGridEdit) return;

        _debounce.Stop();
        _debounce.Start();
        // The refresh explains what is wrong with it.
        if (!NUpGrid.TryParse(GridBox.Text, out int rows, out int columns)) return;

        _rows = rows;
        _columns = columns;
        _booklet = false;

        // Only the buttons, deliberately: rewriting the box here would rewrite
        // it under the caret. Typing "2x3" passes through "2", which parses as a
        // count of two - the box would become "1x2" after the first keystroke and
        // the rest of what you typed would land after it.
        HighlightPresets();

        _sheetIndex = 0;
    }

    /// <summary>Writes the grid box without it counting as an edit.</summary>
    private void ShowGrid()
    {
        _suppressGridEdit = true;
        GridBox.Text = _booklet ? Strings.Get("GridBooklet") : NUpGrid.Format(_rows, _columns);
        GridBox.IsEnabled = !_booklet;
        Mark(GridBox, valid: true);
        _suppressGridEdit = false;
    }

    private void Paper_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _ = RefreshAsync();
    }

    private void Debounced_Changed(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _debounce.Stop();
        _debounce.Start();
    }

    private void Duplex_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        // The status says how much paper that takes and whether it suits a booklet.
        ReleaseChangedProfile();
        UpdateControls();
    }

    private void SelectDuplex(DuplexMode mode) =>
        DuplexBox.SelectedItem = DuplexChoices.FirstOrDefault(choice => choice.Mode == mode) ?? DuplexChoices[0];

    private double MarginMm() => InputCheck.TryMillimetres(MarginBox.Text, out double mm) ? mm : _marginMm;

    private static void Mark(TextBox box, bool valid) =>
        box.Foreground = valid ? SystemColors.ControlTextBrush : System.Windows.Media.Brushes.Firebrick;

    /// <summary>
    /// What is wrong with the boxes, in a sentence, or null when all of them
    /// make sense. Marks the ones that do not.
    /// </summary>
    private string? CheckInput()
    {
        bool grid = _booklet || NUpGrid.TryParse(GridBox.Text, out _, out _);
        Mark(GridBox, grid);

        bool margin = InputCheck.TryMillimetres(MarginBox.Text, out double marginMm);
        Mark(MarginBox, margin);
        if (margin) _marginMm = marginMm;

        bool gutter = InputCheck.TryMillimetres(GutterBox.Text, out double gutterMm);
        Mark(GutterBox, gutter);
        if (gutter) _gutterMm = gutterMm;

        // Every job, not only the selected one: all of them are printed.
        string? pages = _jobs.Select(job => job.PagesProblem).FirstOrDefault(problem => problem is not null);
        Mark(PagesBox, (JobList.SelectedItem as JobItem)?.PagesProblem is null);

        // The box a message talks about has to be on screen.
        if (!grid || !margin || !gutter) MoreToggle.IsChecked = true;

        return !grid ? Strings.Get("ErrorGrid")
            : !margin ? Strings.Format("ErrorMillimetres", Strings.Get("Margin"))
            : !gutter ? Strings.Format("ErrorMillimetres", Strings.Get("Gutter"))
            : pages;
    }

    /// <summary>
    /// Applies what was typed a moment ago. Pressing Enter right after an edit
    /// would otherwise print the sheet from before it.
    /// </summary>
    private async Task ApplyPendingEditsAsync()
    {
        if (!_debounce.IsEnabled) return;
        _debounce.Stop();
        await RefreshAsync();
    }

    // ---------- imposition & preview ----------

    private async Task RefreshAsync()
    {
        _work?.Cancel();
        var cancellation = new CancellationTokenSource();
        _work = cancellation;
        var token = cancellation.Token;

        ReleaseChangedProfile();
        _problem = CheckInput();
        if (_problem is not null)
        {
            ShowNoSheet();
            return;
        }

        var documents = _jobs.Select(job => job.Pdf).ToList();
        var selections = _jobs.Select(job => job.Pages).ToList();
        // Copy the turns out of the jobs: the imposition runs off the UI thread.
        var rotations = _jobs
            .Select((job, index) => (index, turns: new Dictionary<int, int>(job.Rotations)))
            .ToDictionary(entry => entry.index, entry => entry.turns);
        if (documents.Count == 0)
        {
            ShowNoSheet();
            return;
        }

        var paper = PaperSizes.ByName((string)PaperBox.SelectedItem) ?? PaperSizes.A4;
        double marginMm = MarginMm();
        double gutter = GutterPoints();
        bool booklet = _booklet;
        // A new imposer per run: watermark and borders are part of its configuration.
        var imposer = new PdfImposer
        {
            Watermark = string.IsNullOrWhiteSpace(WatermarkBox.Text)
                ? null
                : new Watermark { Text = WatermarkBox.Text.Trim() },
            PageBorder = BorderToggle.IsChecked == true ? new PageBorder() : null,
        };
        var settings = ImpositionSettings.NUp(_rows, _columns) with
        {
            SheetSize = paper,
            Margins = PtMargins.UniformMm(marginMm),
            GutterX = gutter,
            GutterY = gutter,
        };

        StatusText.Text = Strings.Get("Imposing");
        try
        {
            var (imposed, sheets, layout) = await Task.Run(() =>
            {
                // Composing in two steps rather than calling ImposeToPdf keeps the
                // layout, which is what lets a right-click find the page it hit.
                var sourcePages = PdfImposer.ReadPageSizes(documents, selections)
                    .Select(page => rotations.TryGetValue(page.DocumentIndex, out var turns) &&
                                    turns.TryGetValue(page.PageIndex + 1, out int degrees)
                        ? page with { Rotation = degrees }
                        : page)
                    .ToList();
                ImpositionResult result = booklet
                    ? new BookletImposer().Impose(sourcePages, paper, PtMargins.UniformMm(marginMm), gutter)
                    : new NUpImposer().Impose(sourcePages, settings);
                byte[] pdf = imposer.Compose(documents, result);
                return (pdf, PdfRasterizer.PageSizes(pdf).Count, result);
            }, token);

            if (token.IsCancellationRequested) return;

            _imposed = imposed;
            _sheetCount = sheets;
            _layout = layout;
            _sheetIndex = Math.Clamp(_sheetIndex, 0, Math.Max(0, sheets - 1));
            await ShowSheetAsync(token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer change - nothing to report.
        }
        catch (Exception ex)
        {
            // Superseded meanwhile: the newer run says what holds now.
            if (!ReferenceEquals(_work, cancellation)) return;
            _problem = ErrorText.For(ex);
            // Margin and gutter are what to change then.
            if (ex is KnownProblemException { Problem: KnownProblem.NoRoomForCells }) MoreToggle.IsChecked = true;
            ShowNoSheet();
        }
        finally
        {
            if (ReferenceEquals(_work, cancellation)) UpdateControls();
        }
    }

    private void ShowNoSheet()
    {
        _imposed = null;
        _sheetCount = 0;
        _layout = null;
        PreviewImage.Source = null;
        UpdateControls();
    }

    private async Task ShowSheetAsync(CancellationToken token)
    {
        byte[]? pdf = _imposed;
        if (pdf is null || _sheetCount == 0) return;

        int index = _sheetIndex;
        byte[] png = await Task.Run(() => PdfRasterizer.RenderPagePng(pdf, index, PreviewDpi), token);
        if (token.IsCancellationRequested) return;

        var image = new BitmapImage();
        using (var stream = new MemoryStream(png))
        {
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // decode now so the stream can go
            image.StreamSource = stream;
            image.EndInit();
        }
        PreviewImage.Source = image;
        UpdateControls();
    }

    // ---------- removing pages from the preview ----------

    /// <summary>
    /// Right-clicking a page offers to drop it. This is the direct way to say
    /// "not that one"; the Pages box is the same thing spelled out.
    /// </summary>
    private void Preview_RightClick(object sender, MouseButtonEventArgs e)
    {
        var hit = PlacedPageAt(e.GetPosition(PreviewImage));
        if (hit is null) return;

        var job = _jobs[hit.Source.DocumentIndex];
        int pageNumber = hit.Source.PageIndex + 1;

        var menu = new ContextMenu { PlacementTarget = PreviewImage };
        var remove = new MenuItem { Header = Strings.Format("RemovePage", pageNumber, job.Name) };
        remove.Click += (_, _) => RemovePage(job, pageNumber);
        menu.Items.Add(remove);

        var rotate = new MenuItem { Header = Strings.Format("TurnPage", pageNumber) };
        rotate.Click += (_, _) => RotatePage(job, pageNumber, 90);
        menu.Items.Add(rotate);

        if (job.Rotations.ContainsKey(pageNumber))
        {
            var straighten = new MenuItem { Header = Strings.Format("StraightenPage", pageNumber) };
            straighten.Click += (_, _) => RotatePage(job, pageNumber, 0, absolute: true);
            menu.Items.Add(straighten);
        }

        if (!job.Pages.IsAll)
        {
            var restore = new MenuItem { Header = Strings.Format("RestorePages", job.Name) };
            restore.Click += (_, _) => SetJobPages(job, PageSelection.All);
            menu.Items.Add(restore);
        }

        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>Which placed page sits under a point on the preview image.</summary>
    private PlacedPage? PlacedPageAt(Point position)
    {
        if (_layout is null || _sheetIndex >= _layout.Sheets.Count) return null;
        if (PreviewImage.ActualWidth <= 0 || PreviewImage.ActualHeight <= 0) return null;

        // The image shows exactly one sheet, so this is a straight scale from
        // control pixels to sheet points.
        var sheet = _layout.Sheets[_sheetIndex];
        double x = position.X / PreviewImage.ActualWidth * sheet.Size.Width;
        double y = position.Y / PreviewImage.ActualHeight * sheet.Size.Height;

        foreach (var placed in sheet.Pages)
        {
            var rect = placed.DestRect;
            if (x >= rect.X && x <= rect.Right && y >= rect.Y && y <= rect.Bottom) return placed;
        }
        return null;
    }

    private void RemovePage(JobItem job, int pageNumber)
    {
        var kept = Enumerable.Range(1, job.PageCount)
            .Where(number => number != pageNumber && job.Pages.Includes(number))
            .ToList();

        // Something has to be left to impose, across the whole pool.
        int remaining = kept.Count + _jobs.Where(other => !ReferenceEquals(other, job))
            .Sum(other => Enumerable.Range(1, other.PageCount).Count(other.Pages.Includes));
        if (remaining == 0)
        {
            StatusText.Text = Strings.Get("LastPage");
            return;
        }

        SetJobPages(job, PageSelection.FromPages(kept));
    }

    /// <summary>Turns one page, either by a further quarter or back to upright.</summary>
    private void RotatePage(JobItem job, int pageNumber, int degrees, bool absolute = false)
    {
        int current = job.Rotations.TryGetValue(pageNumber, out int existing) ? existing : 0;
        int turned = absolute ? degrees : (current + degrees) % 360;

        if (turned == 0) job.Rotations.Remove(pageNumber);
        else job.Rotations[pageNumber] = turned;

        job.NotifySummaryChanged();
        _ = RefreshAsync();
    }

    private void SetJobPages(JobItem job, PageSelection pages)
    {
        job.Pages = pages;

        if (ReferenceEquals(JobList.SelectedItem, job)) ShowPages();

        _sheetIndex = 0;
        _ = RefreshAsync();
    }

    // ---------- layout profiles ----------

    /// <summary>Applying a saved layout: one selection instead of five settings.</summary>
    private void Profile_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _suppressProfile || ProfileBox.SelectedItem is not LayoutProfile profile) return;

        // Half applied it differs from itself, which would let go of it again.
        _suppressProfile = true;
        _booklet = profile.Booklet;
        _rows = Math.Max(1, profile.Rows);
        _columns = Math.Max(1, profile.Columns);
        if (Papers.Contains(profile.Paper)) PaperBox.SelectedItem = profile.Paper;
        MarginBox.Text = profile.MarginMm.ToString(CultureInfo.CurrentCulture);
        GutterBox.Text = MmFromPoints(profile.Gutter).ToString(CultureInfo.CurrentCulture);
        BorderToggle.IsChecked = profile.PageBorders;
        WatermarkBox.Text = profile.Watermark ?? string.Empty;
        if (DuplexModes.TryParse(profile.Duplex, out var duplex))
            DuplexBox.SelectedItem = DuplexChoices.FirstOrDefault(choice => choice.Mode == duplex) ?? DuplexChoices[0];

        CheckMatchingPreset();
        _suppressProfile = false;
        _sheetIndex = 0;
        _debounce.Stop();
        _ = RefreshAsync();
    }

    private void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        string name = ProfileBox.Text.Trim();
        if (name.Length == 0)
        {
            StatusText.Text = Strings.Get("ProfileNameMissing");
            return;
        }

        // Not worth keeping: it would come back as something nobody chose.
        if (CheckInput() is { } problem)
        {
            StatusText.Text = problem;
            return;
        }

        var profile = CurrentLayout(name);

        // Saving under an existing name replaces it, which is what "Save" means
        // everywhere else.
        int existing = ProfileIndex(name);
        // These settings are in force already; applying them again would only
        // replace the confirmation below with the usual summary.
        _suppressProfile = true;
        if (existing >= 0) _profiles[existing] = profile;
        else _profiles.Add(profile);
        ProfileBox.SelectedItem = profile;
        _suppressProfile = false;
        StatusText.Text = Strings.Format("ProfileSaved", name);
    }

    private int ProfileIndex(string name) => _profiles.ToList().FindIndex(p =>
        string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase));

    private LayoutProfile CurrentLayout(string name) => new()
    {
        Name = name,
        Rows = _rows,
        Columns = _columns,
        Booklet = _booklet,
        Paper = (string)PaperBox.SelectedItem,
        MarginMm = MarginMm(),
        Gutter = GutterPoints(),
        PageBorders = BorderToggle.IsChecked == true,
        Watermark = string.IsNullOrWhiteSpace(WatermarkBox.Text) ? null : WatermarkBox.Text.Trim(),
        Duplex = SelectedDuplex().ToString(),
    };

    /// <summary>
    /// Lets go of the selected profile once the settings differ from it, so
    /// that choosing it again brings it back - a box does not report choosing
    /// what is already selected. The name stays for saving the change.
    /// </summary>
    private void ReleaseChangedProfile()
    {
        if (_suppressProfile || ProfileBox.SelectedItem is not LayoutProfile profile || profile == CurrentLayout(profile.Name)) return;

        string name = ProfileBox.Text;
        _suppressProfile = true;
        ProfileBox.SelectedItem = null;
        ProfileBox.Text = name;
        _suppressProfile = false;
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        // By name: after a change to the settings nothing is selected any more.
        int index = ProfileIndex(ProfileBox.Text.Trim());
        if (index < 0) return;

        var profile = _profiles[index];
        var answer = MessageBox.Show(this, Strings.Format("DeleteProfileQuestion", profile.Name),
                                     Strings.Get("DeleteProfileTitle"), MessageBoxButton.YesNo,
                                     MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        _profiles.RemoveAt(index);
        ProfileBox.Text = string.Empty;
        StatusText.Text = Strings.Format("ProfileDeleted", profile.Name);
    }

    // ---------- the virtual printer ----------

    /// <summary>
    /// Creates or removes the Windows printer queue. This needs administrator
    /// rights once, so it goes through a UAC prompt rather than the app running
    /// elevated.
    /// </summary>
    private void PrinterSetup_Click(object sender, RoutedEventArgs e)
    {
        PrinterSetupButton.IsEnabled = false;
        try
        {
            if (PrinterSetup.IsRegistered())
            {
                StatusText.Text = PrinterSetup.Unregister()
                    ? Strings.Get("PrinterRemoved")
                    : Strings.Get("PrinterNotRemoved");
            }
            else
            {
                CreatePrinter();
            }
        }
        finally
        {
            PrinterSetupButton.IsEnabled = true;
            UpdatePrinterSetupButton();
        }
    }

    /// <summary>
    /// Creates the printer queue. Windows only accepts an IPP printer while the
    /// service behind it is answering, so the service has to be up *first* -
    /// getting that order wrong is the whole reason this is one method.
    /// </summary>
    /// <summary>
    /// Creates the printer queue, which Windows will only do while its endpoint
    /// answers.
    /// <para>
    /// Something has to be listening - but it does not have to be this app. On
    /// an installed machine the Windows service owns the port, and insisting on
    /// hosting it here would make the button do nothing: our own listener could
    /// not start, so the code would return before it ever asked for the printer.
    /// </para>
    /// </summary>
    private void CreatePrinter()
    {
        int port = CaptureService.DefaultPort;

        if (_service.IsRunning)
        {
            port = _service.Port;
        }
        else if (!CaptureService.IsAnswering(port))
        {
            // Nobody is serving it, so we will.
            SetCollecting(true);
            if (!_service.IsRunning || !CaptureService.IsAnswering(_service.Port))
            {
                StatusText.Text = Strings.Get("NothingListening");
                return;
            }
            port = _service.Port;
        }

        StatusText.Text = Strings.Get("CreatingPrinter");
        StatusText.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

        StatusText.Text = PrinterSetup.Register(port)
            ? Strings.Get("PrinterReady")
            : Strings.Get("PrinterNotCreated");
    }

    /// <summary>
    /// Offers to finish the setup the installer cannot do: creating the printer
    /// needs the user's own session, so it is asked for once, here.
    /// </summary>
    /// <summary>
    /// Offers to create the printer, once, when there is none.
    /// <para>
    /// This is the path for copies an installer cannot help: an .msix, or a run
    /// from source. An installed copy never gets here - the installer has made
    /// the printer already, and it does so without asking anybody for anything.
    /// </para>
    /// <para>
    /// Both the question and the answer are logged. An unexplained elevation
    /// prompt is alarming, for example from a copy left running in the
    /// background, so there has to be a record that it asked.
    /// </para>
    /// </summary>
    private void OfferPrinterSetup(AppSettings settings)
    {
        if (settings.PrinterSetupOffered || PrinterSetup.IsRegistered()) return;

        _printerSetupOffered = true;
        App.Log("no virtual printer found; asking whether to create one");
        var answer = MessageBox.Show(
            this,
            Strings.Get("OfferPrinter"),
            Strings.Get("OfferPrinterTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        App.Log($"answer to the printer question: {answer}");
        if (answer == MessageBoxResult.Yes) CreatePrinter();
        UpdatePrinterSetupButton();
    }

    private void UpdatePrinterSetupButton() =>
        PrinterSetupButton.Content = PrinterSetup.IsRegistered()
            ? Strings.Get("RemovePrinter")
            : Strings.Get("SetupPrinter");

    /// <summary>
    /// Turns the preview to the first sheet carrying a job. Without it, selecting
    /// one in the pool would have no visible effect, which would make the list
    /// look decorative - with several jobs pooled, "where did mine end up?" is
    /// the question it should answer.
    /// </summary>
    private void ShowSheetOf(int jobIndex)
    {
        if (jobIndex < 0 || _layout is null || _sheetCount == 0) return;

        for (int sheet = 0; sheet < _layout.Sheets.Count && sheet < _sheetCount; sheet++)
        {
            if (!_layout.Sheets[sheet].Pages.Any(page => page.Source.DocumentIndex == jobIndex)) continue;
            if (sheet == _sheetIndex) return;

            _sheetIndex = sheet;
            _ = ShowSheetAsync(CancellationToken.None);
            return;
        }
    }

    private void PrevSheet_Click(object sender, RoutedEventArgs e) => StepSheet(-1);

    private void NextSheet_Click(object sender, RoutedEventArgs e) => StepSheet(+1);

    private void StepSheet(int delta)
    {
        int target = _sheetIndex + delta;
        if (target < 0 || target >= _sheetCount) return;

        _sheetIndex = target;
        // Page turns only repaint - no need to impose again.
        _ = ShowSheetAsync(CancellationToken.None);
    }

    // ---------- output ----------

    private async void Print_Click(object sender, RoutedEventArgs e) => await PrintAsync();

    /// <summary>
    /// The usual end of a job: print, empty the pool, put the window away. What
    /// has been printed is dealt with, and leaving it in the pool only risks it
    /// going out again with the next job. Collecting carries on in the tray.
    /// </summary>
    private async void PrintAndClose_Click(object sender, RoutedEventArgs e)
    {
        if (await PrintAsync()) Close();
    }

    /// <summary>Prints the imposed document. False when nothing was sent.</summary>
    private async Task<bool> PrintAsync()
    {
        await ApplyPendingEditsAsync();
        if (_imposed is null) return false;
        if (PrinterBox.SelectedItem is not string printer)
        {
            MessageBox.Show(this, Strings.Get("ChoosePrinter"), "Open-LeanPrint",
                            MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        byte[] pdf = _imposed;
        PrintButton.IsEnabled = false;
        PrintCloseButton.IsEnabled = false;
        StatusText.Text = Strings.Format("PrintingTo", printer);
        try
        {
            var duplex = SelectedDuplex();
            var report = await Task.Run(() => PdfPrinter.Print(pdf, printer, new PrintOptions
            {
                Dpi = PrintDpi,
                Duplex = duplex,
                JobName = _jobs.Count == 1 ? $"Open-LeanPrint - {_jobs[0].Name}" : "Open-LeanPrint",
            }));
            // Reporting the duplex mode that was applied, not the one that was
            // asked for: they differ when the printer cannot do it, and the user
            // has no other way to tell from inside the app.
            string sides = report.DuplexUnsupported
                ? Strings.Get("SidesUnsupported")
                : report.Duplex switch
                {
                    DuplexMode.Simplex => Strings.Get("SidesSimplex"),
                    DuplexMode.LongEdge => Strings.Get("SidesLong"),
                    DuplexMode.ShortEdge => Strings.Get("SidesShort"),
                    _ => Strings.Get("SidesPrinter"),
                };
            StatusText.Text = Strings.Count("Sent", report.Sheets, report.PrinterName,
                                            string.Join("/", report.PaperNames)) + " " + sides;
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ErrorText.For(ex), Strings.Get("PrintFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            UpdateControls();
            return false;
        }
        finally
        {
            PrintButton.IsEnabled = _imposed is not null;
            PrintCloseButton.IsEnabled = _imposed is not null;
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        await ApplyPendingEditsAsync();
        if (_imposed is null) return;

        string suggested = _jobs.Count > 0
            ? $"{Path.GetFileNameWithoutExtension(_jobs[0].Name)}-{LayoutTag()}.pdf"
            : $"openleanprint-{LayoutTag()}.pdf";

        var dialog = new SaveFileDialog
        {
            Title = Strings.Get("SavePdfTitle"),
            Filter = Strings.Get("FilterPdf"),
            FileName = suggested,
            DefaultExt = ".pdf",
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            File.WriteAllBytes(dialog.FileName, _imposed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ErrorText.For(ex), Strings.Get("SavePdfTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        StatusText.Text = Strings.Format("Saved", Path.GetFileName(dialog.FileName), _imposed.Length);
    }

    // ---------- ui state ----------

    private string LayoutTag() => _booklet
        ? Strings.Get("FileTagBooklet")
        : Strings.Format("FileTagGrid", _rows, _columns);

    private string LayoutDescription() =>
        _booklet
            ? Strings.Format("OnPaperBooklet", PaperBox.SelectedItem)
            : Strings.Format("OnPaperGrid", _rows, _columns, PaperBox.SelectedItem);

    private void UpdateControls()
    {
        bool hasJobs = _jobs.Count > 0;
        bool hasSheets = _imposed is not null && _sheetCount > 0;
        bool hasSelection = JobList.SelectedIndex >= 0;

        EmptyPoolHint.Visibility = hasJobs ? Visibility.Collapsed : Visibility.Visible;
        SheetShadow.Visibility = hasSheets ? Visibility.Visible : Visibility.Collapsed;
        PreviewHint.Visibility = hasSheets ? Visibility.Collapsed : Visibility.Visible;
        // Where one looks for the sheet is where the reason for its absence belongs.
        PreviewHint.Text = _problem ?? Strings.Get("PreviewHint");

        RemoveButton.IsEnabled = hasSelection;
        UpButton.IsEnabled = hasSelection && JobList.SelectedIndex > 0;
        DownButton.IsEnabled = hasSelection && JobList.SelectedIndex < _jobs.Count - 1;
        ClearButton.IsEnabled = hasJobs;
        PrintButton.IsEnabled = hasSheets;
        PrintCloseButton.IsEnabled = hasSheets;
        SaveButton.IsEnabled = hasSheets;
        PrevSheet.IsEnabled = hasSheets && _sheetIndex > 0;
        NextSheet.IsEnabled = hasSheets && _sheetIndex < _sheetCount - 1;

        SheetLabel.Text = hasSheets ? Strings.Format("SheetOf", _sheetIndex + 1, _sheetCount) : "—";
        PreviewTip.Visibility = hasSheets ? Visibility.Visible : Visibility.Hidden;

        if (_problem is not null)
        {
            StatusText.Text = _problem;
            return;
        }

        if (!hasJobs)
        {
            StatusText.Text = Strings.Get("NoJobs");
            return;
        }

        int pages = _jobs.Sum(job => job.Pages.IsAll
            ? job.PageCount
            : Enumerable.Range(1, job.PageCount).Count(job.Pages.Includes));
        string pool = $"{Strings.Count("Jobs", _jobs.Count)} · {Strings.Count("Pages", pages)}";
        StatusText.Text = hasSheets
            ? $"{pool} → {PaperText.For(_sheetCount, SelectedDuplex())} · {LayoutDescription()}"
            : pool;
        if (hasSheets && _booklet && PaperText.EmptyBookletPages(pages) is > 0 and var empty)
            StatusText.Text += Environment.NewLine + Strings.Count("BookletEmpty", empty, pages + empty);
        if (hasSheets && !BookletSides.Suits(_booklet, SelectedDuplex()))
            StatusText.Text += Environment.NewLine + Strings.Format("BookletSidesHint", Strings.Get("DuplexShort"));
    }
}
