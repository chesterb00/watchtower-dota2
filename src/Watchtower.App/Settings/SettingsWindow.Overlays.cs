using System.Windows;

namespace Watchtower.App.Settings;

/// <summary>Overlays tab: size and opacity (previewed live while dragging, saved on release).</summary>
public partial class SettingsWindow
{
    private bool _loadingOverlay;

    private void LoadOverlayControls()
    {
        _loadingOverlay = true;
        try
        {
            var overlay = _settings.Overlay;
            HudScaleSlider.Value = Math.Round(overlay.HudScale * 100);
            DraftScaleSlider.Value = Math.Round(overlay.DraftScale * 100);
            OpacitySlider.Value = Math.Round(overlay.HudOpacity * 100);
            OnlyWhenFocusedBox.IsChecked = overlay.OnlyWhenDotaFocused;
            HideFromCaptureBox.IsChecked = overlay.HideFromScreenCapture;
            UpdateAppearanceTexts();
        }
        finally
        {
            _loadingOverlay = false;
        }
    }

    private void Appearance_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (HudScaleText is null || DraftScaleText is null || OpacityText is null)
        {
            return; // still initialising
        }

        UpdateAppearanceTexts();
        if (_loadingOverlay)
        {
            return;
        }

        _settings.Overlay.HudScale = Math.Round(HudScaleSlider.Value) / 100;
        _settings.Overlay.DraftScale = Math.Round(DraftScaleSlider.Value) / 100;
        _settings.Overlay.HudOpacity = Math.Round(OpacitySlider.Value) / 100;
        _applyOverlaySettings();
    }

    private void Appearance_Committed(object sender, RoutedEventArgs e)
    {
        if (!_loadingOverlay)
        {
            _saveSettings();
        }
    }

    private void ResetPositions_Click(object sender, RoutedEventArgs e) => _resetOverlayPositions();

    private void UpdateAppearanceTexts()
    {
        HudScaleText.Text = $"{HudScaleSlider.Value:0}%";
        DraftScaleText.Text = $"{DraftScaleSlider.Value:0}%";
        OpacityText.Text = $"{OpacitySlider.Value:0}%";
    }
}
