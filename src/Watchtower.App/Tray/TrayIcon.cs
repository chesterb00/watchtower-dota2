using System.Windows;
using Watchtower.Core;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Watchtower.App.Tray;

internal sealed record TrayActions(
    Action OpenSettings,
    Action<bool> SetOverlaysUnlocked,
    Action ResetOverlayPositions,
    Action<bool> SetTurbo,
    Action UndoLastKill,
    Action<bool> SetMuted,
    Action UpdateMetaData,
    Action CalibrateDraftSlots,
    Action OpenDataFolder,
    Action ShowFairPlay,
    Action Uninstall,
    Action Quit);

/// <summary>
/// System tray icon and menu. Items for later issues are shown disabled so the final menu layout is
/// visible from day one.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly WinForms.ToolStripMenuItem _unlockItem;
    private readonly WinForms.ToolStripMenuItem _turboItem;
    private readonly WinForms.ToolStripMenuItem _muteItem;
    private readonly Drawing.Icon _icon;
    private bool _updatingTurbo;
    private bool _updatingMute;

    public TrayIcon(TrayActions actions)
    {
        _icon = LoadIcon();
        _menu = new WinForms.ContextMenuStrip();

        _menu.Items.Add(new WinForms.ToolStripMenuItem($"{AppInfo.Name} {AppInfo.Version}") { Enabled = false });
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        AddItem("Settings…", actions.OpenSettings, isDefault: true);
        _unlockItem = new WinForms.ToolStripMenuItem("Unlock / reposition overlays") { CheckOnClick = true };
        _unlockItem.CheckedChanged += (_, _) => actions.SetOverlaysUnlocked(_unlockItem.Checked);
        _menu.Items.Add(_unlockItem);
        AddItem("Reset overlay positions", actions.ResetOverlayPositions);
        _turboItem = new WinForms.ToolStripMenuItem("Turbo timers (this match)") { CheckOnClick = true };
        _turboItem.CheckedChanged += (_, _) =>
        {
            if (!_updatingTurbo)
            {
                actions.SetTurbo(_turboItem.Checked);
            }
        };
        _menu.Items.Add(_turboItem);
        AddItem("Undo last Roshan/Tormentor kill", actions.UndoLastKill);
        _muteItem = new WinForms.ToolStripMenuItem("Mute sound alerts") { CheckOnClick = true };
        _muteItem.CheckedChanged += (_, _) =>
        {
            if (!_updatingMute)
            {
                actions.SetMuted(_muteItem.Checked);
            }
        };
        _menu.Items.Add(_muteItem);
        AddItem("Calibrate draft slots…", actions.CalibrateDraftSlots);
        AddItem("Update patch && meta data", actions.UpdateMetaData);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        AddItem("Open data folder", actions.OpenDataFolder);
        AddItem("Fair-play rules", actions.ShowFairPlay);
        AddItem("Uninstall…", actions.Uninstall);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        AddItem("Quit", actions.Quit);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _icon,
            Text = $"{AppInfo.Name}: waiting for Dota 2",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                actions.OpenSettings();
            }
        };
    }

    /// <summary>Updates the hover text (Windows limits it to 127 characters).</summary>
    public void SetStatus(string status)
    {
        var text = $"{AppInfo.Name}: {status}";
        _notifyIcon.Text = text.Length <= 127 ? text : text[..127];
    }

    /// <summary>Reflects Turbo changes made elsewhere (e.g. automatic reset at the end of a match).</summary>
    public void SetTurboChecked(bool turbo)
    {
        _updatingTurbo = true;
        try
        {
            _turboItem.Checked = turbo;
        }
        finally
        {
            _updatingTurbo = false;
        }
    }

    public void SetMutedChecked(bool muted)
    {
        _updatingMute = true;
        try
        {
            _muteItem.Checked = muted;
        }
        finally
        {
            _updatingMute = false;
        }
    }

    /// <summary>Shows a Windows notification from the tray. Never takes focus.</summary>
    public void ShowNotice(string title, string message, bool isError) =>
        _notifyIcon.ShowBalloonTip(10_000, $"{AppInfo.Name}: {title}", message, isError ? WinForms.ToolTipIcon.Error : WinForms.ToolTipIcon.Warning);

    /// <summary>An informational notification (no warning sign).</summary>
    public void ShowInfo(string title, string message) =>
        _notifyIcon.ShowBalloonTip(10_000, $"{AppInfo.Name}: {title}", message, WinForms.ToolTipIcon.Info);

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }

    private void AddItem(string text, Action onClick, bool isDefault = false)
    {
        var item = new WinForms.ToolStripMenuItem(text);
        if (isDefault)
        {
            item.Font = new Drawing.Font(item.Font, Drawing.FontStyle.Bold);
        }

        item.Click += (_, _) => onClick();
        _menu.Items.Add(item);
    }

    private void AddPlanned(string text) =>
        _menu.Items.Add(new WinForms.ToolStripMenuItem(text + " (planned)") { Enabled = false });

    private static Drawing.Icon LoadIcon()
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/watchtower.ico"))
            ?? throw new InvalidOperationException("Tray icon resource is missing");
        using var stream = resource.Stream;
        return new Drawing.Icon(stream, WinForms.SystemInformation.SmallIconSize);
    }
}
