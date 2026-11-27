using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Watchtower.App.Draft;
using Watchtower.Draft.Data;
using Watchtower.Draft.Data.Storage;

namespace Watchtower.App.Settings;

/// <summary>Draft data tab: bracket, cached hero statistics, update / cancel / roll back, STRATZ token.</summary>
public partial class SettingsWindow
{
    public const string StratzTokenPage = "https://stratz.com/api";

    private bool _loadingDraftData;
    private bool _wasSyncing;
    private int _statusVersion;

    private sealed record BracketItem(Bracket Bracket, string Name)
    {
        public override string ToString() => Name; // what screen readers announce
    }

    private void LoadDraftDataControls()
    {
        _loadingDraftData = true;
        try
        {
            var items = Brackets.Every.Select(b => new BracketItem(b, b.DisplayName())).ToList();
            BracketBox.ItemsSource = items;
            BracketBox.SelectedItem = items.First(i => i.Bracket == _meta.SelectedBracket);
        }
        finally
        {
            _loadingDraftData = false;
        }

        MetaPath.Text = _meta.Store.Directory;
        LoadDraftPanelControls();
        _meta.Changed += OnMetaChanged;
        Closed += (_, _) => _meta.Changed -= OnMetaChanged;
        _wasSyncing = _meta.IsSyncing;
        RefreshTokenStatus();
        RefreshMetaStatus();
        RefreshMetaButtons();
        RefreshCaptureStatus();
    }

    private void OnMetaChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(RefreshMetaButtons);

    /// <summary>Buttons and progress; cheap, so it also runs every second with the Status refresh.</summary>
    private void RefreshMetaButtons()
    {
        var syncing = _meta.IsSyncing;
        var canUseNetwork = _meta.CanUseNetwork();
        MetaUpdateButton.IsEnabled = !syncing && canUseNetwork;
        MetaCancelButton.IsEnabled = syncing;
        MetaRollbackButton.IsEnabled = !syncing;
        TokenTestButton.IsEnabled = canUseNetwork;
        MetaProgressBar.Visibility = syncing ? Visibility.Visible : Visibility.Collapsed;
        if (syncing && _meta.Progress is { } progress)
        {
            MetaProgressBar.Value = progress.Fraction;
            MetaProgressText.Text = $"{progress.Message} {progress.Fraction.ToString("P0", CultureInfo.CurrentCulture)}";
        }
        else if (!canUseNetwork)
        {
            MetaProgressText.Text = "Updates are available outside matches.";
        }
        else if (_meta.LastResult is { } result && !syncing)
        {
            MetaProgressText.Text = result.Describe();
        }
        else if (!syncing)
        {
            MetaProgressText.Text = string.Empty;
        }

        if (syncing != _wasSyncing)
        {
            _wasSyncing = syncing;
            if (!syncing)
            {
                RefreshMetaStatus();
                RefreshTokenStatus();
            }
        }
    }

    /// <summary>What is cached for the selected bracket, then (in the background) how fast it loads.</summary>
    private void RefreshMetaStatus()
    {
        var bracket = _meta.SelectedBracket;
        var info = _meta.Store.GetInfo(bracket);
        var version = ++_statusVersion;
        if (info is null)
        {
            MetaDot.Fill = Amber;
            MetaStatusText.Text = $"No {bracket.DisplayName()} statistics yet. Click Update to download them.";
            MetaDetailText.Text = "The draft assistant needs this once; after that it works offline.";
            return;
        }

        var header = info.Header;
        var age = DateTimeOffset.UtcNow - header.FetchedAt;
        var stale = age > TimeSpan.FromDays(14);
        MetaDot.Fill = stale ? Amber : Green;
        MetaStatusText.Text = $"{MetaSources.DisplayName(header.Source)} · patch {header.Patch} · {header.HeroCount} heroes · updated {Ago(age)}";
        var detail = header.Source == MetaSources.Stratz
            ? $"Win rates per position and hero matchups for {(bracket == Bracket.All ? "all brackets" : bracket.DisplayName())}, plus ally synergy."
            : "Positions are estimated from lanes, matchups come from all brackets, and there is no ally synergy. A STRATZ token gives better numbers.";
        if (stale)
        {
            detail += $"\nThis data is {(int)age.TotalDays} days old; an update is recommended.";
        }

        MetaDetailText.Text = detail + "\nChecking the file...";
        _ = Task.Run(() => _meta.Store.Load(bracket)).ContinueWith(
            task => Dispatcher.BeginInvoke(() =>
            {
                if (version != _statusVersion)
                {
                    return;
                }

                MetaDetailText.Text = detail + "\n" + DescribeLoad(task.Result);
            }),
            TaskScheduler.Default);
    }

    private static string DescribeLoad(MetaLoadResult result) => result.Dataset is null
        ? $"The file cannot be used ({result.Problem}). Update to download it again."
        : $"Loads in {result.Elapsed.TotalMilliseconds:0} ms." + (result.UsedPrevious ? " (The newest file was damaged, so the previous one is used.)" : string.Empty);

    private static string Ago(TimeSpan age) => age.TotalMinutes switch
    {
        < 1 => "just now",
        < 90 => $"{Math.Max(1, (int)age.TotalMinutes)} minute(s) ago",
        < 60 * 36 => $"{(int)Math.Round(age.TotalHours)} hour(s) ago",
        _ => $"{(int)age.TotalDays} day(s) ago",
    };

    private void RefreshTokenStatus()
    {
        if (!_meta.Tokens.HasToken)
        {
            TokenStatusText.Text = "No token saved: updates use OpenDota.";
        }
        else if (_meta.Tokens.Load() is null)
        {
            TokenStatusText.Text = "A token is saved but cannot be read on this Windows account. Paste it again.";
        }
        else
        {
            TokenStatusText.Text = "A token is saved: updates use STRATZ (OpenDota if STRATZ fails).";
        }
    }

    private void BracketBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingDraftData || BracketBox.SelectedItem is not BracketItem item)
        {
            return;
        }

        _settings.Draft.Bracket = item.Bracket.ToString();
        _saveSettings();
        _applyDraftSettings();
        RefreshMetaStatus();
    }

    private void MetaUpdate_Click(object sender, RoutedEventArgs e)
    {
        _ = _meta.StartSync();
        RefreshMetaButtons();
    }

    private void MetaCancel_Click(object sender, RoutedEventArgs e) => _meta.Cancel();

    private void MetaRollback_Click(object sender, RoutedEventArgs e)
    {
        var restored = Brackets.Every.Count(b => _meta.Store.RollBack(b) is not null);
        MetaProgressText.Text = restored == 0
            ? "There is no earlier data to go back to."
            : $"Restored the earlier data for {restored} bracket(s). Click again to switch back.";
        RefreshMetaStatus();
    }

    private void TokenSave_Click(object sender, RoutedEventArgs e)
    {
        if (_meta.Tokens.Save(TokenBox.Password))
        {
            TokenBox.Clear();
            SetTokenMessage("Token saved. The next update uses STRATZ.", Green);
        }
        else
        {
            SetTokenMessage("That does not look like a token. Paste the whole token, without spaces.", Red);
        }

        RefreshTokenStatus();
    }

    private async void TokenTest_Click(object sender, RoutedEventArgs e)
    {
        var token = StratzTokenStore.Normalize(TokenBox.Password) ?? _meta.Tokens.Load();
        if (token is null)
        {
            SetTokenMessage("Paste a token first.", Amber);
            return;
        }

        TokenTestButton.IsEnabled = false;
        SetTokenMessage("Asking STRATZ...", Grey);
        try
        {
            var (ok, message) = await _meta.TestTokenAsync(token, CancellationToken.None);
            SetTokenMessage(message, ok ? Green : Red);
        }
        finally
        {
            TokenTestButton.IsEnabled = _meta.CanUseNetwork();
        }
    }

    private void TokenClear_Click(object sender, RoutedEventArgs e)
    {
        if (!_meta.Tokens.HasToken)
        {
            SetTokenMessage("No token is saved.", Grey);
            return;
        }

        if (MessageBox.Show(this, "Remove the saved STRATZ token? Updates will use OpenDota.", "Watchtower", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _meta.Tokens.Clear();
            SetTokenMessage("Token removed.", Grey);
            RefreshTokenStatus();
        }
    }

    private void TokenGet_Click(object sender, RoutedEventArgs e) => _openFile(StratzTokenPage);

    private void OpenMetaFolder_Click(object sender, RoutedEventArgs e) => _openFolder(_meta.Store.Directory);

    private void Calibrate_Click(object sender, RoutedEventArgs e) => _openCalibration();

    private readonly TextBox[] _favoriteBoxes = new TextBox[5];
    private bool _loadingDraftPanel;

    private CheckBox[] PinBoxes => [Pin1, Pin2, Pin3, Pin4, Pin5];

    private void LoadDraftPanelControls()
    {
        _loadingDraftPanel = true;
        try
        {
            var draft = _settings.Draft;
            SuggestionsBox.SelectedIndex = Math.Clamp(draft.SuggestionsPerPosition, 3, 5) - 3;
            CompactBox.IsChecked = draft.CompactView;
            for (var i = 0; i < 5; i++)
            {
                PinBoxes[i].IsChecked = draft.PinnedPositions.Contains(i + 1);
            }

            FavoriteModeBox.SelectedIndex = draft.FavoriteMode == Watchtower.Core.Configuration.FavoriteModes.Highlight ? 1 : 0;
            var heroes = _meta.Store.LoadHeroes();
            for (var i = 0; i < 5; i++)
            {
                var position = i + 1;
                FavoritesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var label = new TextBlock { Text = $"{position} · {Watchtower.Draft.Scoring.Positions.Name(position)}", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 8, 2) };
                var box = new TextBox { Margin = new Thickness(0, 2, 0, 2), Tag = position };
                box.Text = string.Join(", ", (draft.FavoritesByPosition.GetValueOrDefault(position.ToString(CultureInfo.InvariantCulture)) ?? [])
                    .Select(name => heroes?.Resolve(name)?.DisplayName ?? name));
                box.LostFocus += Favorites_Changed;
                Grid.SetRow(label, i);
                Grid.SetRow(box, i);
                Grid.SetColumn(box, 1);
                FavoritesGrid.Children.Add(label);
                FavoritesGrid.Children.Add(box);
                _favoriteBoxes[i] = box;
            }
        }
        finally
        {
            _loadingDraftPanel = false;
        }
    }

    private void DraftPanelOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDraftPanel || SuggestionsBox is null || FavoriteModeBox is null)
        {
            return;
        }

        var draft = _settings.Draft;
        draft.SuggestionsPerPosition = SuggestionsBox.SelectedIndex + 3;
        draft.CompactView = CompactBox.IsChecked == true;
        draft.PinnedPositions = Enumerable.Range(1, 5).Where(p => PinBoxes[p - 1].IsChecked == true).ToList();
        draft.FavoriteMode = (FavoriteModeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? Watchtower.Core.Configuration.FavoriteModes.Prioritize;
        _saveSettings();
        _applyDraftSettings();
    }

    private void Favorites_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingDraftPanel || sender is not TextBox { Tag: int position } box)
        {
            return;
        }

        var heroes = _meta.Store.LoadHeroes();
        var names = box.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var known = new List<string>();
        var unknown = new List<string>();
        foreach (var name in names)
        {
            if (heroes?.Resolve(name) is { } hero)
            {
                if (!known.Contains(hero.ShortName))
                {
                    known.Add(hero.ShortName);
                }
            }
            else
            {
                unknown.Add(name);
            }
        }

        var key = position.ToString(CultureInfo.InvariantCulture);
        if (known.Count == 0)
        {
            _settings.Draft.FavoritesByPosition.Remove(key);
        }
        else
        {
            _settings.Draft.FavoritesByPosition[key] = known;
        }

        box.Text = string.Join(", ", known.Select(n => heroes?.Resolve(n)?.DisplayName ?? n));
        FavoritesMessage.Text = heroes is null
            ? "The hero list is not downloaded yet, so names cannot be checked: update the meta data first."
            : unknown.Count == 0 ? string.Empty : $"Not recognised for position {position}: {string.Join(", ", unknown)}.";
        FavoritesMessage.Foreground = Red;
        _saveSettings();
        _applyDraftSettings();
    }

    /// <summary>Draft capture state and which slot layout the next draft uses (refreshed every second).</summary>
    private void RefreshCaptureStatus()
    {
        var status = _capture.Status;
        CaptureStatusText.Text = status.State switch
        {
            Watchtower.Draft.Vision.CaptureState.Capturing => $"Hero selection: reading the top bar ({status.Frames} scans, last {status.LastCaptureTime?.TotalMilliseconds ?? 0:0} ms).",
            Watchtower.Draft.Vision.CaptureState.Paused => "Hero selection, paused: " + status.Detail,
            _ => status.Frames > 0 ? $"Idle. The last draft was scanned {status.Frames} times." : "Idle: nothing is captured outside hero selection.",
        };

        var recognition = _recognizer.Current;
        var portraits = _recognizer.Matcher?.TemplateCount ?? 0;
        CaptureStatusText.Text += portraits == 0
            ? "\nHero portraits are not loaded yet (update the meta data)."
            : recognition is null
                ? $"\n{portraits} hero portraits ready for recognition."
                : $"\nLast draft: {recognition.Allies.Count} ally and {recognition.Enemies.Count} enemy picks recognised. Slot boxes: {recognition.Health.Message}";

        var client = _gsi.GetSnapshot().Connection == Watchtower.Gsi.State.GsiConnectionStatus.Connected
            ? Watchtower.Interop.GameWindow.GetClientBounds(Watchtower.Interop.GameWindow.FindDotaWindow())
            : null;
        CaptureLayoutText.Text = client is { } area
            ? $"Dota 2 at {area.Width}×{area.Height}: slot boxes {_slotLayouts.For(area.Width, area.Height).Source}."
            : $"Calibrated resolutions: {(_slotLayouts.Profiles.Count == 0 ? "none yet" : string.Join(", ", _slotLayouts.Profiles.Keys))}.";
    }

    private void SetTokenMessage(string text, System.Windows.Media.Brush brush)
    {
        TokenMessage.Text = text;
        TokenMessage.Foreground = brush;
    }
}
