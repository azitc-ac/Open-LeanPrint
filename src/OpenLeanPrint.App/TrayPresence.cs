using System.Windows;
using OpenLeanPrint.App.Localization;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace OpenLeanPrint.App;

/// <summary>
/// The tray icon. It exists so the app can keep collecting captured jobs after
/// its window is closed — printing from another application should still land
/// in the pool, and reopening the window should not be a new start.
/// <para>
/// WPF has no tray icon of its own, so this wraps WinForms' NotifyIcon. All
/// WinForms types stay behind this class.
/// </para>
/// </summary>
internal sealed class TrayPresence : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _collectItem;
    private readonly WinForms.ToolStripMenuItem _popUpItem;
    private bool _suppressCollectEvent;
    private bool _suppressPopUpEvent;

    public TrayPresence()
    {
        var showItem = new WinForms.ToolStripMenuItem(Strings.Get("TrayShow"));
        showItem.Click += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);

        _collectItem = new WinForms.ToolStripMenuItem(Strings.Get("Collect")) { CheckOnClick = true };
        _collectItem.CheckedChanged += (_, _) =>
        {
            if (!_suppressCollectEvent) CollectingChanged?.Invoke(this, _collectItem.Checked);
        };

        _popUpItem = new WinForms.ToolStripMenuItem(Strings.Get("TrayPopUp")) { CheckOnClick = true };
        _popUpItem.CheckedChanged += (_, _) =>
        {
            if (!_suppressPopUpEvent) ShowOnCaptureChanged?.Invoke(this, _popUpItem.Checked);
        };

        var exitItem = new WinForms.ToolStripMenuItem(Strings.Get("TrayExit"));
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(showItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_collectItem);
        menu.Items.Add(_popUpItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _icon = new WinForms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "Open-LeanPrint",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _icon.DoubleClick += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The user asked for the window back.</summary>
    public event EventHandler? ShowRequested;

    /// <summary>The user asked to quit for real.</summary>
    public event EventHandler? ExitRequested;

    /// <summary>The user toggled collecting from the tray menu.</summary>
    public event EventHandler<bool>? CollectingChanged;

    /// <summary>The user decided whether an arriving job should raise the window.</summary>
    public event EventHandler<bool>? ShowOnCaptureChanged;

    /// <summary>Mirrors the app's state into the menu without raising <see cref="CollectingChanged"/>.</summary>
    public void SetCollecting(bool collecting)
    {
        if (_collectItem.Checked == collecting) return;

        _suppressCollectEvent = true;
        _collectItem.Checked = collecting;
        _suppressCollectEvent = false;
    }

    /// <summary>Mirrors the app's state into the menu without raising <see cref="ShowOnCaptureChanged"/>.</summary>
    public void SetShowOnCapture(bool show)
    {
        if (_popUpItem.Checked == show) return;

        _suppressPopUpEvent = true;
        _popUpItem.Checked = show;
        _suppressPopUpEvent = false;
    }

    /// <summary>Shows a balloon — used when something happens while the window is hidden.</summary>
    public void Notify(string title, string text) =>
        _icon.ShowBalloonTip(4000, title, text, WinForms.ToolTipIcon.Info);

    private static Drawing.Icon LoadIcon()
    {
        // The component form works no matter which assembly hosts the window.
        var uri = new Uri("pack://application:,,,/OpenLeanPrint;component/Assets/OpenLeanPrint.ico", UriKind.Absolute);
        using var stream = Application.GetResourceStream(uri)?.Stream
            ?? throw new InvalidOperationException("The application icon resource is missing.");
        return new Drawing.Icon(stream);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
