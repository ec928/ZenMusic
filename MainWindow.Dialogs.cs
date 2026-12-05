using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;
using ZenMusic.Audio;
using ZenMusic.Library;
using ZenMusic.Tagging;
using ZenMusic.UI;

namespace ZenMusic;

public sealed partial class MainWindow
{
    private const int MaxFavouriteFolders = 10;
    private const int MaxRecentFolders = 12;
    private CancellationTokenSource? _rgScanCts;

    private async Task SwitchToFolderAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            await ShowErrorDialogAsync("Folder unavailable", $"The folder could not be found:\n{path}");
            return;
        }
        _settings.MusicFolder = path;
        RecordRecentFolder(path);
        _settings.Save();
        await ScanFolderAsync(path);
    }

    private void RecordRecentFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string normalized = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (_settings.FavouriteFolders.Any(f => string.Equals(f.TrimEnd('\\', '/'), normalized, StringComparison.OrdinalIgnoreCase)))
            return;
        _settings.RecentFolders.RemoveAll(f => string.Equals(f.TrimEnd('\\', '/'), normalized, StringComparison.OrdinalIgnoreCase));
        _settings.RecentFolders.Insert(0, normalized);
        if (_settings.RecentFolders.Count > MaxRecentFolders)
            _settings.RecentFolders.RemoveRange(MaxRecentFolders, _settings.RecentFolders.Count - MaxRecentFolders);
    }

    private void RecentFoldersMenu_Opening(object sender, object e)
    {
        BuildRecentFoldersFlyoutContent();
    }

    private void BuildRecentFoldersFlyoutContent()
    {
        var panel = new StackPanel { MinWidth = 300, MaxWidth = 420 };
        var favs = _settings.FavouriteFolders;
        var favSet = new HashSet<string>(favs.Select(f => f.TrimEnd('\\', '/')), StringComparer.OrdinalIgnoreCase);

        var openRowContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        openRowContent.Children.Add(new FontIcon
        {
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Glyph = "\uE838",
            FontSize = 13,
            Opacity = 0.85
        });
        openRowContent.Children.Add(new TextBlock
        {
            Text = "Open music folder...  (Ctrl+O)",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold
        });
        var openBtn = new Button
        {
            Style = (Style)RootGrid.Resources["FolderMenuRowButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 7, 10, 7),
            Content = openRowContent
        };
        openBtn.Click += (_, e) =>
        {
            RecentFoldersMenu.Hide();
            OpenFolderBtn_Click(openBtn, e);
        };
        panel.Children.Add(openBtn);

        if (!string.IsNullOrWhiteSpace(_settings.MusicFolder) && Directory.Exists(_settings.MusicFolder))
        {
            var rescanRowContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            rescanRowContent.Children.Add(new FontIcon
            {
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                Glyph = "\uE72C",
                FontSize = 13,
                Opacity = 0.85
            });
            rescanRowContent.Children.Add(new TextBlock
            {
                Text = "Rescan current folder",
                FontSize = 13
            });
            var rescanBtn = new Button
            {
                Style = (Style)RootGrid.Resources["FolderMenuRowButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 6, 10, 6),
                Content = rescanRowContent
            };
            rescanBtn.Click += (_, e) =>
            {
                RecentFoldersMenu.Hide();
                RescanBtn_Click(rescanBtn, e);
            };
            panel.Children.Add(rescanBtn);
        }

        panel.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Style = (Style)RootGrid.Resources["FolderMenuDividerStyle"]
        });

        var favHeader = new TextBlock
        {
            Text = favs.Count > 0 ? $"Favourites ({favs.Count} of {MaxFavouriteFolders})" : "Favourites",
            Style = (Style)RootGrid.Resources["FolderMenuHeaderTextStyle"]
        };
        panel.Children.Add(favHeader);

        if (favs.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Star a recent folder to pin it here",
                Style = (Style)RootGrid.Resources["FolderMenuEmptyTextStyle"]
            });
        }
        else
        {
            foreach (string path in favs.ToList())
            {
                panel.Children.Add(BuildFolderFlyoutRow(path, isFavourite: true, favCount: favs.Count));
            }
        }

        panel.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Style = (Style)RootGrid.Resources["FolderMenuDividerStyle"]
        });

        panel.Children.Add(new TextBlock
        {
            Text = "Recent",
            Style = (Style)RootGrid.Resources["FolderMenuHeaderTextStyle"]
        });

        var recents = _settings.RecentFolders
            .Where(r => !favSet.Contains(r.TrimEnd('\\', '/')))
            .ToList();
        if (recents.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "No recent folders",
                Style = (Style)RootGrid.Resources["FolderMenuEmptyTextStyle"]
            });
        }
        else
        {
            foreach (string path in recents)
            {
                panel.Children.Add(BuildFolderFlyoutRow(path, isFavourite: false, favCount: favs.Count));
            }
        }

        RecentFoldersMenu.Content = panel;
    }

    private Grid BuildFolderFlyoutRow(string path, bool isFavourite, int favCount)
    {
        bool exists = Directory.Exists(path);
        bool isCurrent = !string.IsNullOrEmpty(_settings.MusicFolder) &&
                         string.Equals(_settings.MusicFolder.TrimEnd('\\', '/'), path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string leaf = Path.GetFileName(path.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(leaf)) leaf = path;

        var labelStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        labelStack.Children.Add(new FontIcon
        {
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Glyph = isCurrent ? "\uE8D6" : "\uE8B7",
            FontSize = 13,
            Opacity = exists ? 0.85 : 0.4
        });
        labelStack.Children.Add(new TextBlock
        {
            Text = exists ? leaf : $"{leaf} (unavailable)",
            FontSize = 13,
            FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Opacity = exists ? 1.0 : 0.45
        });

        var pathBtn = new Button
        {
            Style = (Style)RootGrid.Resources["FolderMenuRowButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 6, 10, 6),
            IsEnabled = exists,
            Content = labelStack
        };
        ToolTipService.SetToolTip(pathBtn, path);
        pathBtn.Click += async (_, _) =>
        {
            RecentFoldersMenu.Hide();
            await SwitchToFolderAsync(path);
        };

        bool atCap = !isFavourite && favCount >= MaxFavouriteFolders;
        var starBtn = new Button
        {
            Style = (Style)RootGrid.Resources["FolderMenuStarButtonStyle"],
            IsEnabled = !atCap,
            Content = new FontIcon
            {
                Style = (Style)RootGrid.Resources[isFavourite ? "FolderMenuStarFilledIconStyle" : "FolderMenuStarEmptyIconStyle"]
            }
        };
        var starWrapper = new Border { Background = new SolidColorBrush(Colors.Transparent), Child = starBtn };
        ToolTipService.SetToolTip(starWrapper, atCap
            ? $"Favourites limit reached ({MaxFavouriteFolders} of {MaxFavouriteFolders})"
            : (isFavourite ? "Remove from Favourites" : "Pin to Favourites"));

        starBtn.Click += (_, _) =>
        {
            string norm = path.TrimEnd('\\', '/');
            if (isFavourite)
            {
                _settings.FavouriteFolders.RemoveAll(f => string.Equals(f.TrimEnd('\\', '/'), norm, StringComparison.OrdinalIgnoreCase));
                RecordRecentFolder(norm);
            }
            else if (_settings.FavouriteFolders.Count < MaxFavouriteFolders)
            {
                _settings.RecentFolders.RemoveAll(f => string.Equals(f.TrimEnd('\\', '/'), norm, StringComparison.OrdinalIgnoreCase));
                _settings.FavouriteFolders.Add(norm);
            }
            _settings.Save();
            BuildRecentFoldersFlyoutContent();
        };

        Grid.SetColumn(pathBtn, 0);
        Grid.SetColumn(starWrapper, 1);
        row.Children.Add(pathBtn);
        row.Children.Add(starWrapper);
        return row;
    }

    private void ClearRecentFolders_Click(object sender, RoutedEventArgs e)
    {
        _settings.RecentFolders.Clear();
        _settings.Save();
        ShowHudPill("Recent folders cleared");
    }

    private static void PopulateSpeakerLayoutCombo(ComboBox layoutBox, int endpointChannels, SpeakerLayout selectedLayout)
    {
        bool sixCh = endpointChannels >= 6;
        layoutBox.Items.Clear();
        layoutBox.Items.Add(new ComboBoxItem
        {
            Content = sixCh ? "2.0 Stereo" : "2.0 Stereo (recommended)",
            Tag = SpeakerLayout.Stereo20
        });
        layoutBox.Items.Add(new ComboBoxItem
        {
            Content = "2.1 Stereo + subwoofer",
            Tag = SpeakerLayout.Stereo21
        });
        layoutBox.Items.Add(new ComboBoxItem
        {
            Content = "5.1 Surround: spread stereo to every speaker",
            Tag = SpeakerLayout.Surround51Upmix
        });
        layoutBox.Items.Add(new ComboBoxItem
        {
            Content = sixCh ? "5.1 Surround: as recorded (recommended)" : "5.1 Surround: as recorded",
            Tag = SpeakerLayout.Surround51Direct
        });
        layoutBox.SelectedIndex = (int)selectedLayout;
    }

    private static string DescribeEndpointStatus(int ch, SpeakerLayout layout)
    {
        if (ch >= 6)
        {
            return layout switch
            {
                SpeakerLayout.Surround51Direct => $"Your device has {ch} channels. Each plays as recorded, so stereo music comes from the front left and right speakers only.",
                SpeakerLayout.Stereo20 => $"Your device has {ch} channels. Music plays from the front left and right speakers.",
                SpeakerLayout.Stereo21 => $"Your device has {ch} channels. Music plays front left and right, with its bass also sent to the subwoofer.",
                _ => $"Your device has {ch} channels. Stereo music is spread to the centre, subwoofer and rear speakers."
            };
        }
        return layout == SpeakerLayout.Stereo20
            ? $"Your device has {ch} channels. Music plays as recorded."
            : $"Your device has only {ch} channels, so this layout is folded down to stereo with added width and bass. 2.0 Stereo plays music as recorded.";
    }

    private void SpeakerBadgeBtn_Click(object sender, RoutedEventArgs e)
    {
        var devices = WasapiAudioEngine.GetOutputDevices();
        var deviceBox = new ComboBox { Header = "Output device", HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 260 };
        foreach (var d in devices) deviceBox.Items.Add(new ComboBoxItem { Content = d.FriendlyName, Tag = d.Id });
        deviceBox.SelectedIndex = Math.Max(0, devices.ToList().FindIndex(d => d.Id == _settings.OutputDeviceId));

        var layoutBox = new ComboBox { Header = "Speaker configuration", HorizontalAlignment = HorizontalAlignment.Stretch };
        int initCh = WasapiAudioEngine.GetEndpointChannelCount(_settings.OutputDeviceId);
        PopulateSpeakerLayoutCombo(layoutBox, initCh, _settings.SpeakerLayout);

        var noteText = new TextBlock { FontSize = 11, Opacity = 0.72, TextWrapping = TextWrapping.Wrap, MaxWidth = 280 };
        noteText.Text = DescribeEndpointStatus(initCh, _settings.SpeakerLayout);

        bool updating = false;
        void ApplyQuickAudio(bool deviceChanged)
        {
            if (updating) return;
            updating = true;
            try
            {
                string devId = (deviceBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
                int ch = WasapiAudioEngine.GetEndpointChannelCount(devId);
                var currentLayout = (SpeakerLayout)((layoutBox.SelectedItem as ComboBoxItem)?.Tag ?? _settings.SpeakerLayout);
                if (deviceChanged)
                {
                    if (currentLayout is SpeakerLayout.Stereo20 or SpeakerLayout.Surround51Direct)
                    {
                        currentLayout = WasapiAudioEngine.GetRecommendedDirectLayout(devId);
                    }
                    PopulateSpeakerLayoutCombo(layoutBox, ch, currentLayout);
                }

                _settings.OutputDeviceId = devId;
                _settings.SpeakerLayout = currentLayout;
                _settings.Save();
                ApplyAudioConfigFromSettings();
                noteText.Text = DescribeEndpointStatus(ch, currentLayout);
            }
            finally
            {
                updating = false;
            }
        }

        deviceBox.SelectionChanged += (_, _) => ApplyQuickAudio(deviceChanged: true);
        layoutBox.SelectionChanged += (_, _) => ApplyQuickAudio(deviceChanged: false);

        var panel = new StackPanel { Spacing = 10, Padding = new Thickness(4) };
        panel.Children.Add(deviceBox);
        panel.Children.Add(layoutBox);
        panel.Children.Add(noteText);

        var flyout = new Flyout
        {
            Content = panel,
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top
        };
        bool isDark = RootGrid.RequestedTheme != ElementTheme.Light;
        var presenterStyle = new Style(typeof(FlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(isDark ? Color.FromArgb(245, 28, 28, 28) : Color.FromArgb(250, 248, 248, 248))));
        presenterStyle.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(isDark ? Color.FromArgb(51, 255, 255, 255) : Color.FromArgb(36, 0, 0, 0))));
        presenterStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        presenterStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(10)));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, isDark ? ElementTheme.Dark : ElementTheme.Light));
        flyout.FlyoutPresenterStyle = presenterStyle;
        flyout.ShowAt(SpeakerBadgeBtn);
    }

    // Settings live in a panel that slides in over the right of the window. Every change applies as it is made;
    // there is nothing to confirm or cancel, and the panel closes with its X, Esc, or a click outside it.
    private void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsOverlay.Visibility == Visibility.Visible) CloseSettingsPanel();
        else OpenSettingsPanel();
    }

    private void SettingsCloseBtn_Click(object sender, RoutedEventArgs e) => CloseSettingsPanel();

    private void SettingsScrim_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => CloseSettingsPanel();

    private DispatcherTimer? _settingsAudioTimer;
    private bool _settingsAudioPending;

    private void OpenSettingsPanel()
    {
        if (_isMiniPlayer) SetMiniPlayerMode(false);
        SettingsPanelHost.Content = BuildSettingsContent();

        // Start off to the right and transparent without animating, then slide and fade in.
        var slide = SettingsPanel.TranslationTransition;
        var fade = SettingsOverlay.OpacityTransition;
        SettingsPanel.TranslationTransition = null;
        SettingsOverlay.OpacityTransition = null;
        SettingsPanel.Translation = new System.Numerics.Vector3(40, 0, 0);
        SettingsOverlay.Opacity = 0;
        SettingsPanel.TranslationTransition = slide;
        SettingsOverlay.OpacityTransition = fade;
        SettingsOverlay.Visibility = Visibility.Visible;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            SettingsPanel.Translation = System.Numerics.Vector3.Zero;
            SettingsOverlay.Opacity = 1;
        });
    }

    private void CloseSettingsPanel()
    {
        if (SettingsOverlay.Visibility != Visibility.Visible) return;
        FlushPendingAudioSettings();
        _rgScanProgressChanged = null;
        SettingsOverlay.Visibility = Visibility.Collapsed;
        SettingsPanelHost.Content = null;
    }

    // Slider drags fire many changes: write the file and reconfigure the output once the value settles.
    private void ApplyAudioSettingsSoon()
    {
        _settingsAudioPending = true;
        if (_settingsAudioTimer == null)
        {
            _settingsAudioTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _settingsAudioTimer.Tick += (_, _) => FlushPendingAudioSettings();
        }
        _settingsAudioTimer.Stop();
        _settingsAudioTimer.Start();
    }

    private void FlushPendingAudioSettings()
    {
        _settingsAudioTimer?.Stop();
        if (!_settingsAudioPending) return;
        _settingsAudioPending = false;
        _settings.Save();
        ApplyAudioConfigFromSettings();
    }

    private FrameworkElement BuildSettingsContent()
    {
        bool loading = true;

        var devices = WasapiAudioEngine.GetOutputDevices();
        var deviceBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var d in devices) deviceBox.Items.Add(new ComboBoxItem { Content = d.FriendlyName, Tag = d.Id });
        deviceBox.SelectedIndex = Math.Max(0, devices.ToList().FindIndex(d => d.Id == _settings.OutputDeviceId));

        var layoutBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        int initSettingsCh = WasapiAudioEngine.GetEndpointChannelCount(_settings.OutputDeviceId);
        PopulateSpeakerLayoutCombo(layoutBox, initSettingsCh, _settings.SpeakerLayout);

        var centerSlider = new Slider { Minimum = 0, Maximum = 100, Value = _settings.CenterLevel * 100, Width = 150, VerticalAlignment = VerticalAlignment.Center };
        var lfeSlider = new Slider { Minimum = 0, Maximum = 150, Value = _settings.LfeGain * 100, Width = 150, VerticalAlignment = VerticalAlignment.Center };
        var rearSlider = new Slider { Minimum = 0, Maximum = 100, Value = _settings.RearLevel * 100, Width = 150, VerticalAlignment = VerticalAlignment.Center };

        var (deviceRow, _, _) = SettingsCard.Row("", "Output device", "The speakers or headphones ZenMusic plays through", deviceBox, controlBelow: true);
        var (layoutRow, _, layoutDetail) = SettingsCard.Row("", "Speaker layout", "Checking the device...", layoutBox, controlBelow: true);
        var (centerRow, _, _) = SettingsCard.Row("", "Centre speaker", "How much of the music goes to the centre (%)", centerSlider);
        var (lfeRow, _, _) = SettingsCard.Row("", "Subwoofer", "Bass under 80 Hz sent to the subwoofer (%)", lfeSlider);
        var (rearRow, _, _) = SettingsCard.Row("", "Rear speakers", "Ambience sent to the rear speakers (%)", rearSlider);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(deviceBox, "Output device");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(layoutBox, "Speaker layout");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(centerSlider, "Centre speaker level");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(lfeSlider, "Subwoofer level");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(rearSlider, "Rear speaker level");
        // The speaker levels sit right under the layout they belong to, and only those the chosen
        // layout uses are shown (2.1 uses the subwoofer; spread 5.1 uses all three).
        var centerDivider = SettingsCard.Divider();
        var lfeDivider = SettingsCard.Divider();
        var rearDivider = SettingsCard.Divider();

        bool updatingSettingsAudio = false;
        void UpdateEndpointAndSliders(bool deviceChanged)
        {
            if (updatingSettingsAudio) return;
            updatingSettingsAudio = true;
            try
            {
                string id = (deviceBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
                int ch = WasapiAudioEngine.GetEndpointChannelCount(id);
                var selLayout = (SpeakerLayout)((layoutBox.SelectedItem as ComboBoxItem)?.Tag ?? _settings.SpeakerLayout);
                if (deviceChanged)
                {
                    if (selLayout is SpeakerLayout.Stereo20 or SpeakerLayout.Surround51Direct)
                    {
                        selLayout = WasapiAudioEngine.GetRecommendedDirectLayout(id);
                    }
                    PopulateSpeakerLayoutCombo(layoutBox, ch, selLayout);
                }

                layoutDetail.Text = DescribeEndpointStatus(ch, selLayout);

                bool usesLfe = selLayout is SpeakerLayout.Stereo21 or SpeakerLayout.Surround51Upmix;
                bool usesSurround = selLayout == SpeakerLayout.Surround51Upmix;
                var lfeVis = usesLfe ? Visibility.Visible : Visibility.Collapsed;
                var surroundVis = usesSurround ? Visibility.Visible : Visibility.Collapsed;
                lfeRow.Visibility = lfeDivider.Visibility = lfeVis;
                centerRow.Visibility = centerDivider.Visibility = surroundVis;
                rearRow.Visibility = rearDivider.Visibility = surroundVis;
            }
            finally
            {
                updatingSettingsAudio = false;
            }
        }

        void CommitAudio()
        {
            if (loading || updatingSettingsAudio) return;
            _settings.OutputDeviceId = (deviceBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
            _settings.SpeakerLayout = (SpeakerLayout)((layoutBox.SelectedItem as ComboBoxItem)?.Tag ?? _settings.SpeakerLayout);
            _settings.CenterLevel = (float)(centerSlider.Value / 100.0);
            _settings.LfeGain = (float)(lfeSlider.Value / 100.0);
            _settings.RearLevel = (float)(rearSlider.Value / 100.0);
            ApplyAudioSettingsSoon();
        }

        deviceBox.SelectionChanged += (_, _) => { UpdateEndpointAndSliders(deviceChanged: true); CommitAudio(); };
        layoutBox.SelectionChanged += (_, _) => { UpdateEndpointAndSliders(deviceChanged: false); CommitAudio(); };
        centerSlider.ValueChanged += (_, _) => CommitAudio();
        lfeSlider.ValueChanged += (_, _) => CommitAudio();
        rearSlider.ValueChanged += (_, _) => CommitAudio();
        UpdateEndpointAndSliders(deviceChanged: false);

        var replayGainBox = new ComboBox { MinWidth = SettingsCard.ChoiceWidth };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(replayGainBox, "Loudness leveling");
        replayGainBox.Items.Add(new ComboBoxItem { Content = "Track (Balanced)", Tag = "Track" });
        replayGainBox.Items.Add(new ComboBoxItem { Content = "Album (Preserve)", Tag = "Album" });
        replayGainBox.Items.Add(new ComboBoxItem { Content = "Off", Tag = "Off" });
        replayGainBox.SelectedIndex = _settings.ReplayGainMode switch
        {
            "Album" => 1,
            "Off" => 2,
            _ => 0
        };
        static string LevelingDetail(string mode) => mode switch
        {
            "Off" => "Off: every file plays at its own level",
            "Album" => "Each album at about -14 LUFS, its songs kept as mastered",
            _ => "Every track at about -14 LUFS, the level streaming services use"
        };
        var (rgRow, _, rgDetail) = SettingsCard.Row("\uE767", "Loudness leveling",
            LevelingDetail(_settings.ReplayGainMode), replayGainBox);
        replayGainBox.SelectionChanged += (_, _) =>
        {
            if (loading) return;
            string mode = (replayGainBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Track";
            if (string.Equals(_settings.ReplayGainMode, mode, StringComparison.OrdinalIgnoreCase)) return;
            _settings.ReplayGainMode = mode;
            _settings.Save();
            rgDetail.Text = LevelingDetail(mode);
            ApplyLiveReplayGain();
        };

        var eqPresetBox = new ComboBox { MinWidth = SettingsCard.ChoiceWidth };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(eqPresetBox, "Equalizer");
        string[] eqOrder = { "Flat", "Rock", "Pop", "Jazz", "Classical", "Bass Boost", "Vocal", "Acoustic", "Electronic", "Custom" };
        ComboBoxItem? customEqItem = null;
        foreach (string pName in eqOrder)
        {
            var item = new ComboBoxItem
            {
                Content = pName == "Flat" ? "Flat (Off)" : pName == "Custom" ? "Custom..." : pName,
                Tag = pName
            };
            if (pName == "Custom") customEqItem = item;
            eqPresetBox.Items.Add(item);
        }
        int eqSelectedIdx = Array.FindIndex(eqOrder, p => string.Equals(p, _settings.EqualizerPreset, StringComparison.OrdinalIgnoreCase));
        eqPresetBox.SelectedIndex = eqSelectedIdx >= 0 ? eqSelectedIdx : 0;

        var (eqRow, _, _) = SettingsCard.Row("\uE9E9", "Equalizer", "10-band tone shaping", eqPresetBox);

        bool openingEqDialog = false;
        async Task OpenCustomEqOnceAsync()
        {
            if (openingEqDialog) return;
            openingEqDialog = true;
            try
            {
                eqPresetBox.IsDropDownOpen = false;
                await OpenEqualizerDialogAsync(eqPresetBox);
            }
            finally { openingEqDialog = false; }
        }

        if (customEqItem != null)
        {
            customEqItem.Tapped += async (_, _) => await OpenCustomEqOnceAsync();
        }

        eqPresetBox.SelectionChanged += async (_, _) =>
        {
            if (loading) return;
            string tag = (eqPresetBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Flat";
            if (tag == "Custom")
            {
                _settings.EqualizerPreset = "Custom";
                _settings.Save();
                await OpenCustomEqOnceAsync();
                return;
            }
            _settings.EqualizerPreset = tag;
            if (EqualizerSampleProvider.Presets.TryGetValue(tag, out var presetGains))
            {
                _settings.EqualizerGains = (double[])presetGains.Clone();
            }
            _settings.Save();
            _engine.SetEqualizerGains(_settings.EqualizerGains);
        };

        double[] xfadeChoices = { 0.0, 1.0, 2.0, 3.0, 4.0, 6.0 };
        var xfadeBox = new ComboBox { MinWidth = SettingsCard.ChoiceWidth };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(xfadeBox, "Track transitions");
        foreach (double sec in xfadeChoices)
        {
            xfadeBox.Items.Add(new ComboBoxItem
            {
                Content = sec <= 0.05 ? "Gapless" : $"{sec:0} s crossfade",
                Tag = sec
            });
        }
        int xfadeIdx = Array.FindIndex(xfadeChoices, s => Math.Abs(s - _settings.CrossfadeSeconds) < 0.25);
        xfadeBox.SelectedIndex = xfadeIdx >= 0 ? xfadeIdx : 0;
        xfadeBox.SelectionChanged += (_, _) =>
        {
            if (loading) return;
            double sec = (xfadeBox.SelectedItem as ComboBoxItem)?.Tag is double d ? d : 0.0;
            _settings.CrossfadeSeconds = sec;
            _settings.Save();
            _engine.CrossfadeSeconds = sec;
            SyncQueuedNextTrackToEngine();
        };
        var (xfadeRow, _, _) = SettingsCard.Row("\uE8AB", "Track transitions",
            "Gapless plays one track into the next with no pause; a crossfade blends them", xfadeBox);

        var exclusiveToggle = new ToggleSwitch
        {
            IsOn = _settings.WasapiExclusive,
            MinWidth = 0,
            OnContent = "On",
            OffContent = "Off",
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(exclusiveToggle, "Exclusive audio");
        var (exclusiveRow, _, _) = SettingsCard.Row("\uE8D6", "Exclusive audio",
            "ZenMusic takes the device for itself and other apps go silent", exclusiveToggle);
        exclusiveToggle.Toggled += (_, _) =>
        {
            if (loading) return;
            _settings.WasapiExclusive = exclusiveToggle.IsOn;
            _settings.Save();
            ApplyAudioConfigFromSettings();
        };

        var vizBox = new ComboBox { MinWidth = SettingsCard.ChoiceWidth };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(vizBox, "Visualizer style");
        vizBox.Items.Add(new ComboBoxItem { Content = "Spectrum bars", Tag = "Spectrum" });
        vizBox.Items.Add(new ComboBoxItem { Content = "Silk waveform", Tag = "Waveform" });
        vizBox.Items.Add(new ComboBoxItem { Content = "Bars + waveform", Tag = "BarsAndWaveform" });
        vizBox.Items.Add(new ComboBoxItem { Content = "Off", Tag = "Off" });
        vizBox.SelectedIndex = !_settings.VisualizerEnabled || _settings.VisualizerMode == "Off" ? 3
            : _settings.VisualizerMode == "Waveform" ? 1
            : _settings.VisualizerMode == "BarsAndWaveform" ? 2 : 0;
        vizBox.SelectionChanged += (_, _) =>
        {
            if (loading) return;
            string vizTag = (vizBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Spectrum";
            _settings.VisualizerMode = vizTag;
            _settings.VisualizerEnabled = vizTag != "Off";
            _settings.Save();
            ApplyVisualizerFromSettings();
        };

        var wingsVizToggle = new ToggleSwitch { IsOn = _settings.PlaybarVisualizerEnabled, MinWidth = 0 };
        wingsVizToggle.Toggled += (_, _) =>
        {
            if (loading) return;
            _settings.PlaybarVisualizerEnabled = wingsVizToggle.IsOn;
            _settings.Save();
            SyncVisualizerStageVisibility();
        };
        var (wingsVizRow, _, _) = SettingsCard.Row("\uE9D9", "Playbar visualizer wings",
            "Symmetric visualizer wings beside the transport controls.", wingsVizToggle);

        var largeVizToggle = new ToggleSwitch { IsOn = _settings.WindowVisualizerEnabled, MinWidth = 0 };
        largeVizToggle.Toggled += (_, _) =>
        {
            if (loading) return;
            _settings.WindowVisualizerEnabled = largeVizToggle.IsOn;
            _settings.Save();
            SyncVisualizerStageVisibility();
        };
        var (largeVizRow, _, _) = SettingsCard.Row("\uE9D9", "Library backdrop visualizer",
            "Calm ambient visualizer behind the track list.", largeVizToggle);

        var themeBox = new ComboBox { MinWidth = SettingsCard.ChoiceWidth };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(themeBox, "App theme");
        themeBox.Items.Add(new ComboBoxItem { Content = "Dark", Tag = "Dark" });
        themeBox.Items.Add(new ComboBoxItem { Content = "Light", Tag = "Light" });
        themeBox.Items.Add(new ComboBoxItem { Content = "Use system setting", Tag = "System" });
        themeBox.SelectedIndex = string.Equals(_settings.Theme, "Light", StringComparison.OrdinalIgnoreCase) ? 1
            : string.Equals(_settings.Theme, "System", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
        themeBox.SelectionChanged += (_, _) =>
        {
            if (loading) return;
            string themeTag = (themeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Dark";
            if (string.Equals(_settings.Theme, themeTag, StringComparison.OrdinalIgnoreCase)) return;
            _settings.Theme = themeTag;
            _settings.Save();
            ApplyTheme(themeTag);
        };

        static string TintLabel(double v) => v <= 0 ? "Off: the window keeps its plain theme colours"
            : $"How strongly the window takes the cover's colour: {v:0} %";
        var tintSlider = new Slider
        {
            Minimum = 0, Maximum = 200, StepFrequency = 10, SmallChange = 10, LargeChange = 50,
            Value = Math.Clamp(_settings.CoverTint, 0, 200), Width = 150, VerticalAlignment = VerticalAlignment.Center
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tintSlider, "Cover colour");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(tintSlider, "CoverTintSlider");
        var (tintRow, _, tintDetail) = SettingsCard.Row("", "Cover colour", TintLabel(tintSlider.Value), tintSlider);
        tintSlider.ValueChanged += (_, e) =>
        {
            if (loading) return;
            int value = (int)Math.Round(e.NewValue);
            if (value == _settings.CoverTint) return;
            _settings.CoverTint = value;
            _settings.Save();
            tintDetail.Text = TintLabel(value);
            ApplyCoverTint(_lastCoverTint, fade: false);
        };

        var rescanNowBtn = new Button { Content = "Rescan now" };
        rescanNowBtn.Click += (_, _) => RescanBtn_Click(this, new RoutedEventArgs());
        string librarySubtitle = string.IsNullOrWhiteSpace(_settings.MusicFolder)
            ? "No music folder selected"
            : $"{_settings.MusicFolder} · Watched automatically for changes (F5)";
        var (rescanRow, _, _) = SettingsCard.Row("", "Music library folder", librarySubtitle, rescanNowBtn);

        var rgAnalyzeBtn = new Button { Content = "Analyze" };
        var (rgAnalyzeRow, _, rgAnalyzeDetail) = SettingsCard.Row("\uE9D9", "Measure loudness", null, rgAnalyzeBtn);
        void RefreshAnalyzeRow()
        {
            if (_rgScanCts != null)
            {
                rgAnalyzeBtn.Content = "Stop";
                rgAnalyzeDetail.Text = $"Measuring {_rgScanDone:N0} of {_rgScanTotal:N0}... Files are only read.";
                return;
            }
            int total = _allTracks.Count(t => !t.IsCloudOnly);
            int measured = _allTracks.Count(t => !t.IsCloudOnly && t.ReplayGainTrackDb.HasValue && !t.ReplayGainIsStale);
            rgAnalyzeBtn.Content = "Analyze";
            rgAnalyzeDetail.Text = total == 0
                ? "No local tracks loaded"
                : $"{measured:N0} of {total:N0} tracks measured. Files are only read, never changed.";
        }
        _rgScanProgressChanged = RefreshAnalyzeRow;
        RefreshAnalyzeRow();
        rgAnalyzeBtn.Click += async (_, _) =>
        {
            if (_rgScanCts != null)
            {
                _rgScanCts.Cancel();
                return;
            }
            if (!_allTracks.Any(NeedsLoudnessMeasure))
            {
                ShowHudPill("All local tracks are already measured");
                return;
            }
            await RunLoudnessAnalysisAsync(staleOnly: false);
        };

        var resetBtn = new Button { Content = "Reset" };
        var (resetRow, _, _) = SettingsCard.Row("", "Reset to defaults", "Audio, appearance and window layout", resetBtn);
        resetBtn.Click += (_, _) =>
        {
            _settingsAudioPending = false;
            _settings.ResetAudioAndUiToDefaults();
            TrackItem.ActiveDetailField = _settings.DetailColumnField;
            RefreshDetailColumnDisplay();
            UpdateSortHeaders();
            _settings.Save();
            if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p &&
                p.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized)
            {
                p.Restore();
            }
            AppWindow.Resize(new Windows.Graphics.SizeInt32(_settings.WindowWidth, _settings.WindowHeight));
            _rightPaneOpen = _settings.RightPaneOpen;
            _rightPaneWidth = _settings.RightPaneWidth;
            ApplyPaneWidths();
            ApplyColumnWidths();
            SelectedInspectorScroll.MaxHeight = _settings.InspectorHeight;
            _inspectorCollapsed = _settings.InspectorCollapsed;
            _inspectorArtMode = _settings.InspectorArtMode;
            ApplyInspectorArtMode();
            ApplyInspectorCollapseState();
            ApplyTheme(_settings.Theme);
            ApplyAudioConfigFromSettings();
            ApplyLiveReplayGain();
            _engine.CrossfadeSeconds = _settings.CrossfadeSeconds;
            ApplyVisualizerFromSettings();
            SettingsPanelHost.Content = BuildSettingsContent();
        };

        var shortcutsBtn = new Button { Content = "View" };
        var (shortcutsRow, _, _) = SettingsCard.Row("\uE765", "Keyboard shortcuts", "F1 — Playback, navigation and editing keys", shortcutsBtn);
        shortcutsBtn.Click += async (_, _) =>
        {
            CloseSettingsPanel();
            await ShowShortcutsHelpAsync();
        };

        var aboutBtn = new Button { Content = "About" };
        var (aboutRow, _, _) = SettingsCard.Row("\uE946", "About ZenMusic", "Version, features and project links", aboutBtn);
        aboutBtn.Click += async (_, _) =>
        {
            CloseSettingsPanel();
            await ShowAboutDialogAsync();
        };

        var panel = new StackPanel();
        panel.Children.Add(SettingsCard.Section("Speakers", first: true));
        panel.Children.Add(SettingsCard.CardWithDividers(
            (deviceRow, null),
            (layoutRow, null),
            (centerRow, centerDivider),
            (lfeRow, lfeDivider),
            (rearRow, rearDivider),
            (exclusiveRow, null)));
        panel.Children.Add(SettingsCard.Section("Loudness and tone"));
        panel.Children.Add(SettingsCard.Card(rgRow, rgAnalyzeRow, eqRow, xfadeRow));
        panel.Children.Add(SettingsCard.Section("Visualizer and appearance"));
        panel.Children.Add(SettingsCard.Card(
            SettingsCard.Row("", "Visualizer style", "Playbar, backdrop and the F11 focus stage", vizBox).Row,
            wingsVizRow,
            largeVizRow,
            SettingsCard.Row("", "App theme", "Applies to the whole window", themeBox).Row,
            tintRow));
        panel.Children.Add(SettingsCard.Section("Library and application"));
        panel.Children.Add(SettingsCard.Card(rescanRow, resetRow, shortcutsRow, aboutRow));

        loading = false;
        return panel;
    }

    private async void InfoShortcuts_Click(object sender, RoutedEventArgs e)
    {
        CloseSettingsPanel();
        await ShowShortcutsHelpAsync();
    }

    private async void InfoAbout_Click(object sender, RoutedEventArgs e)
    {
        CloseSettingsPanel();
        await ShowAboutDialogAsync();
    }

    private async Task OpenPropertiesDialogAsync(IReadOnlyList<TrackItem> tracks)
    {
        if (tracks.Count == 0) return;
        if (tracks.Count > 1)
        {
            await OpenBatchPropertiesDialogAsync(tracks);
            return;
        }

        var track = tracks[0];
        var (readOk, details, readErr) = await ReadTrackDetailsSafelyAsync(track.Path);
        if (!readOk)
        {
            await ShowErrorDialogAsync(
                "Could not read track properties",
                $"Failed to read tags from \"{track.FileName}\":\n\n{readErr ?? "The file may be unavailable or in use."}");
            return;
        }
        string origDir = Path.GetDirectoryName(track.Path) ?? string.Empty;
        string origExt = Path.GetExtension(track.Path);
        string origNameNoExt = Path.GetFileNameWithoutExtension(track.Path);
        DateTime origLocalDate = track.DateAddedUtc.ToLocalTime();

        var artPreview = new Image { Width = 72, Height = 72, Stretch = Stretch.UniformToFill };
        var artPlaceholder = new FontIcon
        {
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Glyph = "\uE93C",
            FontSize = 24,
            Opacity = 0.45
        };
        var artBox = new Border
        {
            Width = 72,
            Height = 72,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
            Child = new Grid { Children = { artPlaceholder, artPreview } }
        };

        byte[]? currentArtBytes = details.ArtBytes;
        string currentArtMime = details.ArtMimeType;
        bool artChanged = false;
        await SetImageFromBytesAsync(currentArtBytes, artPreview);

        Button MakeCompactIconBtn(string glyph, string text, Color? fg = null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            var icon = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Glyph = glyph, FontSize = 11.5 };
            var lbl = new TextBlock { Text = text, FontSize = 11.5 };
            if (fg.HasValue)
            {
                var brush = new SolidColorBrush(fg.Value);
                icon.Foreground = brush;
                lbl.Foreground = brush;
            }
            sp.Children.Add(icon);
            sp.Children.Add(lbl);
            return new Button { Content = sp, Padding = new Thickness(9, 4, 9, 4), MinHeight = 0, MinWidth = 0 };
        }

        var changeArtBtn = MakeCompactIconBtn("\uE722", "Art...");
        var removeArtBtn = MakeCompactIconBtn("\uE74D", "Clear");
        removeArtBtn.IsEnabled = currentArtBytes is { Length: > 0 };
        changeArtBtn.Click += async (_, _) =>
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".bmp");
            picker.FileTypeFilter.Add(".webp");
            var picked = await picker.PickSingleFileAsync();
            if (picked == null) return;
            currentArtBytes = await File.ReadAllBytesAsync(picked.Path);
            string ext = Path.GetExtension(picked.Path).ToLowerInvariant();
            currentArtMime = ext == ".png" ? "image/png" : ext == ".webp" ? "image/webp" : ext == ".bmp" ? "image/bmp" : "image/jpeg";
            artChanged = true;
            removeArtBtn.IsEnabled = true;
            await SetImageFromBytesAsync(currentArtBytes, artPreview);
        };
        removeArtBtn.Click += (_, _) =>
        {
            currentArtBytes = null;
            artChanged = true;
            removeArtBtn.IsEnabled = false;
            artPreview.Source = null;
        };

        var artBtnStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        artBtnStack.Children.Add(changeArtBtn);
        artBtnStack.Children.Add(removeArtBtn);

        var heroArtSection = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        heroArtSection.Children.Add(artBox);
        heroArtSection.Children.Add(artBtnStack);

        Border MakeSpecPill(string text) => new()
        {
            Background = new SolidColorBrush(Color.FromArgb(26, 128, 128, 128)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Child = new TextBlock { Text = text, FontSize = 11, Opacity = 0.85 }
        };

        var heroTitleText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(details.Title) ? track.DisplayTitle : details.Title.Trim(),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var specStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2, 0, 2) };
        string codecPart = $"{track.Codec} {track.BitrateText}".Trim();
        if (!string.IsNullOrEmpty(codecPart)) specStrip.Children.Add(MakeSpecPill(codecPart));
        string ratePart = track.SampleRate > 0 ? $"{track.SampleRate / 1000.0:0.#} kHz · {track.ChannelsText}" : track.ChannelsText;
        if (!string.IsNullOrEmpty(ratePart)) specStrip.Children.Add(MakeSpecPill(ratePart));
        if (!string.IsNullOrEmpty(track.DurationText)) specStrip.Children.Add(MakeSpecPill(track.DurationText));

        var heroFolderText = new TextBlock
        {
            Text = origDir,
            FontSize = 11,
            Opacity = 0.62,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        ToolTipService.SetToolTip(heroFolderText, track.Path);

        var heroSummary = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        heroSummary.Children.Add(heroTitleText);
        heroSummary.Children.Add(specStrip);
        heroSummary.Children.Add(heroFolderText);

        double? selectedRating = ResolveTrackRating(track, details.Rating);
        var ratingCell = new StarRatingCell { Value = selectedRating, HorizontalAlignment = HorizontalAlignment.Right };
        ToolTipService.SetToolTip(ratingCell, "Click stars (left half = .5, right half = .0; click same rating again to clear)");
        ratingCell.RatingSelected += (_, val) =>
        {
            selectedRating = val;
            ratingCell.Value = val;
        };

        bool deletedFromDialog = false;
        ContentDialog? dlg = null;

        var explorerBtn = MakeCompactIconBtn("\uE8DA", "Folder");
        ToolTipService.SetToolTip(explorerBtn, "Open containing folder in File Explorer");
        explorerBtn.Click += (_, _) => OpenInExplorer(track.Path);

        var deleteBtn = MakeCompactIconBtn("\uE74D", "Delete", Color.FromArgb(255, 255, 118, 118));
        ToolTipService.SetToolTip(deleteBtn, "Move file to Recycle Bin");

        var fileQuickBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        fileQuickBtns.Children.Add(explorerBtn);
        fileQuickBtns.Children.Add(deleteBtn);

        var heroRight = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        heroRight.Children.Add(ratingCell);
        heroRight.Children.Add(fileQuickBtns);

        var heroGrid = new Grid { ColumnSpacing = 14 };
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(heroArtSection, 0);
        Grid.SetColumn(heroSummary, 1);
        Grid.SetColumn(heroRight, 2);
        heroGrid.Children.Add(heroArtSection);
        heroGrid.Children.Add(heroSummary);
        heroGrid.Children.Add(heroRight);

        var heroCard = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(18, 128, 128, 128)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(36, 128, 128, 128)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Child = heroGrid
        };

        StackPanel MakeField(string label, FrameworkElement input)
        {
            var sp = new StackPanel { Spacing = 3 };
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Opacity = 0.72, Margin = new Thickness(2, 0, 0, 0) });
            sp.Children.Add(input);
            return sp;
        }

        var titleBox = new TextBox { Text = details.Title };
        titleBox.TextChanged += (_, _) =>
        {
            string t = titleBox.Text.Trim();
            heroTitleText.Text = string.IsNullOrEmpty(t) ? track.FileName : t;
        };
        var artistBox = new TextBox { Text = details.Artist };
        var albumArtistBox = new TextBox { Text = details.AlbumArtist };
        var albumBox = new TextBox { Text = details.Album };
        var genreBox = new TextBox { Text = details.Genre };
        var yearBox = new NumberBox { Value = details.Year > 0 ? details.Year : double.NaN, Minimum = 0, Maximum = 2100, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
        var trackNumBox = new NumberBox { Value = details.TrackNumber > 0 ? details.TrackNumber : double.NaN, Minimum = 0, Maximum = 999, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
        var discNumBox = new NumberBox { Value = details.DiscNumber > 0 ? details.DiscNumber : double.NaN, Minimum = 0, Maximum = 99, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };

        var dateTextBox = new TextBox
        {
            Text = origLocalDate.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
            PlaceholderText = "dd/MM/yyyy HH:mm"
        };
        var nowBtn = new Button { Content = "Now", Padding = new Thickness(9, 4, 9, 4), MinHeight = 0, VerticalAlignment = VerticalAlignment.Stretch };
        nowBtn.Click += (_, _) => dateTextBox.Text = DateTime.Now.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        var dateInputGrid = new Grid { ColumnSpacing = 4 };
        dateInputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dateInputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(dateTextBox, 0); Grid.SetColumn(nowBtn, 1);
        dateInputGrid.Children.Add(dateTextBox); dateInputGrid.Children.Add(nowBtn);

        var row3Grid = new Grid { ColumnSpacing = 6 };
        row3Grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        row3Grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        row3Grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        row3Grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var yearField = MakeField("Year", yearBox);
        var trackField = MakeField("Track #", trackNumBox);
        var discField = MakeField("Disc #", discNumBox);
        var dateField = MakeField("Date Added", dateInputGrid);
        Grid.SetColumn(yearField, 0); Grid.SetColumn(trackField, 1); Grid.SetColumn(discField, 2); Grid.SetColumn(dateField, 3);
        row3Grid.Children.Add(yearField); row3Grid.Children.Add(trackField); row3Grid.Children.Add(discField); row3Grid.Children.Add(dateField);

        var fileNameBox = new TextBox { Text = origNameNoExt };
        var extBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(24, 128, 128, 128)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(9, 0, 9, 0),
            Child = new TextBlock { Text = origExt, FontSize = 12, Opacity = 0.78, VerticalAlignment = VerticalAlignment.Center }
        };
        var fileNameGrid = new Grid { ColumnSpacing = 6 };
        fileNameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fileNameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(fileNameBox, 0); Grid.SetColumn(extBadge, 1);
        fileNameGrid.Children.Add(fileNameBox); fileNameGrid.Children.Add(extBadge);

        var leftFormGrid = new Grid { ColumnSpacing = 10, RowSpacing = 9 };
        leftFormGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        leftFormGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 5; r++)
            leftFormGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var titleField = MakeField("Title", titleBox);
        var artistField = MakeField("Artist", artistBox);
        var albumArtistField = MakeField("Album Artist", albumArtistBox);
        var albumField = MakeField("Album", albumBox);
        var genreField = MakeField("Genre", genreBox);
        var fileNameField = MakeField("File Name", fileNameGrid);

        Grid.SetRow(titleField, 0); Grid.SetColumn(titleField, 0); Grid.SetColumnSpan(titleField, 2);
        Grid.SetRow(artistField, 1); Grid.SetColumn(artistField, 0);
        Grid.SetRow(albumArtistField, 1); Grid.SetColumn(albumArtistField, 1);
        Grid.SetRow(albumField, 2); Grid.SetColumn(albumField, 0);
        Grid.SetRow(genreField, 2); Grid.SetColumn(genreField, 1);
        Grid.SetRow(row3Grid, 3); Grid.SetColumn(row3Grid, 0); Grid.SetColumnSpan(row3Grid, 2);
        Grid.SetRow(fileNameField, 4); Grid.SetColumn(fileNameField, 0); Grid.SetColumnSpan(fileNameField, 2);

        leftFormGrid.Children.Add(titleField);
        leftFormGrid.Children.Add(artistField);
        leftFormGrid.Children.Add(albumArtistField);
        leftFormGrid.Children.Add(albumField);
        leftFormGrid.Children.Add(genreField);
        leftFormGrid.Children.Add(row3Grid);
        leftFormGrid.Children.Add(fileNameField);

        var lyricsBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "Paste lyrics or [mm:ss.xx] synced .LRC lines, or click Fetch from web...",
            FontSize = 12.5,
            Height = 250,
            Text = details.Lyrics.Replace("\r\n", "\r").Replace("\n", "\r")
        };
        ScrollViewer.SetVerticalScrollBarVisibility(lyricsBox, ScrollBarVisibility.Auto);

        var lyricsStatusText = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        void UpdateLyricsBadge()
        {
            string raw = lyricsBox.Text ?? string.Empty;
            if (LrcParser.IsSynced(raw))
            {
                lyricsStatusText.Text = "· Synced .LRC";
                lyricsStatusText.Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 200, 59));
                lyricsStatusText.Opacity = 0.95;
            }
            else if (!string.IsNullOrWhiteSpace(raw))
            {
                lyricsStatusText.Text = "· Plain text";
                lyricsStatusText.ClearValue(TextBlock.ForegroundProperty);
                lyricsStatusText.Opacity = 0.65;
            }
            else
            {
                lyricsStatusText.Text = "· None";
                lyricsStatusText.ClearValue(TextBlock.ForegroundProperty);
                lyricsStatusText.Opacity = 0.5;
            }
        }
        UpdateLyricsBadge();
        lyricsBox.TextChanged += (_, _) => UpdateLyricsBadge();

        var fetchLyricsBtn = MakeCompactIconBtn("\uE774", "Fetch lyrics");
        ToolTipService.SetToolTip(fetchLyricsBtn, "Search LRCLIB for synced .LRC / plain lyrics");
        fetchLyricsBtn.Click += async (_, _) =>
        {
            fetchLyricsBtn.IsEnabled = false;
            try
            {
                string fetchedLyrics = await AutoTagger.FetchLyricsAsync(
                    track.Path, titleBox.Text.Trim(), artistBox.Text.Trim(), track.Duration);
                if (!string.IsNullOrWhiteSpace(fetchedLyrics))
                {
                    lyricsBox.Text = fetchedLyrics.Replace("\r\n", "\r").Replace("\n", "\r");
                    UpdateLyricsBadge();
                }
                else
                {
                    lyricsStatusText.Text = "· Not found online";
                }
            }
            finally
            {
                fetchLyricsBtn.IsEnabled = true;
            }
        };

        var lyricsHeaderLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        lyricsHeaderLeft.Children.Add(new TextBlock { Text = "Lyrics", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center });
        lyricsHeaderLeft.Children.Add(lyricsStatusText);

        var lyricsHeader = new Grid { Margin = new Thickness(2, 0, 0, 4) };
        lyricsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lyricsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(lyricsHeaderLeft, 0); Grid.SetColumn(fetchLyricsBtn, 1);
        lyricsHeader.Children.Add(lyricsHeaderLeft); lyricsHeader.Children.Add(fetchLyricsBtn);

        var rightLyricsPanel = new Grid();
        rightLyricsPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightLyricsPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(lyricsHeader, 0); Grid.SetRow(lyricsBox, 1);
        rightLyricsPanel.Children.Add(lyricsHeader); rightLyricsPanel.Children.Add(lyricsBox);

        var bodyGrid = new Grid { ColumnSpacing = 18 };
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(430) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(leftFormGrid, 0);
        Grid.SetColumn(rightLyricsPanel, 1);
        bodyGrid.Children.Add(leftFormGrid);
        bodyGrid.Children.Add(rightLyricsPanel);

        var rootPanel = new StackPanel { Spacing = 12, Width = 860 };
        rootPanel.Children.Add(heroCard);
        rootPanel.Children.Add(bodyGrid);

        dlg = new ContentDialog
        {
            Title = "Song Properties & Lyrics",
            Content = rootPanel,
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Auto-Tag...",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        dlg.Resources["ContentDialogMaxWidth"] = 940.0;
        DialogFooter.MainButtonOnRight(dlg);

        deleteBtn.Click += (_, _) =>
        {
            deletedFromDialog = true;
            dlg?.Hide();
        };

        var dlgResult = await dlg.ShowAsync();
        if (dlgResult == ContentDialogResult.Secondary)
        {
            await OpenAutoTagDialogAsync(new[] { track });
            return;
        }
        if (deletedFromDialog)
        {
            await DeleteTracksToRecycleBinAsync(new[] { track });
            return;
        }
        if (dlgResult != ContentDialogResult.Primary) return;

        var updated = new MusicLibrary.TrackDetails
        {
            Title = titleBox.Text.Trim(),
            Artist = artistBox.Text.Trim(),
            Album = albumBox.Text.Trim(),
            AlbumArtist = albumArtistBox.Text.Trim(),
            Genre = genreBox.Text.Trim(),
            Year = double.IsNaN(yearBox.Value) ? 0 : (int)yearBox.Value,
            TrackNumber = double.IsNaN(trackNumBox.Value) ? 0 : (int)trackNumBox.Value,
            DiscNumber = double.IsNaN(discNumBox.Value) ? 0 : (int)discNumBox.Value,
            Rating = selectedRating,
            Lyrics = lyricsBox.Text.Replace("\r", Environment.NewLine),
            ArtBytes = currentArtBytes,
            ArtMimeType = currentArtMime,
            ArtChanged = artChanged
        };

        DateTime? dateAddedUtc = null;
        string rawDate = dateTextBox.Text.Trim();
        if (!string.IsNullOrEmpty(rawDate) &&
            (DateTime.TryParseExact(rawDate, new[] { "dd/MM/yyyy HH:mm", "dd/MM/yyyy H:mm", "dd/MM/yyyy", "yyyy-MM-dd HH:mm", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var newLocal) ||
             DateTime.TryParse(rawDate, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out newLocal)))
        {
            var newMinuteLocal = new DateTime(newLocal.Year, newLocal.Month, newLocal.Day, newLocal.Hour, newLocal.Minute, 0, DateTimeKind.Local);
            var origMinuteLocal = new DateTime(origLocalDate.Year, origLocalDate.Month, origLocalDate.Day, origLocalDate.Hour, origLocalDate.Minute, 0, DateTimeKind.Local);
            if (newMinuteLocal != origMinuteLocal)
                dateAddedUtc = newMinuteLocal.ToUniversalTime();
        }

        string? renameTo = null;
        string? renameRejectTitle = null;
        string? renameReject = null;
        string desiredName = fileNameBox.Text.Trim();
        string oldPath = track.Path;
        if (!string.IsNullOrEmpty(desiredName) && !string.Equals(desiredName, origNameNoExt, StringComparison.Ordinal))
        {
            if (desiredName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                renameRejectTitle = "Invalid file name";
                renameReject = "The file name contains invalid characters (e.g. \\ / : * ? \" < > |).";
            }
            else
            {
                string candidate = Path.Combine(origDir, desiredName + origExt);
                if (File.Exists(candidate))
                {
                    renameRejectTitle = "File already exists";
                    renameReject = $"A file named \"{desiredName + origExt}\" already exists in this folder.";
                }
                else
                {
                    renameTo = candidate;
                }
            }
        }

        var commit = await SaveTrackDetailsAsync(track, updated, dateAddedUtc: dateAddedUtc, renameTo: renameTo);
        if (!commit.TagsSaved) return;
        RefreshVisibleTracks();

        if (dateAddedUtc.HasValue && !commit.DateWritten)
            await ShowErrorDialogAsync("Could not update Date Added", commit.DateError ?? "Unknown error.");

        if (renameReject != null)
        {
            SaveLibraryCacheSnapshot();
            await ShowErrorDialogAsync(renameRejectTitle ?? "Could not rename file", renameReject);
            return;
        }

        if (renameTo != null)
        {
            if (!commit.Renamed)
            {
                SaveLibraryCacheSnapshot();
                await ShowErrorDialogAsync("Could not rename file", commit.RenameError ?? "Unknown error.");
                return;
            }
            string newPath = renameTo;
            PushUndo(async () =>
            {
                await RenameTrackPathAsync(track, newPath, oldPath);
                ShowHudPill("Undone: File rename");
            });
        }
        SaveLibraryCacheSnapshot();
    }

    private async Task OpenBatchPropertiesDialogAsync(IReadOnlyList<TrackItem> tracks)
    {
        List<(string? Value, int Count)> BuildChoices(Func<TrackItem, string> selector, out string commonValue, out bool mixed)
        {
            var groups = tracks.Select(selector)
                               .Where(v => !string.IsNullOrWhiteSpace(v))
                               .GroupBy(v => v.Trim(), StringComparer.OrdinalIgnoreCase)
                               .Select(g => (Value: (string?)g.First().Trim(), Count: g.Count()))
                               .OrderByDescending(x => x.Count)
                               .ThenBy(x => x.Value, StringComparer.OrdinalIgnoreCase)
                               .ToList();
            int emptyCount = tracks.Count - groups.Sum(g => g.Count);
            mixed = groups.Count > 1 || (groups.Count >= 1 && emptyCount > 0);
            commonValue = !mixed && groups.Count == 1 ? (groups[0].Value ?? string.Empty) : string.Empty;
            if (mixed && emptyCount > 0)
                groups.Add((Value: null, Count: emptyCount));
            return groups;
        }

        var albumArtistByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (tracks.Count <= 250)
        {
            var needLookup = tracks.Where(t => !t.IsCloudOnly && string.IsNullOrEmpty(t.AlbumArtist)).Select(t => t.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (needLookup.Count > 0)
            {
                var readResults = await Task.Run(() =>
                {
                    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string p in needLookup)
                        map[p] = MusicLibrary.ReadAlbumArtist(p);
                    return map;
                });
                foreach (var kv in readResults)
                    albumArtistByPath[kv.Key] = kv.Value;
                foreach (var t in tracks)
                {
                    if (albumArtistByPath.TryGetValue(t.Path, out string? aa) && !string.IsNullOrEmpty(aa))
                        t.AlbumArtist = aa;
                }
            }
        }

        var artistChoices = BuildChoices(t => t.Artist, out string initArtist, out bool mixedArtist);
        var albumChoices = BuildChoices(t => t.Album, out string initAlbum, out bool mixedAlbum);
        var albumArtistChoices = BuildChoices(
            t => albumArtistByPath.TryGetValue(t.Path, out string? aa) ? aa : t.AlbumArtist,
            out string initAlbumArtist,
            out bool mixedAlbumArtist);
        var genreChoices = BuildChoices(t => t.Genre, out string initGenre, out bool mixedGenre);
        var yearChoices = BuildChoices(t => t.Year > 0 ? t.Year.ToString() : string.Empty, out string initYearStr, out bool mixedYear);
        int initYear = !mixedYear && int.TryParse(initYearStr, out int parsedInitYear) ? parsedInitYear : 0;

        var ratingCounts = tracks
            .GroupBy(t => t.Rating is double rv && rv > 0 ? Math.Round(rv * 2.0) / 2.0 : 0.0)
            .ToDictionary(g => g.Key, g => g.Count());
        bool mixedRating = ratingCounts.Count > 1;
        double? initRating = !mixedRating && ratingCounts.Count == 1 ? ratingCounts.Keys.First() : null;

        var chkArtist = new CheckBox { Content = "Artist", MinWidth = 110 };
        var chkAlbum = new CheckBox { Content = "Album", MinWidth = 110 };
        var chkAlbumArtist = new CheckBox { Content = "Album Artist", MinWidth = 110 };
        var chkGenre = new CheckBox { Content = "Genre", MinWidth = 110 };
        var chkYear = new CheckBox { Content = "Year", MinWidth = 110 };
        var chkRating = new CheckBox { Content = "Rating", MinWidth = 110 };
        var chkArt = new CheckBox { Content = "Album Art", MinWidth = 110 };

        var artistBox = new TextBox { Text = initArtist, PlaceholderText = mixedArtist ? "<Multiple values>" : "" };
        var albumBox = new TextBox { Text = initAlbum, PlaceholderText = mixedAlbum ? "<Multiple values>" : "" };
        var albumArtistBox = new TextBox { Text = initAlbumArtist, PlaceholderText = mixedAlbumArtist ? "<Multiple values>" : "" };
        var genreBox = new TextBox { Text = initGenre, PlaceholderText = mixedGenre ? "<Multiple values>" : "" };
        var yearBox = new NumberBox
        {
            Value = initYear > 0 ? initYear : double.NaN,
            PlaceholderText = mixedYear ? "<Multiple values>" : "",
            Minimum = 0,
            Maximum = 2100,
            SpinButtonPlacementMode = yearChoices.Count > 1 ? NumberBoxSpinButtonPlacementMode.Hidden : NumberBoxSpinButtonPlacementMode.Compact
        };

        var ratingCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = mixedRating ? "<Multiple values>" : ""
        };
        ratingCombo.Items.Add(new ComboBoxItem
        {
            Content = ratingCounts.TryGetValue(0.0, out int unratedCount) && mixedRating ? $"Unrated ({unratedCount})" : "Unrated",
            Tag = -1.0
        });
        for (double r = 0.5; r <= 5.0; r += 0.5)
        {
            string label = ratingCounts.TryGetValue(r, out int count) && mixedRating ? $"{r:0.#} ★ ({count})" : $"{r:0.#} ★";
            ratingCombo.Items.Add(new ComboBoxItem { Content = label, Tag = r });
        }
        if (!mixedRating)
        {
            if (initRating is double rv && rv > 0)
            {
                for (int i = 1; i < ratingCombo.Items.Count; i++)
                {
                    if ((ratingCombo.Items[i] as ComboBoxItem)?.Tag is double tagR && Math.Abs(tagR - rv) < 0.05)
                    {
                        ratingCombo.SelectedIndex = i;
                        break;
                    }
                }
            }
            else
            {
                ratingCombo.SelectedIndex = 0;
            }
        }

        artistBox.TextChanged += (_, _) => chkArtist.IsChecked = true;
        albumBox.TextChanged += (_, _) => chkAlbum.IsChecked = true;
        albumArtistBox.TextChanged += (_, _) => chkAlbumArtist.IsChecked = true;
        genreBox.TextChanged += (_, _) => chkGenre.IsChecked = true;
        yearBox.ValueChanged += (_, _) => chkYear.IsChecked = true;
        ratingCombo.SelectionChanged += (_, _) => chkRating.IsChecked = true;

        FrameworkElement WrapWithValuePicker(FrameworkElement input, IReadOnlyList<(string? Value, int Count)> choices, CheckBox targetCheck, Action<string> onPick)
        {
            if (choices.Count <= 1) return input;
            var flyout = new MenuFlyout();
            foreach (var (val, count) in choices)
            {
                string captured = val ?? string.Empty;
                string display = val ?? "<Empty>";
                var item = new MenuFlyoutItem { Text = $"{display} ({count})" };
                item.Click += (_, _) =>
                {
                    onPick(captured);
                    targetCheck.IsChecked = true;
                };
                flyout.Items.Add(item);
            }
            var pickBtn = new Button
            {
                Content = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Glyph = "\uE70D", FontSize = 11 },
                Width = 32,
                MinWidth = 0,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Stretch,
                Flyout = flyout
            };
            ToolTipService.SetToolTip(pickBtn, "Pick from existing values in selection");
            var grid = new Grid { ColumnSpacing = 4 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(input, 0);
            Grid.SetColumn(pickBtn, 1);
            grid.Children.Add(input);
            grid.Children.Add(pickBtn);
            return grid;
        }

        byte[]? batchArtBytes = null;
        string batchArtMime = "image/jpeg";
        var artPreview = new Image { Width = 56, Height = 56, Stretch = Stretch.UniformToFill };
        var artBox = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
            Child = artPreview
        };
        var chooseArtBtn = new Button { Content = "Choose Cover Art..." };
        var clearArtBtn = new Button { Content = "Clear" };

        string defaultCoverQuery = !string.IsNullOrWhiteSpace(initAlbum)
            ? initAlbum
            : (albumChoices.FirstOrDefault(x => x.Value != null).Value ?? initArtist);
        var onlineSearchBox = new TextBox
        {
            PlaceholderText = "Album or artist to search...",
            Text = defaultCoverQuery,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var onlineGoBtn = new Button { Content = "Search" };
        var onlineStatusText = new TextBlock { Text = "", FontSize = 11, Opacity = 0.72 };
        var onlineThumbsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var onlineQueryGrid = new Grid { ColumnSpacing = 6 };
        onlineQueryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        onlineQueryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(onlineSearchBox, 0);
        Grid.SetColumn(onlineGoBtn, 1);
        onlineQueryGrid.Children.Add(onlineSearchBox);
        onlineQueryGrid.Children.Add(onlineGoBtn);

        var onlineArtTray = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
        onlineArtTray.Children.Add(onlineQueryGrid);
        onlineArtTray.Children.Add(onlineThumbsPanel);
        onlineArtTray.Children.Add(onlineStatusText);

        CancellationTokenSource? coverSearchCts = null;
        async Task RunOnlineCoverSearchAsync()
        {
            coverSearchCts?.Cancel();
            coverSearchCts = new CancellationTokenSource();
            var ct = coverSearchCts.Token;

            onlineGoBtn.IsEnabled = false;
            onlineStatusText.Text = "Searching iTunes album art...";
            onlineThumbsPanel.Children.Clear();

            string query = string.IsNullOrWhiteSpace(onlineSearchBox.Text)
                ? (!string.IsNullOrWhiteSpace(albumBox.Text) ? albumBox.Text : artistBox.Text)
                : onlineSearchBox.Text.Trim();
            string artistHint = !string.IsNullOrWhiteSpace(artistBox.Text) ? artistBox.Text.Trim() : initArtist;

            var opts = await AutoTagger.SearchAlbumCoversAsync(query, artistHint, ct);
            if (ct.IsCancellationRequested) return;

            onlineGoBtn.IsEnabled = true;
            if (opts.Count == 0)
            {
                onlineStatusText.Text = "No online covers found — try editing the search query.";
                return;
            }

            onlineStatusText.Text = $"Click a cover below to apply to all {tracks.Count:N0} tracks:";
            foreach (var opt in opts)
            {
                var thumb = new Image { Width = 62, Height = 62, Stretch = Stretch.UniformToFill };
                await SetImageFromBytesAsync(opt.Bytes, thumb);
                var border = new Border
                {
                    Width = 64,
                    Height = 64,
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)),
                    Child = thumb
                };
                ToolTipService.SetToolTip(border, opt.Source);
                var captured = opt.Bytes;
                border.Tapped += async (_, _) =>
                {
                    batchArtBytes = captured;
                    batchArtMime = captured.Length >= 4 && captured[0] == 0x89 && captured[1] == 0x50 ? "image/png" : "image/jpeg";
                    await SetImageFromBytesAsync(batchArtBytes, artPreview);
                    chkArt.IsChecked = true;
                };
                onlineThumbsPanel.Children.Add(border);
            }
        }
        onlineGoBtn.Click += async (_, _) => await RunOnlineCoverSearchAsync();
        onlineSearchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                await RunOnlineCoverSearchAsync();
            }
        };

        var tracksWithArt = tracks.Where(t => t.HasEmbeddedArt).Take(4).ToList();
        var artFlyout = new MenuFlyout();
        foreach (var srcTrack in tracksWithArt)
        {
            var captured = srcTrack;
            var copyItem = new MenuFlyoutItem { Text = $"Copy from \"{captured.DisplayTitle}\"" };
            copyItem.Click += async (_, _) =>
            {
                var det = await Task.Run(() => MusicLibrary.ReadFullDetails(captured.Path));
                if (det.ArtBytes is { Length: > 0 })
                {
                    batchArtBytes = det.ArtBytes;
                    batchArtMime = string.IsNullOrWhiteSpace(det.ArtMimeType) ? "image/jpeg" : det.ArtMimeType;
                    await SetImageFromBytesAsync(batchArtBytes, artPreview);
                    chkArt.IsChecked = true;
                }
            };
            artFlyout.Items.Add(copyItem);
        }
        if (tracksWithArt.Count > 0)
            artFlyout.Items.Add(new MenuFlyoutSeparator());

        var findOnlineItem = new MenuFlyoutItem { Text = "Find cover online..." };
        findOnlineItem.Click += async (_, _) =>
        {
            onlineArtTray.Visibility = Visibility.Visible;
            if (!string.IsNullOrWhiteSpace(albumBox.Text))
                onlineSearchBox.Text = albumBox.Text.Trim();
            await RunOnlineCoverSearchAsync();
        };
        artFlyout.Items.Add(findOnlineItem);

        var browseFileItem = new MenuFlyoutItem { Text = "Browse image file..." };
        browseFileItem.Click += async (_, _) =>
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add(".jpg"); picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".png"); picker.FileTypeFilter.Add(".webp");
            var picked = await picker.PickSingleFileAsync();
            if (picked == null) return;
            batchArtBytes = await File.ReadAllBytesAsync(picked.Path);
            string ext = Path.GetExtension(picked.Path).ToLowerInvariant();
            batchArtMime = ext == ".png" ? "image/png" : ext == ".webp" ? "image/webp" : "image/jpeg";
            await SetImageFromBytesAsync(batchArtBytes, artPreview);
            chkArt.IsChecked = true;
        };
        artFlyout.Items.Add(browseFileItem);
        chooseArtBtn.Flyout = artFlyout;

        clearArtBtn.Click += (_, _) =>
        {
            batchArtBytes = null;
            artPreview.Source = null;
            chkArt.IsChecked = true;
        };

        Grid MakeRow(CheckBox cb, FrameworkElement ctrl)
        {
            var g = new Grid { ColumnSpacing = 10 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(cb, 0);
            Grid.SetColumn(ctrl, 1);
            g.Children.Add(cb);
            g.Children.Add(ctrl);
            return g;
        }

        var artControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        artControls.Children.Add(artBox);
        artControls.Children.Add(chooseArtBtn);
        artControls.Children.Add(clearArtBtn);

        var panel = new StackPanel { Spacing = 10, Width = 490 };
        panel.Children.Add(new TextBlock { Text = $"Checked fields will be applied to all {tracks.Count:N0} selected tracks.", FontSize = 12, Opacity = 0.75 });
        panel.Children.Add(MakeRow(chkArtist, WrapWithValuePicker(artistBox, artistChoices, chkArtist, v => artistBox.Text = v)));
        panel.Children.Add(MakeRow(chkAlbum, WrapWithValuePicker(albumBox, albumChoices, chkAlbum, v => albumBox.Text = v)));
        panel.Children.Add(MakeRow(chkAlbumArtist, WrapWithValuePicker(albumArtistBox, albumArtistChoices, chkAlbumArtist, v => albumArtistBox.Text = v)));
        panel.Children.Add(MakeRow(chkGenre, WrapWithValuePicker(genreBox, genreChoices, chkGenre, v => genreBox.Text = v)));
        panel.Children.Add(MakeRow(chkYear, WrapWithValuePicker(yearBox, yearChoices, chkYear, v => yearBox.Value = int.TryParse(v, out int y) ? y : double.NaN)));
        panel.Children.Add(MakeRow(chkRating, ratingCombo));
        panel.Children.Add(MakeRow(chkArt, artControls));
        panel.Children.Add(onlineArtTray);

        var dlg = new ContentDialog
        {
            Title = $"Batch Properties ({tracks.Count:N0} tracks)",
            Content = panel,
            PrimaryButtonText = "Apply to all",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        dlg.Resources["ContentDialogMaxWidth"] = 560.0;
        DialogFooter.MainButtonOnRight(dlg);

        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

        bool applyRating = chkRating.IsChecked == true && ratingCombo.SelectedItem is ComboBoxItem;
        bool anyField = chkArtist.IsChecked == true
            || chkAlbum.IsChecked == true
            || chkAlbumArtist.IsChecked == true
            || chkGenre.IsChecked == true
            || chkYear.IsChecked == true
            || applyRating
            || chkArt.IsChecked == true;
        if (!anyField) return;

        var snapshots = new List<(TrackItem Track, MusicLibrary.TrackDetails Before)>();
        var skippedErrors = new List<string>();
        foreach (var t in tracks)
        {
            if (t.IsCloudOnly)
            {
                skippedErrors.Add($"{t.FileName}: cloud-only file is not downloaded locally.");
                continue;
            }

            var (readOk, cur, readErr) = await ReadTrackDetailsSafelyAsync(t.Path);
            if (!readOk)
            {
                skippedErrors.Add($"{t.FileName}: {readErr ?? "could not read tags."}");
                continue;
            }

            double? existingRating = ResolveTrackRating(t, cur.Rating);
            var before = new MusicLibrary.TrackDetails
            {
                Title = cur.Title,
                Artist = cur.Artist,
                Album = cur.Album,
                AlbumArtist = cur.AlbumArtist,
                Genre = cur.Genre,
                Year = cur.Year,
                TrackNumber = cur.TrackNumber,
                DiscNumber = cur.DiscNumber,
                Rating = existingRating,
                Lyrics = cur.Lyrics,
                ArtBytes = cur.ArtBytes,
                ArtMimeType = cur.ArtMimeType,
                ArtChanged = chkArt.IsChecked == true
            };

            var updated = new MusicLibrary.TrackDetails
            {
                Title = cur.Title,
                Artist = chkArtist.IsChecked == true ? artistBox.Text.Trim() : cur.Artist,
                Album = chkAlbum.IsChecked == true ? albumBox.Text.Trim() : cur.Album,
                AlbumArtist = chkAlbumArtist.IsChecked == true ? albumArtistBox.Text.Trim() : cur.AlbumArtist,
                Genre = chkGenre.IsChecked == true ? genreBox.Text.Trim() : cur.Genre,
                Year = chkYear.IsChecked == true ? (double.IsNaN(yearBox.Value) ? 0 : (int)yearBox.Value) : cur.Year,
                TrackNumber = cur.TrackNumber,
                DiscNumber = cur.DiscNumber,
                Rating = applyRating
                    ? ((ratingCombo.SelectedItem as ComboBoxItem)?.Tag is double rv && rv > 0 ? rv : null)
                    : existingRating,
                Lyrics = cur.Lyrics,
                ArtBytes = chkArt.IsChecked == true ? batchArtBytes : cur.ArtBytes,
                ArtMimeType = chkArt.IsChecked == true ? batchArtMime : cur.ArtMimeType,
                ArtChanged = chkArt.IsChecked == true
            };
            if ((await SaveTrackDetailsAsync(t, updated, pushUndo: false)).TagsSaved)
                snapshots.Add((t, before));
        }

        if (snapshots.Count > 0)
        {
            PushUndo(async () =>
            {
                foreach (var (tr, before) in snapshots)
                    await SaveTrackDetailsAsync(tr, before, pushUndo: false);
                RefreshVisibleTracks();
                SaveLibraryCacheSnapshot();
                ShowHudPill($"Undone: Batch edit ({snapshots.Count} tracks)");
            });

            RefreshVisibleTracks();
            SaveLibraryCacheSnapshot();
            ShowHudPill($"Updated {snapshots.Count} track(s)");
        }

        if (skippedErrors.Count > 0)
            await ShowErrorDialogAsync("Some tracks could not be updated", string.Join("\n", skippedErrors.Take(10)));
    }

    private async Task OpenBatchRenameDialogAsync(IReadOnlyList<TrackItem> tracks)
    {
        if (tracks.Count == 0) return;

        var patternCombo = new ComboBox { Header = "Filename pattern preset", HorizontalAlignment = HorizontalAlignment.Stretch };
        patternCombo.Items.Add("{Artist} - {Title}");
        patternCombo.Items.Add("{Track:00} - {Title}");
        patternCombo.Items.Add("{Track:00} - {Artist} - {Title}");
        patternCombo.Items.Add("{Album} - {Track:00} - {Title}");
        patternCombo.SelectedIndex = 0;

        var patternBox = new TextBox { Header = "Custom pattern (tokens: {Artist}, {Title}, {Album}, {Track:00}, {Year})", Text = "{Artist} - {Title}" };
        var previewList = new ListBox { MaxHeight = 280 };

        string SanitizeSegment(string s)
        {
            string cleaned = s ?? string.Empty;
            foreach (char c in Path.GetInvalidFileNameChars())
                cleaned = cleaned.Replace(c, '_');
            return Regex.Replace(cleaned.Trim(), @"\s{2,}", " ");
        }

        string ComputeNewName(TrackItem t, string pattern)
        {
            string result = pattern
                .Replace("{Artist}", string.IsNullOrWhiteSpace(t.Artist) ? "Unknown Artist" : t.Artist, StringComparison.OrdinalIgnoreCase)
                .Replace("{Title}", t.DisplayTitle, StringComparison.OrdinalIgnoreCase)
                .Replace("{Album}", string.IsNullOrWhiteSpace(t.Album) ? "Unknown Album" : t.Album, StringComparison.OrdinalIgnoreCase)
                .Replace("{Year}", t.Year > 0 ? t.Year.ToString() : string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("{Track:00}", t.TrackNumber > 0 ? t.TrackNumber.ToString("D2") : "00", StringComparison.OrdinalIgnoreCase)
                .Replace("{Track}", t.TrackNumber > 0 ? t.TrackNumber.ToString() : string.Empty, StringComparison.OrdinalIgnoreCase);
            return SanitizeSegment(result).Trim(' ', '-', '.');
        }

        List<(TrackItem Track, string OldPath, string NewPath)> ComputePlan()
        {
            var plan = new List<(TrackItem, string, string)>();
            string pat = patternBox.Text ?? "{Artist} - {Title}";
            foreach (var t in tracks)
            {
                string dir = Path.GetDirectoryName(t.Path) ?? string.Empty;
                string ext = Path.GetExtension(t.Path);
                string baseName = ComputeNewName(t, pat);
                if (string.IsNullOrWhiteSpace(baseName)) continue;
                string newPath = Path.Combine(dir, baseName + ext);
                if (!string.Equals(newPath, t.Path, StringComparison.OrdinalIgnoreCase))
                    plan.Add((t, t.Path, newPath));
            }
            return plan;
        }

        void RefreshPreview()
        {
            previewList.Items.Clear();
            var plan = ComputePlan();
            if (plan.Count == 0)
            {
                previewList.Items.Add("No files need renaming for this pattern.");
                return;
            }
            foreach (var (t, oldP, newP) in plan.Take(100))
            {
                previewList.Items.Add($"{Path.GetFileName(oldP)}  →  {Path.GetFileName(newP)}");
            }
        }

        patternCombo.SelectionChanged += (_, _) =>
        {
            if (patternCombo.SelectedItem is string s) patternBox.Text = s;
        };
        patternBox.TextChanged += (_, _) => RefreshPreview();
        RefreshPreview();

        var panel = new StackPanel { Spacing = 10, Width = 580 };
        panel.Children.Add(patternCombo);
        panel.Children.Add(patternBox);
        panel.Children.Add(new TextBlock { Text = "Preview (Before → After):", FontSize = 12, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(previewList);

        var dlg = new ContentDialog
        {
            Title = $"Rename {tracks.Count} {(tracks.Count == 1 ? "file" : "files")} from tags",
            Content = panel,
            PrimaryButtonText = "Rename files",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        dlg.Resources["ContentDialogMaxWidth"] = 660.0;
        DialogFooter.MainButtonOnRight(dlg);

        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

        var finalPlan = ComputePlan();
        var succeeded = new List<(TrackItem Track, string OldPath, string NewPath)>();
        var errors = new List<string>();
        foreach (var (t, oldP, newP) in finalPlan)
        {
            if (File.Exists(newP))
            {
                errors.Add($"{Path.GetFileName(newP)} already exists.");
                continue;
            }
            var (ok, err) = await RenameTrackPathAsync(t, oldP, newP);
            if (ok) succeeded.Add((t, oldP, newP));
            else errors.Add($"{Path.GetFileName(oldP)}: {err}");
        }

        if (succeeded.Count > 0)
        {
            PushUndo(async () =>
            {
                foreach (var (t, oldP, newP) in succeeded)
                {
                    if (!File.Exists(oldP))
                        await RenameTrackPathAsync(t, newP, oldP);
                }
                SaveLibraryCacheSnapshot();
                ShowHudPill($"Undone: Renamed {succeeded.Count} file(s)");
            });
            SaveLibraryCacheSnapshot();
            ShowHudPill($"Renamed {succeeded.Count} file(s)");
        }
        if (errors.Count > 0)
            await ShowErrorDialogAsync("Some files could not be renamed", string.Join("\n", errors));
    }

    private async Task OpenAutoTagDialogAsync(IReadOnlyList<TrackItem> tracks)
    {
        if (tracks.Count == 0) return;

        for (int trackIdx = 0; trackIdx < tracks.Count; trackIdx++)
        {
            var track = tracks[trackIdx];
            if (track.IsCloudOnly)
            {
                await ShowErrorDialogAsync("Cloud-only file", $"\"{track.FileName}\" is cloud-only in OneDrive. Download it before auto-tagging.");
                continue;
            }
            var (readOk, current, readErr) = await ReadTrackDetailsSafelyAsync(track.Path);
            if (!readOk)
            {
                await ShowErrorDialogAsync(
                    "Could not read track properties",
                    $"Failed to read tags from \"{track.FileName}\":\n\n{readErr ?? "The file may be unavailable or in use."}");
                continue;
            }
            var parsed = AutoTagger.ParseFromFilename(track.Path);

            // Same quiet field label as the Properties dialog.
            TextBlock FieldLabel(string text) => new() { Text = text, FontSize = 11.5, Opacity = 0.72, Margin = new Thickness(2, 0, 0, 0) };
            string initialTitle = string.IsNullOrWhiteSpace(current.Title) ? parsed.Title : current.Title;
            string cleanedInitialTitle = AutoTagger.CleanQueryTitle(initialTitle);
            string initialArtist = string.IsNullOrWhiteSpace(current.Artist) ? parsed.Artist : current.Artist;
            string initialAlbum = !string.IsNullOrWhiteSpace(current.Album)
                ? current.Album.Trim()
                : (!string.Equals(parsed.Album, initialArtist, StringComparison.OrdinalIgnoreCase) ? parsed.Album : string.Empty);

            var queryAlbumBox = new TextBox
            {
                Header = FieldLabel("Search Album"),
                Text = initialAlbum,
                PlaceholderText = "Album name...",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var queryArtistBox = new TextBox
            {
                Header = FieldLabel("Search Artist"),
                Text = initialArtist,
                PlaceholderText = "Artist name...",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var queryTitleBox = new TextBox
            {
                Header = FieldLabel("Search Title (optional)"),
                Text = string.IsNullOrWhiteSpace(cleanedInitialTitle) ? initialTitle : cleanedInitialTitle,
                PlaceholderText = "Clear for album-only search...",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var searchBtn = new Button { Content = "Search", VerticalAlignment = VerticalAlignment.Bottom };
            var loadingRing = new ProgressRing { Width = 18, Height = 18, IsActive = true, VerticalAlignment = VerticalAlignment.Center };
            var statusLabel = new TextBlock { FontSize = 11, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, Text = "Searching MusicBrainz, iTunes & LRCLIB..." };

            var searchRow = new Grid { ColumnSpacing = 8 };
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(queryAlbumBox, 0);
            Grid.SetColumn(queryArtistBox, 1);
            Grid.SetColumn(queryTitleBox, 2);
            Grid.SetColumn(searchBtn, 3);
            searchRow.Children.Add(queryAlbumBox);
            searchRow.Children.Add(queryArtistBox);
            searchRow.Children.Add(queryTitleBox);
            searchRow.Children.Add(searchBtn);

            var matchCombo = new ComboBox { Header = FieldLabel("Matched Release / Source"), HorizontalAlignment = HorizontalAlignment.Stretch };

            var selectAllBtn = new Button { Content = "Recommended", Padding = new Thickness(10, 4, 10, 4), FontSize = 11 };
            var emptyOnlyBtn = new Button { Content = "Only Empty Fields", Padding = new Thickness(10, 4, 10, 4), FontSize = 11 };
            var uncheckAllBtn = new Button { Content = "Uncheck All", Padding = new Thickness(10, 4, 10, 4), FontSize = 11 };
            Button? applyAlbumBatchBtn = null;
            var presetButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            presetButtons.Children.Add(selectAllBtn);
            presetButtons.Children.Add(emptyOnlyBtn);
            presetButtons.Children.Add(uncheckAllBtn);
            if (tracks.Count > 1 && trackIdx < tracks.Count - 1)
            {
                applyAlbumBatchBtn = new Button
                {
                    Content = $"Apply Album & Art to All ({tracks.Count - trackIdx})",
                    Padding = new Thickness(10, 4, 10, 4),
                    FontSize = 11
                };
                ToolTipService.SetToolTip(applyAlbumBatchBtn, "Applies checked Album, Album Artist, Genre, Year, and Cover Art across this track and all remaining tracks in the selection");
                presetButtons.Children.Add(applyAlbumBatchBtn);
            }

            var statusPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            statusPanel.Children.Add(loadingRing);
            statusPanel.Children.Add(statusLabel);

            var presetRow = new Grid();
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(presetButtons, 0);
            Grid.SetColumn(statusPanel, 1);
            presetRow.Children.Add(presetButtons);
            presetRow.Children.Add(statusPanel);

            CheckBox MakeCheck(string label) => new() { Content = label, VerticalAlignment = VerticalAlignment.Center, MinWidth = 110 };
            TextBox MakeProposedBox() => new() { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
            TextBlock MakeCurrentHint(string cur) => new()
            {
                Text = string.IsNullOrWhiteSpace(cur) ? "(empty)" : cur,
                FontSize = 11,
                Opacity = 0.65,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };

            var chkTitle = MakeCheck("Title");
            var chkArtist = MakeCheck("Artist");
            var chkAlbum = MakeCheck("Album");
            var chkAlbumArtist = MakeCheck("Album Artist");
            var chkGenre = MakeCheck("Genre");
            var chkYear = MakeCheck("Year");
            var chkTrack = MakeCheck("Track #");
            var chkLyrics = MakeCheck("Lyrics");
            var chkArt = MakeCheck("Album Art");

            var boxTitle = MakeProposedBox();
            var boxArtist = MakeProposedBox();
            var boxAlbum = MakeProposedBox();
            var boxAlbumArtist = MakeProposedBox();
            var boxGenre = MakeProposedBox();
            var boxYear = MakeProposedBox();
            var boxTrack = MakeProposedBox();
            var boxLyrics = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Height = 116,
                FontSize = 12
            };
            ScrollViewer.SetVerticalScrollBarVisibility(boxLyrics, ScrollBarVisibility.Auto);

            Grid MakeDiffRow(CheckBox chk, string currentVal, Control proposedCtrl)
            {
                var g = new Grid { ColumnSpacing = 8 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(138) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(124) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var curTb = MakeCurrentHint(currentVal);
                Grid.SetColumn(chk, 0); Grid.SetColumn(curTb, 1); Grid.SetColumn(proposedCtrl, 2);
                g.Children.Add(chk); g.Children.Add(curTb); g.Children.Add(proposedCtrl);
                return g;
            }

            var diffHeader = new Grid { ColumnSpacing = 8 };
            diffHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(138) });
            diffHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(124) });
            diffHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var hField = new TextBlock { Text = "Apply Field", FontSize = 11, Opacity = 0.7 };
            var hCur = new TextBlock { Text = "Current Tag", FontSize = 11, Opacity = 0.7 };
            var hNew = new TextBlock { Text = "Proposed Tag (Editable)", FontSize = 11, Opacity = 0.7 };
            Grid.SetColumn(hField, 0); Grid.SetColumn(hCur, 1); Grid.SetColumn(hNew, 2);
            diffHeader.Children.Add(hField); diffHeader.Children.Add(hCur); diffHeader.Children.Add(hNew);

            var leftCol = new StackPanel { Spacing = 6 };
            leftCol.Children.Add(diffHeader);
            leftCol.Children.Add(MakeDiffRow(chkTitle, current.Title, boxTitle));
            leftCol.Children.Add(MakeDiffRow(chkArtist, current.Artist, boxArtist));
            leftCol.Children.Add(MakeDiffRow(chkAlbum, current.Album, boxAlbum));
            leftCol.Children.Add(MakeDiffRow(chkAlbumArtist, current.AlbumArtist, boxAlbumArtist));
            leftCol.Children.Add(MakeDiffRow(chkGenre, current.Genre, boxGenre));
            leftCol.Children.Add(MakeDiffRow(chkYear, current.Year > 0 ? current.Year.ToString() : "", boxYear));
            leftCol.Children.Add(MakeDiffRow(chkTrack, current.TrackNumber > 0 ? current.TrackNumber.ToString() : "", boxTrack));
            leftCol.Children.Add(MakeDiffRow(chkLyrics, string.IsNullOrWhiteSpace(current.Lyrics) ? "" : "(has lyrics)", boxLyrics));

            var curArtImg = new Image { Width = 64, Height = 64, Stretch = Stretch.UniformToFill };
            await SetImageFromBytesAsync(current.ArtBytes, curArtImg);
            var curArtBorder = new Border
            {
                Width = 64,
                Height = 64,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                Child = curArtImg
            };

            var selArtImg = new Image { Width = 120, Height = 120, Stretch = Stretch.UniformToFill };
            var selArtBorder = new Border
            {
                Width = 120,
                Height = 120,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(180, 255, 200, 59)),
                BorderThickness = new Thickness(1.5),
                Child = selArtImg
            };

            var artThumbsGrid = new Grid
            {
                ColumnSpacing = 8,
                RowSpacing = 8,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            for (int c = 0; c < 3; c++)
                artThumbsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            var artThumbsScroll = new ScrollViewer
            {
                Content = artThumbsGrid,
                MaxHeight = 236,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            var artHintText = new TextBlock { Text = "No cover options yet", FontSize = 11, Opacity = 0.65 };

            var rightCol = new StackPanel { Spacing = 8 };
            rightCol.Children.Add(chkArt);
            var artCompare = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            artCompare.Children.Add(new StackPanel { Spacing = 2, Children = { new TextBlock { Text = "Current", FontSize = 10.5, Opacity = 0.7 }, curArtBorder } });
            artCompare.Children.Add(new StackPanel { Spacing = 2, Children = { new TextBlock { Text = "Selected New", FontSize = 10.5, Opacity = 0.7 }, selArtBorder } });
            rightCol.Children.Add(artCompare);
            rightCol.Children.Add(new TextBlock { Text = "Cover Art Options (click to choose):", FontSize = 11, Opacity = 0.8 });
            rightCol.Children.Add(artHintText);
            rightCol.Children.Add(artThumbsScroll);

            byte[]? chosenArtBytes = null;
            AutoTagSearchResult? latestResult = null;
            var artThumbBorders = new List<Border>();

            async Task SelectArtOptionAsync(byte[]? bytes, int thumbIndex)
            {
                chosenArtBytes = bytes;
                await SetImageFromBytesAsync(bytes, selArtImg);
                for (int i = 0; i < artThumbBorders.Count; i++)
                {
                    artThumbBorders[i].BorderBrush = i == thumbIndex
                        ? new SolidColorBrush(Color.FromArgb(255, 255, 200, 59))
                        : new SolidColorBrush(Color.FromArgb(50, 128, 128, 128));
                    artThumbBorders[i].BorderThickness = new Thickness(i == thumbIndex ? 2 : 1);
                }
            }

            bool applyBatchAlbumToRest = false;

            void ApplyRecommendedChecks(bool onlyEmpty, bool protectExistingAlbum = true)
            {
                static string Norm(string s) => s.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
                bool ShouldCheck(string proposed, string existing) =>
                    !string.IsNullOrWhiteSpace(proposed) &&
                    !string.Equals(Norm(proposed), Norm(existing), StringComparison.Ordinal) &&
                    (!onlyEmpty || string.IsNullOrWhiteSpace(existing));

                // Never auto-check Album / Track # to overwrite a user's existing known album with an unrelated release!
                bool mismatchedDifferentAlbum = protectExistingAlbum &&
                    !string.IsNullOrWhiteSpace(current.Album) &&
                    !string.IsNullOrWhiteSpace(boxAlbum.Text) &&
                    AutoTagger.AlbumSimilarity(current.Album, boxAlbum.Text) < 0.45;

                chkTitle.IsChecked = ShouldCheck(boxTitle.Text, current.Title);
                chkArtist.IsChecked = ShouldCheck(boxArtist.Text, current.Artist);
                chkAlbum.IsChecked = !mismatchedDifferentAlbum && ShouldCheck(boxAlbum.Text, current.Album);
                chkAlbumArtist.IsChecked = ShouldCheck(boxAlbumArtist.Text, current.AlbumArtist);
                chkGenre.IsChecked = ShouldCheck(boxGenre.Text, current.Genre);
                chkYear.IsChecked = !mismatchedDifferentAlbum && ShouldCheck(boxYear.Text, current.Year > 0 ? current.Year.ToString() : "");
                chkTrack.IsChecked = !mismatchedDifferentAlbum && ShouldCheck(boxTrack.Text, current.TrackNumber > 0 ? current.TrackNumber.ToString() : "");
                chkLyrics.IsChecked = ShouldCheck(boxLyrics.Text, current.Lyrics);
                bool sameArt = chosenArtBytes is { Length: > 0 } &&
                               current.ArtBytes is { Length: > 0 } &&
                               chosenArtBytes.AsSpan().SequenceEqual(current.ArtBytes);
                chkArt.IsChecked = chosenArtBytes is { Length: > 0 } && !sameArt && (!onlyEmpty || current.ArtBytes is not { Length: > 0 });
            }

            void PopulateCandidate(AutoTagCandidate c)
            {
                boxTitle.Text = !string.IsNullOrWhiteSpace(c.Title) ? c.Title : current.Title;
                boxArtist.Text = c.Artist;
                boxAlbum.Text = c.Album;
                boxAlbumArtist.Text = c.AlbumArtist;
                boxGenre.Text = c.Genre;
                boxYear.Text = c.Year > 0 ? c.Year.ToString() : string.Empty;
                boxTrack.Text = c.TrackNumber > 0 ? c.TrackNumber.ToString() : (current.TrackNumber > 0 ? current.TrackNumber.ToString() : string.Empty);
                ApplyRecommendedChecks(onlyEmpty: false, protectExistingAlbum: true);
            }

            selectAllBtn.Click += (_, _) => ApplyRecommendedChecks(onlyEmpty: false, protectExistingAlbum: true);
            emptyOnlyBtn.Click += (_, _) => ApplyRecommendedChecks(onlyEmpty: true, protectExistingAlbum: false);
            uncheckAllBtn.Click += (_, _) =>
            {
                foreach (var cb in new[] { chkTitle, chkArtist, chkAlbum, chkAlbumArtist, chkGenre, chkYear, chkTrack, chkLyrics, chkArt })
                    cb.IsChecked = false;
            };

            matchCombo.SelectionChanged += async (_, _) =>
            {
                if (latestResult == null || matchCombo.SelectedIndex < 0 || matchCombo.SelectedIndex >= latestResult.Candidates.Count) return;
                var c = latestResult.Candidates[matchCombo.SelectedIndex];
                if (!string.IsNullOrEmpty(c.ArtUrl))
                {
                    int artIdx = latestResult.ArtOptions.FindIndex(a => string.Equals(a.Url, c.ArtUrl, StringComparison.OrdinalIgnoreCase));
                    if (artIdx >= 0)
                        await SelectArtOptionAsync(latestResult.ArtOptions[artIdx].Bytes, artIdx);
                }
                PopulateCandidate(c);
            };

            CancellationTokenSource? searchCts = null;
            async Task RunSearchAsync()
            {
                searchCts?.Cancel();
                searchCts = new CancellationTokenSource();
                var token = searchCts.Token;

                loadingRing.IsActive = true;
                loadingRing.Visibility = Visibility.Visible;
                statusLabel.Text = "Searching MusicBrainz, iTunes & LRCLIB...";
                searchBtn.IsEnabled = false;

                var res = await AutoTagger.SearchAsync(
                    track.Path,
                    queryTitleBox.Text,
                    queryArtistBox.Text,
                    track.Duration,
                    token,
                    albumHint: queryAlbumBox.Text,
                    yearHint: current.Year,
                    trackMatchHint: initialTitle,
                    trackNumberHint: current.TrackNumber);
                if (token.IsCancellationRequested) return;

                latestResult = res;
                loadingRing.IsActive = false;
                loadingRing.Visibility = Visibility.Collapsed;
                searchBtn.IsEnabled = true;

                matchCombo.Items.Clear();
                foreach (var c in res.Candidates) matchCombo.Items.Add(c.DisplayLabel);

                boxLyrics.Text = res.Lyrics.Replace("\r\n", "\r").Replace("\n", "\r");

                artThumbsGrid.Children.Clear();
                artThumbsGrid.RowDefinitions.Clear();
                artThumbBorders.Clear();
                if (res.ArtOptions.Count > 0)
                {
                    artHintText.Visibility = Visibility.Collapsed;
                    int rows = (res.ArtOptions.Count + 2) / 3;
                    for (int r = 0; r < rows; r++)
                        artThumbsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                    for (int i = 0; i < res.ArtOptions.Count; i++)
                    {
                        int capturedIdx = i;
                        var opt = res.ArtOptions[i];
                        var thumbImg = new Image { Width = 70, Height = 70, Stretch = Stretch.UniformToFill };
                        await SetImageFromBytesAsync(opt.Bytes, thumbImg);
                        var b = new Border
                        {
                            Width = 72,
                            Height = 72,
                            CornerRadius = new CornerRadius(6),
                            BorderThickness = new Thickness(1),
                            BorderBrush = new SolidColorBrush(Color.FromArgb(50, 128, 128, 128)),
                            Child = thumbImg
                        };
                        ToolTipService.SetToolTip(b, $"{opt.Source} cover #{i + 1}");
                        b.Tapped += async (_, _) =>
                        {
                            await SelectArtOptionAsync(opt.Bytes, capturedIdx);
                            chkArt.IsChecked = true;
                        };
                        Grid.SetRow(b, i / 3);
                        Grid.SetColumn(b, i % 3);
                        artThumbBorders.Add(b);
                        artThumbsGrid.Children.Add(b);
                    }
                    await SelectArtOptionAsync(res.ArtOptions[0].Bytes, 0);
                }
                else
                {
                    artHintText.Visibility = Visibility.Visible;
                    await SelectArtOptionAsync(null, -1);
                }

                if (res.Candidates.Count > 0)
                    matchCombo.SelectedIndex = 0;

                statusLabel.Text = $"{res.Candidates.Count} match(es), {res.ArtOptions.Count} cover(s){(string.IsNullOrEmpty(res.Lyrics) ? "" : ", lyrics found")}";
            }

            searchBtn.Click += async (_, _) => await RunSearchAsync();
            async void QueryBox_KeyDown(object _, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
            {
                if (e.Key == Windows.System.VirtualKey.Enter)
                {
                    e.Handled = true;
                    await RunSearchAsync();
                }
            }
            queryTitleBox.KeyDown += QueryBox_KeyDown;
            queryArtistBox.KeyDown += QueryBox_KeyDown;
            queryAlbumBox.KeyDown += QueryBox_KeyDown;

            var bodyGrid = new Grid { ColumnSpacing = 18, HorizontalAlignment = HorizontalAlignment.Stretch };
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            Grid.SetColumn(leftCol, 0); Grid.SetColumn(rightCol, 1);
            bodyGrid.Children.Add(leftCol); bodyGrid.Children.Add(rightCol);

            var rootPanel = new StackPanel { Spacing = 10, Width = 860, Padding = new Thickness(0, 0, 14, 0) };
            rootPanel.Children.Add(searchRow);
            rootPanel.Children.Add(matchCombo);
            rootPanel.Children.Add(presetRow);
            rootPanel.Children.Add(bodyGrid);

            var scroll = new ScrollViewer { Content = rootPanel, MaxHeight = 620 };
            string trackCountSuffix = tracks.Count > 1 ? $" ({trackIdx + 1} / {tracks.Count})" : "";
            var dlg = new ContentDialog
            {
                Title = $"Auto-Tag{trackCountSuffix} — {track.DisplayTitle}",
                Content = scroll,
                PrimaryButtonText = tracks.Count > 1 && trackIdx < tracks.Count - 1 ? "Apply & Next" : "Apply Selected",
                SecondaryButtonText = tracks.Count > 1 && trackIdx < tracks.Count - 1 ? "Skip" : "",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = RootGrid.RequestedTheme
            };
            dlg.Resources["ContentDialogMaxWidth"] = 980.0;
            dlg.Resources["ContentDialogMaxHeight"] = 800.0;
            DialogFooter.MainButtonOnRight(dlg);

            if (applyAlbumBatchBtn != null)
            {
                applyAlbumBatchBtn.Click += (_, _) =>
                {
                    applyBatchAlbumToRest = true;
                    dlg.Hide();
                };
            }

            _ = RunSearchAsync();
            var dlgResult = await dlg.ShowAsync();
            searchCts?.Cancel();

            if (dlgResult == ContentDialogResult.None && !applyBatchAlbumToRest) break;
            if (dlgResult == ContentDialogResult.Secondary && !applyBatchAlbumToRest) continue;

            bool applyArt = chkArt.IsChecked == true && chosenArtBytes is { Length: > 0 };
            string artMime = applyArt
                ? (chosenArtBytes!.Length >= 4 && chosenArtBytes[0] == 0x89 && chosenArtBytes[1] == 0x50 ? "image/png" : "image/jpeg")
                : current.ArtMimeType;
            var updated = new MusicLibrary.TrackDetails
            {
                Title = chkTitle.IsChecked == true ? boxTitle.Text.Trim() : current.Title,
                Artist = chkArtist.IsChecked == true ? boxArtist.Text.Trim() : current.Artist,
                Album = chkAlbum.IsChecked == true ? boxAlbum.Text.Trim() : current.Album,
                AlbumArtist = chkAlbumArtist.IsChecked == true ? boxAlbumArtist.Text.Trim() : current.AlbumArtist,
                Genre = chkGenre.IsChecked == true ? boxGenre.Text.Trim() : current.Genre,
                Year = chkYear.IsChecked == true && int.TryParse(boxYear.Text.Trim(), out int yVal) ? yVal : current.Year,
                TrackNumber = chkTrack.IsChecked == true && int.TryParse(boxTrack.Text.Trim(), out int tVal) ? tVal : current.TrackNumber,
                DiscNumber = current.DiscNumber,
                Rating = ResolveTrackRating(track, current.Rating),
                Lyrics = chkLyrics.IsChecked == true ? boxLyrics.Text.Replace("\r", Environment.NewLine) : current.Lyrics,
                ArtBytes = applyArt ? chosenArtBytes : current.ArtBytes,
                ArtMimeType = artMime,
                ArtChanged = applyArt
            };

            var batchSnapshots = applyBatchAlbumToRest ? new List<(TrackItem Track, MusicLibrary.TrackDetails Before)>() : null;
            if (batchSnapshots != null)
            {
                current.Rating = ResolveTrackRating(track, current.Rating);
                current.ArtChanged = applyArt;
            }

            bool firstSaved = (await SaveTrackDetailsAsync(track, updated, pushUndo: !applyBatchAlbumToRest)).TagsSaved;
            if (firstSaved)
            {
                batchSnapshots?.Add((track, current));
                if (!applyBatchAlbumToRest)
                    RefreshVisibleTracks();
            }

            if (applyBatchAlbumToRest)
            {
                for (int restIdx = trackIdx + 1; restIdx < tracks.Count; restIdx++)
                {
                    var peerTrack = tracks[restIdx];
                    if (peerTrack.IsCloudOnly) continue;
                    var (pOk, pCur, _) = await ReadTrackDetailsSafelyAsync(peerTrack.Path);
                    if (!pOk) continue;

                    double? pRating = ResolveTrackRating(peerTrack, pCur.Rating);
                    pCur.Rating = pRating;
                    pCur.ArtChanged = applyArt;

                    var peerUpdated = new MusicLibrary.TrackDetails
                    {
                        Title = pCur.Title,
                        Artist = chkArtist.IsChecked == true ? boxArtist.Text.Trim() : pCur.Artist,
                        Album = chkAlbum.IsChecked == true ? boxAlbum.Text.Trim() : pCur.Album,
                        AlbumArtist = chkAlbumArtist.IsChecked == true ? boxAlbumArtist.Text.Trim() : pCur.AlbumArtist,
                        Genre = chkGenre.IsChecked == true ? boxGenre.Text.Trim() : pCur.Genre,
                        Year = chkYear.IsChecked == true && int.TryParse(boxYear.Text.Trim(), out int pyVal) ? pyVal : pCur.Year,
                        TrackNumber = pCur.TrackNumber,
                        DiscNumber = pCur.DiscNumber,
                        Rating = pRating,
                        Lyrics = pCur.Lyrics,
                        ArtBytes = applyArt ? chosenArtBytes : pCur.ArtBytes,
                        ArtMimeType = applyArt ? artMime : pCur.ArtMimeType,
                        ArtChanged = applyArt
                    };
                    if ((await SaveTrackDetailsAsync(peerTrack, peerUpdated, pushUndo: false)).TagsSaved)
                        batchSnapshots!.Add((peerTrack, pCur));
                }

                if (batchSnapshots!.Count > 0)
                {
                    PushUndo(async () =>
                    {
                        foreach (var (tr, before) in batchSnapshots)
                            await SaveTrackDetailsAsync(tr, before, pushUndo: false);
                        RefreshVisibleTracks();
                        SaveLibraryCacheSnapshot();
                        ShowHudPill($"Undone: Auto-Tag ({batchSnapshots.Count} tracks)");
                    });
                }

                RefreshVisibleTracks();
                ShowHudPill($"Applied album tags & cover to {batchSnapshots.Count} tracks");
                break;
            }
        }
        SaveLibraryCacheSnapshot();
    }

    private async Task ShowAboutDialogAsync()
    {
        var dlg = new AboutDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        dlg.SetTint(_lastCoverTint.HasValue && TintScale > 0 ? PlaybarTintStop.Color : null);
        if (RootGrid.ActualWidth >= 860) dlg.UseWideLayout();
        await dlg.ShowAsync();
        if (dlg.OpenShortcutsRequested)
            await ShowShortcutsHelpAsync();
    }

    private async Task ShowShortcutsHelpAsync()
    {
        (string Group, (string Key, string Desc)[] Items)[] groups =
        {
            ("Playback", new[]
            {
                ("Space", "Play / Pause"),
                ("Enter", "Play selected song or queue item"),
                ("Left / Right", "Seek 5s (Ctrl+Left/Right in Tile View)")
            }),
            ("Navigation & search", new[]
            {
                ("Ctrl+F", "Focus search box"),
                ("Ctrl+L", "Locate currently playing track"),
                ("Home / End", "Jump to start / end of track list"),
                ("A–Z / 0–9", "Type-to-jump in current track list"),
                ("Ctrl+O", "Open music folder")
            }),
            ("Library & editing", new[]
            {
                ("F2", "Edit Song Properties & Lyrics (or Batch Properties)"),
                ("Ctrl+Z", "Undo last tag, rating, rename, or playlist deletion"),
                ("Delete", "Remove from playlist or delete to Recycle Bin"),
                ("F5", "Rescan current music folder")
            }),
            ("Views & help", new[]
            {
                ("Ctrl+B", "Toggle Playlists, Queue & Inspector sidebar"),
                ("F11 / Esc", "Toggle / Exit Focus Visualizer Stage"),
                ("Ctrl+M", "Toggle Mini Player"),
                ("F1", "Show keyboard shortcuts")
            })
        };

        var stack = new StackPanel();
        for (int g = 0; g < groups.Length; g++)
        {
            var (groupTitle, items) = groups[g];
            stack.Children.Add(SettingsCard.Section(groupTitle, first: g == 0));
            var rows = new List<FrameworkElement>(items.Length);
            foreach (var (key, desc) in items)
            {
                var row = new Grid { ColumnSpacing = 12, MinHeight = 36, Padding = new Thickness(14, 6, 14, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var label = new TextBlock
                {
                    Text = desc,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap
                };
                var badge = new Border
                {
                    Padding = new Thickness(8, 3, 8, 3),
                    CornerRadius = new CornerRadius(4),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(Color.FromArgb(26, 128, 128, 128)),
                    Child = new TextBlock { Text = key, FontSize = 11.5, FontWeight = FontWeights.SemiBold }
                };
                Grid.SetColumn(badge, 1);
                row.Children.Add(label);
                row.Children.Add(badge);
                rows.Add(row);
            }
            stack.Children.Add(SettingsCard.Card(rows.ToArray()));
        }

        var dlg = new ContentDialog
        {
            Title = "Keyboard shortcuts",
            Content = new ScrollViewer { Content = stack, MaxHeight = 480, Padding = new Thickness(0, 0, 12, 0) },
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        dlg.Resources["ContentDialogMaxWidth"] = 520.0;
        await dlg.ShowAsync();
    }

    private async Task OpenCustomSmartMixDialogAsync()
    {
        if (_allTracks.Count == 0)
        {
            ShowHudPill("Open a music folder first");
            return;
        }

        var nameBox = new TextBox { Header = "Mix / Playlist name", Text = $"Smart Mix {_playlists.Count + 1}" };

        var countBox = new ComboBox { Header = "Size", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (int n in new[] { 15, 25, 30, 50, 100 })
            countBox.Items.Add(new ComboBoxItem { Content = $"{n} tracks", Tag = n });
        countBox.SelectedIndex = 2;

        var ratingBox = new ComboBox { Header = "Rating", HorizontalAlignment = HorizontalAlignment.Stretch };
        ratingBox.Items.Add(new ComboBoxItem { Content = "Any rating", Tag = "any" });
        ratingBox.Items.Add(new ComboBoxItem { Content = "3.0★ or higher", Tag = "3.0" });
        ratingBox.Items.Add(new ComboBoxItem { Content = "3.5★ or higher", Tag = "3.5" });
        ratingBox.Items.Add(new ComboBoxItem { Content = "4.0★ or higher", Tag = "4.0" });
        ratingBox.Items.Add(new ComboBoxItem { Content = "4.5★ or higher", Tag = "4.5" });
        ratingBox.Items.Add(new ComboBoxItem { Content = "5.0★ only", Tag = "5.0" });
        ratingBox.Items.Add(new ComboBoxItem { Content = "Unrated only", Tag = "unrated" });
        ratingBox.SelectedIndex = 0;

        var genreBox = new ComboBox { Header = "Genre", HorizontalAlignment = HorizontalAlignment.Stretch };
        genreBox.Items.Add(new ComboBoxItem { Content = "All genres", Tag = string.Empty });
        foreach (string g in _allTracks
            .SelectMany(t => (t.Genre ?? string.Empty).Split(new[] { ';', ',', '/' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .Take(40))
        {
            genreBox.Items.Add(new ComboBoxItem { Content = g, Tag = g });
        }
        genreBox.SelectedIndex = 0;

        var historyBox = new ComboBox { Header = "Play history", HorizontalAlignment = HorizontalAlignment.Stretch };
        historyBox.Items.Add(new ComboBoxItem { Content = "Any history", Tag = SmartPlayHistoryFilter.Any });
        historyBox.Items.Add(new ComboBoxItem { Content = "Never played (0 plays)", Tag = SmartPlayHistoryFilter.Unplayed });
        historyBox.Items.Add(new ComboBoxItem { Content = "Not heard in 14+ days", Tag = SmartPlayHistoryFilter.NotPlayedRecently });
        historyBox.Items.Add(new ComboBoxItem { Content = "Least played", Tag = SmartPlayHistoryFilter.LeastPlayed });
        historyBox.Items.Add(new ComboBoxItem { Content = "Most played", Tag = SmartPlayHistoryFilter.MostPlayed });
        historyBox.SelectedIndex = 0;

        var eraBox = new ComboBox { Header = "Era / Decade", HorizontalAlignment = HorizontalAlignment.Stretch };
        eraBox.Items.Add(new ComboBoxItem { Content = "Any year", Tag = "any" });
        eraBox.Items.Add(new ComboBoxItem { Content = "2020s", Tag = "2020s" });
        eraBox.Items.Add(new ComboBoxItem { Content = "2010s", Tag = "2010s" });
        eraBox.Items.Add(new ComboBoxItem { Content = "2000s", Tag = "2000s" });
        eraBox.Items.Add(new ComboBoxItem { Content = "1990s", Tag = "1990s" });
        eraBox.Items.Add(new ComboBoxItem { Content = "Before 1990", Tag = "classic" });
        eraBox.SelectedIndex = 0;

        var orderBox = new ComboBox { Header = "Mix style", HorizontalAlignment = HorizontalAlignment.Stretch };
        orderBox.Items.Add(new ComboBoxItem { Content = "Balanced mix (favours gems)", Tag = SmartMixOrder.BalancedMix });
        orderBox.Items.Add(new ComboBoxItem { Content = "Pure random", Tag = SmartMixOrder.Random });
        orderBox.Items.Add(new ComboBoxItem { Content = "Highest rated first", Tag = SmartMixOrder.HighestRated });
        orderBox.Items.Add(new ComboBoxItem { Content = "Most played first", Tag = SmartMixOrder.MostPlayed });
        orderBox.Items.Add(new ComboBoxItem { Content = "Newest added first", Tag = SmartMixOrder.NewestAdded });
        orderBox.SelectedIndex = 0;

        var previewTracks = new List<TrackItem>();
        var previewList = new ListBox { MaxHeight = 220, SelectionMode = SelectionMode.Extended };
        var summaryText = new TextBlock { FontSize = 12, Opacity = 0.72, VerticalAlignment = VerticalAlignment.Center };

        SmartMixRule ReadRule()
        {
            string rTag = (ratingBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "any";
            bool unrated = rTag == "unrated";
            double? minRating = !unrated && double.TryParse(rTag, NumberStyles.Float, CultureInfo.InvariantCulture, out double rv) ? rv : null;

            string era = (eraBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "any";
            (int? minY, int? maxY) = era switch
            {
                "2020s" => (2020, (int?)2029),
                "2010s" => (2010, (int?)2019),
                "2000s" => (2000, (int?)2009),
                "1990s" => (1990, (int?)1999),
                "classic" => (1, (int?)1989),
                _ => ((int?)null, (int?)null)
            };

            return new SmartMixRule
            {
                Name = string.IsNullOrWhiteSpace(nameBox.Text) ? "Smart Mix" : nameBox.Text.Trim(),
                MaxTracks = (countBox.SelectedItem as ComboBoxItem)?.Tag is int c ? c : 30,
                MinRating = minRating,
                UnratedOnly = unrated,
                GenreContains = (genreBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(),
                MinYear = minY,
                MaxYear = maxY,
                History = (historyBox.SelectedItem as ComboBoxItem)?.Tag is SmartPlayHistoryFilter h ? h : SmartPlayHistoryFilter.Any,
                Order = (orderBox.SelectedItem as ComboBoxItem)?.Tag is SmartMixOrder o ? o : SmartMixOrder.BalancedMix,
                StaleDays = 14
            };
        }

        void RenderPreview()
        {
            previewList.Items.Clear();
            foreach (var t in previewTracks)
            {
                string meta = string.IsNullOrWhiteSpace(t.Artist) ? t.DurationText : $"{t.Artist} · {t.DurationText}";
                previewList.Items.Add($"{t.DisplayTitle}  —  {meta}");
            }
            summaryText.Text = previewTracks.Count == 0
                ? "No tracks match — relax a rule"
                : $"{previewTracks.Count} tracks ready · Select rows to drop";
        }

        void RebuildMix()
        {
            previewTracks = SmartPlaylistGenerator.Generate(_allTracks, ReadRule());
            RenderPreview();
        }

        countBox.SelectionChanged += (_, _) => RebuildMix();
        ratingBox.SelectionChanged += (_, _) => RebuildMix();
        genreBox.SelectionChanged += (_, _) => RebuildMix();
        historyBox.SelectionChanged += (_, _) => RebuildMix();
        eraBox.SelectionChanged += (_, _) => RebuildMix();
        orderBox.SelectionChanged += (_, _) => RebuildMix();

        var rerollBtn = new Button { Content = "Shuffle again" };
        rerollBtn.Click += (_, _) => RebuildMix();
        var removeBtn = new Button { Content = "Drop selected", IsEnabled = false };
        previewList.SelectionChanged += (_, _) => removeBtn.IsEnabled = previewList.SelectedItems.Count > 0;
        removeBtn.Click += (_, _) =>
        {
            var dropIndices = previewList.SelectedItems
                .Select(item => previewList.Items.IndexOf(item))
                .Where(idx => idx >= 0 && idx < previewTracks.Count)
                .OrderByDescending(idx => idx)
                .ToList();
            foreach (int idx in dropIndices)
                previewTracks.RemoveAt(idx);
            RenderPreview();
        };

        RebuildMix();

        var row1 = new Grid { ColumnSpacing = 8 };
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        Grid.SetColumn(nameBox, 0); Grid.SetColumn(countBox, 1);
        row1.Children.Add(nameBox); row1.Children.Add(countBox);

        var row2 = new Grid { ColumnSpacing = 8 };
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(ratingBox, 0); Grid.SetColumn(genreBox, 1); Grid.SetColumn(eraBox, 2);
        row2.Children.Add(ratingBox); row2.Children.Add(genreBox); row2.Children.Add(eraBox);

        var row3 = new Grid { ColumnSpacing = 8 };
        row3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(historyBox, 0); Grid.SetColumn(orderBox, 1);
        row3.Children.Add(historyBox); row3.Children.Add(orderBox);

        var bar = new Grid { ColumnSpacing = 8 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(summaryText, 0); Grid.SetColumn(removeBtn, 1); Grid.SetColumn(rerollBtn, 2);
        bar.Children.Add(summaryText); bar.Children.Add(removeBtn); bar.Children.Add(rerollBtn);

        var panel = new StackPanel { Spacing = 10, Width = 580 };
        panel.Children.Add(row1);
        panel.Children.Add(row2);
        panel.Children.Add(row3);
        panel.Children.Add(bar);
        panel.Children.Add(previewList);

        var dlg = new ContentDialog
        {
            Title = "Custom Smart Mix",
            Content = panel,
            PrimaryButtonText = "Play in Queue",
            SecondaryButtonText = "Save Playlist",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        dlg.Resources["ContentDialogMaxWidth"] = 660.0;
        DialogFooter.MainButtonOnRight(dlg);

        var result = await dlg.ShowAsync();
        if (previewTracks.Count == 0 || result == ContentDialogResult.None) return;

        string mixName = string.IsNullOrWhiteSpace(nameBox.Text) ? "Smart Mix" : nameBox.Text.Trim();
        if (result == ContentDialogResult.Primary)
        {
            LoadSmartMixIntoQueue(mixName, previewTracks, autoPlay: true);
        }
        else if (result == ContentDialogResult.Secondary)
        {
            var pl = new SavedPlaylist { Name = mixName };
            foreach (string p in previewTracks.Select(t => t.Path).Distinct(StringComparer.OrdinalIgnoreCase))
                pl.TrackPaths.Add(p);
            _playlists.Add(pl);
            _settings.Playlists.Add(pl);
            _settings.Save();
            _editingPlaylist = pl;
            SyncRightPanelList();
            OpenRightPanel();
            ShowHudPill($"Saved \"{pl.Name}\" ({pl.TrackCount} tracks)");
        }
    }

    private sealed class BrowseRowEntry
    {
        public string Title { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
        public string Badge { get; init; } = string.Empty;
        public string Initial { get; init; } = "♪";
        public Brush Placeholder { get; init; } = new SolidColorBrush(Colors.DimGray);
        public string? CoverTrackPath { get; init; }
        public ImageSource? CachedImage { get; set; }
        public bool ArtRequested { get; set; }
        public object? Payload { get; init; }
    }

    private ListView CreateVirtualizedBrowseListView()
    {
        var lv = new ListView
        {
            Height = 430,
            SelectionMode = ListViewSelectionMode.Single,
            ShowsScrollingPlaceholders = false,
            ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
                "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
                "<Grid Height=\"52\" ColumnSpacing=\"12\" Padding=\"2,4\">" +
                "<Grid.ColumnDefinitions>" +
                "<ColumnDefinition Width=\"Auto\"/>" +
                "<ColumnDefinition Width=\"*\"/>" +
                "<ColumnDefinition Width=\"Auto\"/>" +
                "</Grid.ColumnDefinitions>" +
                "<Border Grid.Column=\"0\" Width=\"42\" Height=\"42\" CornerRadius=\"6\" BorderBrush=\"#22FFFFFF\" BorderThickness=\"1\" VerticalAlignment=\"Center\">" +
                "<Grid>" +
                "<TextBlock FontSize=\"17\" FontWeight=\"SemiBold\" Foreground=\"#CCFFFFFF\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\"/>" +
                "<Image Stretch=\"UniformToFill\"/>" +
                "</Grid>" +
                "</Border>" +
                "<StackPanel Grid.Column=\"1\" VerticalAlignment=\"Center\" Spacing=\"1\">" +
                "<TextBlock FontSize=\"13\" FontWeight=\"SemiBold\" TextTrimming=\"CharacterEllipsis\"/>" +
                "<TextBlock FontSize=\"11.5\" Opacity=\"0.72\" TextTrimming=\"CharacterEllipsis\"/>" +
                "</StackPanel>" +
                "<TextBlock Grid.Column=\"2\" FontSize=\"11.5\" FontWeight=\"SemiBold\" Foreground=\"#FFC83B\" VerticalAlignment=\"Center\" Margin=\"6,0,4,0\"/>" +
                "</Grid>" +
                "</DataTemplate>")
        };

        lv.ContainerContentChanging += async (_, args) =>
        {
            if (args.ItemContainer?.ContentTemplateRoot is not Grid root) return;
            var row = ReadBrowseRowVisual(root);
            var artBox = row.ArtBox;
            var artInit = row.ArtInitial;
            var artImg = row.ArtImg;
            var rowTitle = row.Title;
            var rowSub = row.Subtitle;
            var rowBadge = row.Badge;

            if (args.InRecycleQueue || args.Item is not BrowseRowEntry entry)
            {
                if (artImg != null) artImg.Source = null;
                return;
            }

            if (artBox != null) artBox.Background = entry.Placeholder;
            if (artInit != null) artInit.Text = entry.Initial;
            if (rowTitle != null) rowTitle.Text = entry.Title;
            if (rowSub != null) rowSub.Text = entry.Subtitle;
            if (rowBadge != null)
            {
                rowBadge.Text = entry.Badge;
                rowBadge.Visibility = string.IsNullOrEmpty(entry.Badge) ? Visibility.Collapsed : Visibility.Visible;
            }

            if (entry.CachedImage == null && !string.IsNullOrEmpty(entry.CoverTrackPath) &&
                _artThumbCache.TryGetValue(entry.CoverTrackPath, out var cached))
            {
                entry.CachedImage = cached;
            }

            if (artImg != null)
            {
                artImg.Source = entry.CachedImage;
                artImg.Visibility = entry.CachedImage != null ? Visibility.Visible : Visibility.Collapsed;
            }

            if (entry.CachedImage != null || entry.ArtRequested || string.IsNullOrEmpty(entry.CoverTrackPath))
                return;

            entry.ArtRequested = true;
            await Task.Delay(60);
            if (!ReferenceEquals(args.ItemContainer?.Content, entry))
            {
                entry.ArtRequested = false;
                return;
            }

            var loaded = await LoadThumbnailForPathAsync(entry.CoverTrackPath);
            entry.CachedImage = loaded;
            if (ReferenceEquals(args.ItemContainer?.Content, entry) && artImg != null)
            {
                artImg.Source = loaded;
                artImg.Visibility = loaded != null ? Visibility.Visible : Visibility.Collapsed;
            }
        };

        return lv;
    }

    private readonly record struct BrowseRowVisual(Border? ArtBox, TextBlock? ArtInitial, Image? ArtImg, TextBlock? Title, TextBlock? Subtitle, TextBlock? Badge);

    // The row template is loaded from a string. x:Name is not used: XamlReader
    // rejects an undeclared x: prefix, and that exception closed the app from Browse Albums.
    private static BrowseRowVisual ReadBrowseRowVisual(Grid root)
    {
        var artBox = root.Children.Count > 0 ? root.Children[0] as Border : null;
        var inner = artBox?.Child as Grid;
        var artInit = inner != null && inner.Children.Count > 0 ? inner.Children[0] as TextBlock : null;
        var artImg = inner != null && inner.Children.Count > 1 ? inner.Children[1] as Image : null;
        var textCol = root.Children.Count > 1 ? root.Children[1] as StackPanel : null;
        var title = textCol != null && textCol.Children.Count > 0 ? textCol.Children[0] as TextBlock : null;
        var sub = textCol != null && textCol.Children.Count > 1 ? textCol.Children[1] as TextBlock : null;
        var badge = root.Children.Count > 2 ? root.Children[2] as TextBlock : null;
        return new BrowseRowVisual(artBox, artInit, artImg, title, sub, badge);
    }

    private async Task OpenBrowseAlbumsDialogAsync()
    {
        if (_allTracks.Count == 0)
        {
            ShowHudPill("Open a music folder first");
            return;
        }

        var cards = _allTracks
            .Where(t => !string.IsNullOrWhiteSpace(t.Album))
            .GroupBy(t => t.Album.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var ordered = g.OrderBy(t => t.DiscNumber > 0 ? t.DiscNumber : int.MaxValue)
                               .ThenBy(t => t.TrackNumber > 0 ? t.TrackNumber : int.MaxValue)
                               .ThenBy(t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase)
                               .ToList();
                var artists = ordered.Select(t => t.Artist.Trim()).Where(a => !string.IsNullOrEmpty(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string artistLabel = !string.IsNullOrWhiteSpace(ordered[0].AlbumArtist)
                    ? ordered[0].AlbumArtist.Trim()
                    : (artists.Count == 1 ? artists[0] : (artists.Count > 1 ? "Various Artists" : "Unknown Artist"));
                var rated = ordered.Where(t => t.Rating is > 0).Select(t => t.Rating!.Value).ToList();
                var card = new AlbumCardItem
                {
                    Key = g.Key,
                    AlbumName = g.Key,
                    Artist = artistLabel,
                    Year = ordered.Max(t => t.Year),
                    TrackCount = ordered.Count,
                    AverageRating = rated.Count > 0 ? rated.Average() : null,
                    TotalDuration = TimeSpan.FromTicks(ordered.Sum(t => t.Duration.Ticks)),
                    CoverTrackPath = ordered.FirstOrDefault(t => t.HasEmbeddedArt && !t.IsCloudOnly)?.Path ?? ordered[0].Path
                };
                card.Tracks.AddRange(ordered);
                return card;
            })
            .OrderBy(c => c.DisplayAlbum, StringComparer.OrdinalIgnoreCase)
            .Select(c => new BrowseRowEntry
            {
                Title = c.DisplayAlbum,
                Subtitle = c.BrowseSubtitleText,
                Badge = c.RatingBadgeText,
                Initial = c.ArtInitial,
                Placeholder = PlaceholderBrush(c.Artist, c.AlbumName, c.DisplayAlbum),
                CoverTrackPath = c.CoverTrackPath,
                Payload = c
            })
            .ToList();

        var searchBox = new TextBox { PlaceholderText = $"Filter {cards.Count:N0} albums by title, artist, or year..." };
        var countLabel = new TextBlock { FontSize = 11.5, Opacity = 0.65, Margin = new Thickness(2, -2, 0, 0) };
        var list = CreateVirtualizedBrowseListView();
        var visibleEntries = new System.Collections.ObjectModel.ObservableCollection<BrowseRowEntry>(cards);
        list.ItemsSource = visibleEntries;
        countLabel.Text = $"{cards.Count:N0} albums";
        if (visibleEntries.Count > 0) list.SelectedIndex = 0;

        void Populate(string q)
        {
            visibleEntries.Clear();
            IEnumerable<BrowseRowEntry> view = cards;
            if (!string.IsNullOrWhiteSpace(q))
            {
                var tokens = q.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                view = view.Where(e => tokens.All(tok =>
                    e.Title.Contains(tok, StringComparison.OrdinalIgnoreCase) ||
                    e.Subtitle.Contains(tok, StringComparison.OrdinalIgnoreCase)));
            }
            foreach (var e in view) visibleEntries.Add(e);
            countLabel.Text = visibleEntries.Count == cards.Count
                ? $"{cards.Count:N0} albums"
                : $"{visibleEntries.Count:N0} of {cards.Count:N0} albums";
            if (visibleEntries.Count > 0) list.SelectedIndex = 0;
        }

        searchBox.TextChanged += (_, _) => Populate(searchBox.Text);

        var panel = new StackPanel { Spacing = 8, Width = 560 };
        panel.Children.Add(searchBox);
        panel.Children.Add(countLabel);
        panel.Children.Add(list);

        var dlg = new ContentDialog
        {
            Title = "Browse by Album",
            Content = panel,
            PrimaryButtonText = "Show album",
            SecondaryButtonText = "Play album",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = list.SelectedItem != null,
            IsSecondaryButtonEnabled = list.SelectedItem != null,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };

        searchBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Down && visibleEntries.Count > 0)
            {
                list.Focus(FocusState.Programmatic);
                if (list.SelectedIndex < 0) list.SelectedIndex = 0;
                e.Handled = true;
            }
        };
        dlg.Opened += (_, _) => searchBox.Focus(FocusState.Programmatic);

        list.SelectionChanged += (_, _) =>
        {
            bool hasSel = list.SelectedItem != null;
            dlg.IsPrimaryButtonEnabled = hasSel;
            dlg.IsSecondaryButtonEnabled = hasSel;
        };
        list.DoubleTapped += (_, _) =>
        {
            if ((list.SelectedItem as BrowseRowEntry)?.Payload is AlbumCardItem album)
            {
                dlg.Hide();
                if (!string.IsNullOrEmpty(album.Key))
                    ApplyAlbumScope(album.Key);
            }
        };
        dlg.Resources["ContentDialogMaxWidth"] = 640.0;
        DialogFooter.MainButtonOnRight(dlg);

        var res = await dlg.ShowAsync();
        if ((list.SelectedItem as BrowseRowEntry)?.Payload is not AlbumCardItem chosen) return;

        if (res == ContentDialogResult.Primary)
        {
            if (!string.IsNullOrEmpty(chosen.Key))
                ApplyAlbumScope(chosen.Key);
        }
        else if (res == ContentDialogResult.Secondary && chosen.Tracks.Count > 0)
        {
            PlayFromList(chosen.Tracks, chosen.Tracks[0]);
            ShowHudPill($"Playing {chosen.DisplayAlbum} ({chosen.TrackCount} tracks)");
        }
    }

    private async Task OpenBrowseArtistsDialogAsync()
    {
        if (_allTracks.Count == 0)
        {
            ShowHudPill("Open a music folder first");
            return;
        }

        var groups = _allTracks
            .Where(t => !string.IsNullOrWhiteSpace(t.Artist))
            .GroupBy(t => t.Artist.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var ordered = g.OrderBy(t => t.Album, StringComparer.OrdinalIgnoreCase)
                               .ThenBy(t => t.DiscNumber > 0 ? t.DiscNumber : int.MaxValue)
                               .ThenBy(t => t.TrackNumber > 0 ? t.TrackNumber : int.MaxValue)
                               .ToList();
                int albumCount = ordered.Select(t => t.Album.Trim()).Where(a => !string.IsNullOrEmpty(a)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                var totalDur = TimeSpan.FromTicks(ordered.Sum(t => t.Duration.Ticks));
                string durText = totalDur.TotalHours >= 1
                    ? $"{(int)totalDur.TotalHours}h {totalDur.Minutes}m"
                    : totalDur.TotalMinutes >= 1 ? $"{(int)Math.Round(totalDur.TotalMinutes)}m" : string.Empty;
                string albumPart = albumCount > 0 ? $"{albumCount} {(albumCount == 1 ? "album" : "albums")} · " : string.Empty;
                string durPart = string.IsNullOrEmpty(durText) ? string.Empty : $" · {durText}";
                var artTrack = ordered.FirstOrDefault(t => t.HasEmbeddedArt && !t.IsCloudOnly) ?? ordered[0];
                return new
                {
                    Artist = g.Key,
                    TrackCount = ordered.Count,
                    Tracks = ordered,
                    Entry = new BrowseRowEntry
                    {
                        Title = g.Key,
                        Subtitle = $"{albumPart}{ordered.Count} {(ordered.Count == 1 ? "track" : "tracks")}{durPart}",
                        Badge = string.Empty,
                        Initial = artTrack.ArtInitial,
                        Placeholder = PlaceholderBrush(g.Key, string.Empty, g.Key),
                        CoverTrackPath = artTrack.HasEmbeddedArt && !artTrack.IsCloudOnly ? artTrack.Path : null,
                        Payload = g.Key
                    }
                };
            })
            .OrderBy(a => a.Artist, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var allEntries = groups.Select(g => g.Entry).ToList();
        var searchBox = new TextBox { PlaceholderText = $"Filter {allEntries.Count:N0} artists..." };
        var countLabel = new TextBlock { FontSize = 11.5, Opacity = 0.65, Margin = new Thickness(2, -2, 0, 0) };
        var list = CreateVirtualizedBrowseListView();
        var visibleEntries = new System.Collections.ObjectModel.ObservableCollection<BrowseRowEntry>(allEntries);
        list.ItemsSource = visibleEntries;
        countLabel.Text = $"{allEntries.Count:N0} artists";
        if (visibleEntries.Count > 0) list.SelectedIndex = 0;

        void Populate(string q)
        {
            visibleEntries.Clear();
            IEnumerable<BrowseRowEntry> view = allEntries;
            if (!string.IsNullOrWhiteSpace(q))
            {
                var tokens = q.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                view = view.Where(e => tokens.All(tok => e.Title.Contains(tok, StringComparison.OrdinalIgnoreCase)));
            }
            foreach (var e in view) visibleEntries.Add(e);
            countLabel.Text = visibleEntries.Count == allEntries.Count
                ? $"{allEntries.Count:N0} artists"
                : $"{visibleEntries.Count:N0} of {allEntries.Count:N0} artists";
            if (visibleEntries.Count > 0) list.SelectedIndex = 0;
        }

        searchBox.TextChanged += (_, _) => Populate(searchBox.Text);

        var panel = new StackPanel { Spacing = 8, Width = 540 };
        panel.Children.Add(searchBox);
        panel.Children.Add(countLabel);
        panel.Children.Add(list);

        var dlg = new ContentDialog
        {
            Title = "Browse by Artist",
            Content = panel,
            PrimaryButtonText = "Show artist",
            SecondaryButtonText = "Play all",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = list.SelectedItem != null,
            IsSecondaryButtonEnabled = list.SelectedItem != null,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };

        searchBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Down && visibleEntries.Count > 0)
            {
                list.Focus(FocusState.Programmatic);
                if (list.SelectedIndex < 0) list.SelectedIndex = 0;
                e.Handled = true;
            }
        };
        dlg.Opened += (_, _) => searchBox.Focus(FocusState.Programmatic);

        list.SelectionChanged += (_, _) =>
        {
            bool hasSel = list.SelectedItem != null;
            dlg.IsPrimaryButtonEnabled = hasSel;
            dlg.IsSecondaryButtonEnabled = hasSel;
        };
        list.DoubleTapped += (_, _) =>
        {
            if ((list.SelectedItem as BrowseRowEntry)?.Payload is string artist)
            {
                dlg.Hide();
                ApplyArtistScope(artist);
            }
        };
        dlg.Resources["ContentDialogMaxWidth"] = 620.0;
        DialogFooter.MainButtonOnRight(dlg);

        var res = await dlg.ShowAsync();
        if ((list.SelectedItem as BrowseRowEntry)?.Payload is not string selectedArtist) return;

        if (res == ContentDialogResult.Primary)
        {
            ApplyArtistScope(selectedArtist);
        }
        else if (res == ContentDialogResult.Secondary)
        {
            var match = groups.FirstOrDefault(g => string.Equals(g.Artist, selectedArtist, StringComparison.OrdinalIgnoreCase));
            if (match != null && match.Tracks.Count > 0)
            {
                PlayFromList(match.Tracks, match.Tracks[0]);
                ShowHudPill($"Playing {match.Artist} ({match.TrackCount} tracks)");
            }
        }
    }

    private async Task OpenEqualizerDialogAsync(ComboBox settingsPresetCombo)
    {
        if (_settings.EqualizerGains.Length < 10)
            _settings.EqualizerGains = new double[10];

        var gains = (double[])_settings.EqualizerGains.Clone();
        var sliders = new Slider[10];
        var valLabels = new TextBlock[10];
        bool syncing = false;

        var bandGrid = new Grid { ColumnSpacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 10; i++)
            bandGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

        void SyncPresetComboToSettings(string presetTag)
        {
            for (int i = 0; i < settingsPresetCombo.Items.Count; i++)
            {
                if ((settingsPresetCombo.Items[i] as ComboBoxItem)?.Tag?.ToString() == presetTag)
                {
                    settingsPresetCombo.SelectedIndex = i;
                    break;
                }
            }
        }

        string FormatGain(double db) => db >= 0.05 ? $"+{db:0.#}" : db <= -0.05 ? $"{db:0.#}" : "0";

        for (int i = 0; i < 10; i++)
        {
            int idx = i;
            var valText = new TextBlock
            {
                Text = FormatGain(gains[idx]),
                FontSize = 11,
                Opacity = 0.78,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var slider = new Slider
            {
                Orientation = Orientation.Vertical,
                Minimum = -12,
                Maximum = 12,
                StepFrequency = 0.5,
                SmallChange = 0.5,
                LargeChange = 2,
                Value = Math.Clamp(gains[idx], -12, 12),
                Height = 160,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var freqText = new TextBlock
            {
                Text = EqualizerSampleProvider.BandLabels[idx],
                FontSize = 11,
                Opacity = 0.72,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            slider.ValueChanged += (_, e) =>
            {
                if (syncing) return;
                double v = Math.Round(e.NewValue * 2.0) / 2.0;
                gains[idx] = v;
                valText.Text = FormatGain(v);
                _settings.EqualizerGains = (double[])gains.Clone();
                _settings.EqualizerPreset = "Custom";
                _settings.Save();
                _engine.SetEqualizerGains(_settings.EqualizerGains);
                SyncPresetComboToSettings("Custom");
            };

            sliders[idx] = slider;
            valLabels[idx] = valText;

            var col = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            col.Children.Add(valText);
            col.Children.Add(slider);
            col.Children.Add(freqText);
            Grid.SetColumn(col, idx);
            bandGrid.Children.Add(col);
        }

        var dlg = new ContentDialog
        {
            Title = "10-Band Equalizer (dB)",
            Content = bandGrid,
            PrimaryButtonText = "Done",
            SecondaryButtonText = "Reset to Flat",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        dlg.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            syncing = true;
            try
            {
                for (int i = 0; i < 10; i++)
                {
                    gains[i] = 0;
                    sliders[i].Value = 0;
                    valLabels[i].Text = "0";
                }
                _settings.EqualizerPreset = "Flat";
                _settings.EqualizerGains = new double[10];
                _settings.Save();
                _engine.SetEqualizerGains(_settings.EqualizerGains);
                SyncPresetComboToSettings("Flat");
            }
            finally { syncing = false; }
        };
        dlg.Resources["ContentDialogMaxWidth"] = 560.0;
        DialogFooter.MainButtonOnRight(dlg);
        await dlg.ShowAsync();
    }
}
