using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using Watchtower.Core.Configuration;
using Watchtower.Timers.Config;

namespace Watchtower.App.Settings;

/// <summary>Backup tab: export, import and reset-everything.</summary>
public partial class SettingsWindow
{
    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Watchtower settings",
            Filter = "Watchtower settings (*.json)|*.json",
            FileName = $"watchtower-settings-{DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.json",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, SettingsBundle.Create(_settings, _timers.ReadText(), DateTimeOffset.Now));
            ShowBackupMessage($"Exported to {dialog.FileName}.", Green);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowBackupMessage("Export failed: " + ex.Message, Red);
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import Watchtower settings",
            Filter = "Watchtower settings (*.json)|*.json",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        string text;
        try
        {
            text = File.ReadAllText(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowBackupMessage("Import failed: " + ex.Message, Red);
            return;
        }

        if (!SettingsBundle.TryRead(text, out var imported, out var timersText, out var error))
        {
            ShowBackupMessage(error!, Red);
            return;
        }

        if (timersText is not null && TimerConfigLoader.Load(timersText) is { IsValid: false } bad)
        {
            ShowBackupMessage("Not imported: the timers in that file are invalid.\n" + string.Join("\n", bad.Errors.Take(5)), Red);
            return;
        }

        var answer = MessageBox.Show(
            this,
            $"Import settings from {Path.GetFileName(dialog.FileName)}?\n\nThis replaces your timers, hotkeys, overlay and audio preferences. Your current timers are kept as timers.jsonc.bak; your Dota connection and audio device are not changed.",
            "Watchtower",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK)
        {
            return;
        }

        SettingsBundle.ApplyPortable(imported!, _settings);
        _saveSettings();
        if (timersText is not null)
        {
            _timers.Save(timersText);
        }

        _applyAllSettings();
        ReloadAllControls();
        ShowBackupMessage($"Imported {Path.GetFileName(dialog.FileName)}.", Green);
    }

    private void ResetAll_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            this,
            "Reset timers, hotkeys, overlay and audio preferences to the defaults?\n\nYour timers.jsonc is kept as timers.jsonc.bak. The Dota connection and audio device are not changed.",
            "Watchtower",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK)
        {
            return;
        }

        SettingsBundle.ResetPortable(_settings);
        _saveSettings();
        _timers.RestoreDefaults();
        _applyAllSettings();
        ReloadAllControls();
        ShowBackupMessage("Everything is back to the defaults.", Green);
    }

    private void ReloadAllControls()
    {
        LoadAudioControls();
        LoadOverlayControls();
        LoadTimerEditor();
        RefreshTimers();
        RefreshHotkeys();
    }

    private void ShowBackupMessage(string text, System.Windows.Media.Brush brush)
    {
        BackupMessage.Text = text;
        BackupMessage.Foreground = brush;
    }
}
