using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LC.Core.Models;
using LC.Core.Services;

namespace LC.Launcher;

public partial class MainWindow : Window
{
    private readonly LauncherViewModel _vm;
    private readonly LauncherConfig _config;
    private bool _closingAfterPlay;
    private bool _suppressSettingEvents;

    public MainWindow(LauncherViewModel viewModel, LauncherConfig config)
    {
        _vm = viewModel;
        _config = config;
        InitializeComponent();
        DataContext = _vm;

        Loaded += OnLoaded;
        Closing += OnClosing;
        _vm.PropertyChanged += OnViewModelPropertyChanged;

        BuildLabel.Text = "Build " + (typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "1.0.0") + " · .NET 10";
        BtnWebsite.Visibility = _config.WebsiteUrl is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        BtnDiscord.Visibility = _config.DiscordUrl is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        BtnHelp.Visibility = _config.SupportUrl is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        RegisterLink.Visibility = _vm.HasRegisterUrl ? Visibility.Visible : Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(_vm.Settings.LastAccount)) AccountBox.Text = _vm.Settings.LastAccount;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplySettingsToControls();
        UpdateActionState();
        await _vm.InitializeAsync();
        UpdateActionState();
    }

    private void ApplySettingsToControls()
    {
        _suppressSettingEvents = true;
        try
        {
            ResolutionCombo.Items.Clear();
            foreach (var (w, h) in GameSettings.CommonResolutions)
            {
                ResolutionCombo.Items.Add(new ComboBoxItem { Content = $"{w} x {h}", Tag = $"{w}x{h}" });
            }
            var current = $"{_vm.Settings.ResolutionWidth}x{_vm.Settings.ResolutionHeight}";
            var match = ResolutionCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current);
            if (match is not null) ResolutionCombo.SelectedItem = match;
            else
            {
                var custom = new ComboBoxItem { Content = _vm.Settings.ResolutionText, Tag = current };
                ResolutionCombo.Items.Add(custom);
                ResolutionCombo.SelectedItem = custom;
            }

            FullscreenToggle.IsChecked = _vm.Settings.Fullscreen;
            BorderlessToggle.IsChecked = _vm.Settings.WindowedBorderless;
            VSyncToggle.IsChecked = _vm.Settings.VSync;
            MasterSlider.Value = _vm.Settings.MasterVolume;
            MusicSlider.Value = _vm.Settings.MusicVolume;
            EffectsSlider.Value = _vm.Settings.EffectsVolume;
            ExtraArgsBox.Text = _vm.Settings.ExtraArguments ?? string.Empty;
            foreach (ComboBoxItem item in LanguageCombo.Items)
            {
                if ((string)item.Tag == _vm.Settings.Language) { LanguageCombo.SelectedItem = item; break; }
            }
            LanguageCombo.SelectedItem ??= LanguageCombo.Items[0];
        }
        finally
        {
            _suppressSettingEvents = false;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LauncherViewModel.ServerOnline) or nameof(LauncherViewModel.Maintenance) or nameof(LauncherViewModel.IsBusy) or nameof(LauncherViewModel.News))
        {
            Dispatcher.BeginInvoke(UpdateActionState);
        }
        if (e.PropertyName is nameof(LauncherViewModel.IsBusy))
        {
            UpdateCard.Visibility = _vm.IsBusy ? Visibility.Visible : Visibility.Collapsed;
        }
        if (e.PropertyName is nameof(LauncherViewModel.RecentHistory))
        {
            HistoryEmpty.Visibility = _vm.RecentHistory.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void UpdateActionState()
    {
        var online = _vm.ServerOnline && !_vm.Maintenance;
        var dotColor = _vm.Maintenance ? Color.FromRgb(210, 160, 60)
            : online ? Color.FromRgb(111, 191, 91)
            : Color.FromRgb(180, 70, 60);
        StatusDot.Fill = new SolidColorBrush(dotColor);
        ServerStatusText.Text = _vm.Maintenance ? "Server under maintenance" : online ? "Server online" : "Server offline";
        ServerStatusText.Foreground = new SolidColorBrush(dotColor);
        StatusDot.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = dotColor, BlurRadius = 12, ShadowDepth = 0 };

        var installed = _vm.IsUpToDate && _vm.Status is "Ready" or "Verification complete" or "Damaged files detected";
        BtnPlay.IsEnabled = _vm.CanPlay || (installed && !_vm.IsBusy);
        BtnPlay.Opacity = BtnPlay.IsEnabled ? 1 : 0.55;

        // The primary button label communicates the state of the world.
        var label = _vm.IsBusy ? "WORKING…" : !_vm.IsUpToDate && _vm.VersionText.StartsWith("not", StringComparison.OrdinalIgnoreCase) ? "INSTALL GAME" : "START GAME";
        if (BtnPlay.Content as string != label) BtnPlay.Content = label;

        BtnRepair.IsEnabled = !_vm.IsBusy;
        BtnVerify.IsEnabled = !_vm.IsBusy;
        FooterDot.Fill = new SolidColorBrush(online ? Color.FromRgb(111, 191, 91) : Color.FromRgb(138, 110, 50));
        UpdateCard.Visibility = _vm.IsBusy ? Visibility.Visible : Visibility.Collapsed;
    }

    // ── Window chrome ───────────────────────────────────────────────────────────────
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch (InvalidOperationException) { }
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        BtnMaximize.Glyph = WindowState == WindowState.Maximized ? LC.UI.ChromeGlyph.Restore : LC.UI.ChromeGlyph.Maximize;
        RootBorder.CornerRadius = WindowState == WindowState.Maximized ? new CornerRadius(0) : new CornerRadius(6);
    }

    private async void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy)
        {
            var answer = MessageBox.Show(this, "An update is running. Cancel it and close the launcher?", "LC Launcher",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
            _vm.CancelActivity();
        }
        await Task.CompletedTask;
        Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_vm.IsBusy && !_closingAfterPlay)
        {
            var answer = MessageBox.Show(this, "An update is still running. Closing now may leave the install incomplete.\n\nClose anyway?",
                "LC Launcher", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _vm.CancelActivity();
        }
    }

    // ── Nav ─────────────────────────────────────────────────────────────────────────
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PagePlay is null) return;
        var tag = (sender as FrameworkElement)?.Tag as string ?? "play";
        PagePlay.Visibility = tag == "play" ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;
        PageActivity.Visibility = tag == "activity" ? Visibility.Visible : Visibility.Collapsed;
        SectionLabel.Text = tag switch
        {
            "settings" => "GAME SETTINGS",
            "activity" => "ACTIVITY LOG",
            _ => "REALM"
        };
        if (tag == "activity")
        {
            HistoryEmpty.Visibility = _vm.RecentHistory.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ── Actions ─────────────────────────────────────────────────────────────────────
    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsUpToDate && _vm.VersionText.StartsWith("not", StringComparison.OrdinalIgnoreCase))
        {
            _ = _vm.RunUpdateAsync(repair: true);
            return;
        }

        if (!string.IsNullOrWhiteSpace(AccountBox.Text)) _vm.Settings.LastAccount = AccountBox.Text.Trim();
        var result = _vm.StartGame();
        ((FrameworkElement)sender).Opacity = 1;
        if (!result.Started)
        {
            FooterStatus.Text = result.Error ?? "The game could not be started.";
            FooterStatus.Foreground = new SolidColorBrush(Color.FromRgb(220, 140, 110));
            return;
        }

        // Minimise and then close shortly after, like the retail launcher.
        WindowState = WindowState.Minimized;
        _closingAfterPlay = true;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => { timer.Stop(); Close(); };
        timer.Start();
    }

    private void Repair_Click(object sender, RoutedEventArgs e)
    {
        _ = _vm.RunUpdateAsync(repair: true);
        _vm.AddActivity("Repair requested.");
    }

    private void Verify_Click(object sender, RoutedEventArgs e) => _ = _vm.VerifyOnlyAsync();

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _vm.CancelActivity();
        _vm.AddActivity("Cancellation requested.");
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        _vm.AddActivity("Refreshing server status…");
        await _vm.RefreshServerStatusAsync();
        await _vm.RefreshNewsQuietly();
        if (SenderIsButton(sender, out var button))
        {
            var rotate = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(500));
            var transform = new RotateTransform();
            button.RenderTransformOrigin = new Point(0.5, 0.5);
            button.RenderTransform = transform;
            transform.BeginAnimation(RotateTransform.AngleProperty, rotate);
        }
    }

    private static bool SenderIsButton(object sender, out LC.UI.ChromeButton button)
    {
        button = sender as LC.UI.ChromeButton ?? new LC.UI.ChromeButton();
        return sender is LC.UI.ChromeButton;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => _vm.OpenGameFolder();

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "data", "logs");
        Directory.CreateDirectory(dir);
        _vm.OpenExternal(dir);
    }

    private void Register_Click(object sender, MouseButtonEventArgs e) => _vm.OpenExternal(_config.RegisterUrl);
    private void Website_Click(object sender, RoutedEventArgs e) => _vm.OpenExternal(_config.WebsiteUrl);
    private void Discord_Click(object sender, RoutedEventArgs e) => _vm.OpenExternal(_config.DiscordUrl);
    private void Support_Click(object sender, RoutedEventArgs e) => _vm.OpenExternal(_config.SupportUrl);

    // ── Settings handlers ───────────────────────────────────────────────────────────
    private void Resolution_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingEvents || ResolutionCombo.SelectedItem is not ComboBoxItem item) return;
        var parts = ((string)item.Tag).Split('x');
        if (parts.Length == 2 && int.TryParse(parts[0], out var w) && int.TryParse(parts[1], out var h))
        {
            _vm.Settings.ResolutionWidth = w;
            _vm.Settings.ResolutionHeight = h;
            _vm.Settings.Clamp();
        }
    }

    private void Fullscreen_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingEvents) return;
        _vm.Settings.Fullscreen = FullscreenToggle.IsChecked == true;
    }

    private void Borderless_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingEvents) return;
        _vm.Settings.WindowedBorderless = BorderlessToggle.IsChecked == true;
    }

    private void VSync_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingEvents) return;
        _vm.Settings.VSync = VSyncToggle.IsChecked == true;
    }

    private void Volume_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingEvents) return;
        _vm.Settings.MasterVolume = (int)MasterSlider.Value;
        _vm.Settings.MusicVolume = (int)MusicSlider.Value;
        _vm.Settings.EffectsVolume = (int)EffectsSlider.Value;
    }

    private void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingEvents || LanguageCombo.SelectedItem is not ComboBoxItem item) return;
        _vm.Settings.Language = (string)item.Tag;
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        _vm.Settings.ExtraArguments = ExtraArgsBox.Text;
        _vm.SaveSettings();
        var anim = new DoubleAnimation(1, 0.4, TimeSpan.FromMilliseconds(140)) { AutoReverse = true };
        if (sender is FrameworkElement fe) fe.BeginAnimation(OpacityProperty, anim);
    }

    private void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        _vm.Settings = _config.DefaultSettings.Clone();
        ApplySettingsToControls();
        _vm.SaveSettings();
    }
}
