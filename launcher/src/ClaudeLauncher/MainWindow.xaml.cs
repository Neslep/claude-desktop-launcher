using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ClaudeLauncher.Core;
using ClaudeLauncher.Core.Logging;
using ClaudeLauncher.Core.Processes;
using ClaudeLauncher.Core.Profiles;
using ClaudeLauncher.Core.Settings;
using ClaudeLauncher.Core.Sync;
using ClaudeLauncher.Core.Usage;
using ClaudeLauncher.Tray;
using ClaudeLauncher.Dialogs;

namespace ClaudeLauncher;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private static readonly HttpClient Http = new();
    private static readonly TimeSpan UsageInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RunScanInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PreviewMinAge = TimeSpan.FromMinutes(1);
    private const int ASFW_ANY = -1;

    private readonly string _settingsPath = Path.Combine(Paths.LauncherDataDir, "settings.json");
    private readonly string _profilesPath = Path.Combine(Paths.LauncherDataDir, "profiles.json");
    private readonly UsageService _usage;
    private readonly SyncRunner _runner = new();
    private readonly DispatcherTimer _runTimer;
    private readonly DispatcherTimer _usageTimer;
    private WindowSettings _settings;

    private bool _exiting;
    private bool _scanBusy;
    private bool _anyRunning;
    private DateTime _lastUsageRefresh = DateTime.MinValue;
    private DateTime _lastPreview = DateTime.MinValue;
    private CancellationTokenSource? _previewCts;
    private SyncDialog? _syncDialog;
    private bool _trayHintShown;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;

        _usage = new UsageService(new UsageClient(Http, UsageClient.DetectCliVersion(Paths.CliVersionsDir)));
        _settings = SettingsStore.Load(_settingsPath);
        _hideIdentity = _settings.HideIdentity;
        LoadProfiles();
        ApplyWindowSettings();

        _runTimer = new DispatcherTimer { Interval = RunScanInterval };
        // Cheap running-state poll: only while the window is shown and not minimized.
        _runTimer.Tick += (_, _) => { if (IsVisible && WindowState != WindowState.Minimized) _ = ScanRunningAsync(); };
        _usageTimer = new DispatcherTimer { Interval = UsageInterval };
        _usageTimer.Tick += (_, _) => { if (IsVisible && WindowState != WindowState.Minimized) _ = RefreshUsageAsync(); };

        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        IsVisibleChanged += OnVisibleChanged;
        Closing += OnClosing;
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewMouseWheel += OnPreviewMouseWheel;
    }

    public TrayIcon? Tray { get; set; }

    // ───────────────────────── bindable state ─────────────────────────

    public ObservableCollection<ProfileRow> Rows { get; } = new();
    public bool HasRows => Rows.Count > 0;

    private string _subText = "";
    public string SubText { get => _subText; private set => Set(ref _subText, value); }

    private bool _usageRefreshing;
    public bool UsageRefreshing
    {
        get => _usageRefreshing;
        private set { if (Set(ref _usageRefreshing, value)) Raise(nameof(CanRefresh)); }
    }
    public bool CanRefresh => !_usageRefreshing && Rows.Count > 0;

    private string? _noticeText;
    public string? NoticeText
    {
        get => _noticeText;
        private set { if (Set(ref _noticeText, value)) Raise(nameof(HasNotice)); }
    }
    public bool HasNotice => !string.IsNullOrEmpty(_noticeText);

    private bool _hideIdentity;
    public bool HideIdentity
    {
        get => _hideIdentity;
        private set { if (Set(ref _hideIdentity, value)) Raise(nameof(EyeTip)); }
    }
    public string EyeTip => _hideIdentity ? "Hiện email" : "Ẩn email";

    private string _syncTitle = "Đồng bộ phiên";
    public string SyncTitle { get => _syncTitle; private set => Set(ref _syncTitle, value); }

    private string _syncDetail = "";
    public string SyncDetail { get => _syncDetail; private set => Set(ref _syncDetail, value); }

    /// <summary>"ok" | "pending" | "error" | "" (unknown).</summary>
    private string _syncState = "";
    public string SyncState { get => _syncState; private set => Set(ref _syncState, value); }

    private bool _syncBusy;
    public bool SyncBusy { get => _syncBusy; private set => Set(ref _syncBusy, value); }

    private IReadOnlyList<string>? _syncOutput;
    private IReadOnlyList<string>? SyncOutput
    {
        get => _syncOutput;
        set { _syncOutput = value; Raise(nameof(HasSyncOutput)); }
    }
    public bool HasSyncOutput => _syncOutput is { Count: > 0 };

    // ───────────────────────── profiles ─────────────────────────

    private void LoadProfiles()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        List<ProfileConfig> list;
        try
        {
            list = ProfileStore.Load(_profilesPath);
            if (list.Count == 0)
            {
                // First run (no file) or an empty list: import the desktop shortcuts.
                list = ProfileImporter.ScanDesktop(desktop);
                if (list.Count > 0 || !File.Exists(_profilesPath)) ProfileStore.Save(_profilesPath, list);
            }
        }
        catch (JsonException ex)
        {
            Log.Write($"profiles.json unreadable: {ex.GetType().Name} at line {ex.LineNumber}");
            list = SafeScan(desktop);
            NoticeText = "profiles.json bị lỗi nên launcher đang dùng tạm các shortcut “Claude…” trên Desktop. " +
                         "Sửa file %LOCALAPPDATA%\\ClaudeLauncher\\profiles.json, hoặc xoá nó để tạo lại.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"profiles.json load/save failed: {ex.GetType().Name}");
            list = SafeScan(desktop);
            NoticeText = "Không đọc/ghi được profiles.json nên launcher đang dùng tạm các shortcut trên Desktop.";
        }

        Rows.Clear();
        foreach (var p in list)
        {
            var row = new ProfileRow(p) { HideIdentity = _hideIdentity };
            row.ShowCached(_usage.GetCached(p));
            Rows.Add(row);
        }
        Raise(nameof(HasRows), nameof(CanRefresh));
        SubText = $"{Rows.Count} tài khoản";
        Log.Write($"profiles loaded: {Rows.Count}");
    }

    private static List<ProfileConfig> SafeScan(string desktop)
    {
        try { return ProfileImporter.ScanDesktop(desktop); }
        catch (Exception ex) { Log.Write($"desktop scan failed: {ex.GetType().Name}"); return new(); }
    }

    private string NameOf(string launchDir) =>
        Rows.FirstOrDefault(r => GuardedQuitter.SameDir(r.Config.LaunchDir, launchDir))?.Name
        ?? Path.GetFileName(launchDir.TrimEnd('\\', '/'));

    // ───────────────────────── usage ─────────────────────────

    private async Task RefreshUsageAsync()
    {
        if (UsageRefreshing || Rows.Count == 0) return;
        UsageRefreshing = true;
        SubText = $"{Rows.Count} tài khoản · đang cập nhật hạn mức…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await Task.WhenAll(Rows.ToList().Select(r => RefreshOneAsync(r, cts.Token)));
        }
        finally
        {
            _lastUsageRefresh = DateTime.Now;
            SubText = $"{Rows.Count} tài khoản · hạn mức cập nhật lúc {_lastUsageRefresh:HH:mm}";
            UsageRefreshing = false;
        }
    }

    private async Task RefreshOneAsync(ProfileRow row, CancellationToken ct)
    {
        row.Refreshing = true;
        try
        {
            var u = await Task.Run(() => _usage.RefreshAsync(row.Config, ct), ct);
            row.Apply(u);
        }
        catch (OperationCanceledException) { Log.Write($"usage [{row.Name}]: timed out"); }
        catch (Exception ex) { Log.Write($"usage [{row.Name}]: {ex.GetType().Name}"); }
        finally { row.Refreshing = false; }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = RefreshUsageAsync();

    // ───────────────────────── running state ─────────────────────────

    private async Task ScanRunningAsync()
    {
        if (_scanBusy) return;
        _scanBusy = true;
        try
        {
            var procs = await Task.Run(() => ClaudeProcessScanner.Scan(Paths.AppData));
            _anyRunning = procs.Count > 0;
            foreach (var row in Rows)
                row.IsRunning = procs.Any(p => GuardedQuitter.SameDir(p.LaunchDir, row.Config.LaunchDir));
        }
        catch (Exception ex) { Log.Write($"running scan: {ex.GetType().Name}"); }
        finally { _scanBusy = false; }
    }

    // ───────────────────────── open / switch ─────────────────────────

    private void OnRowAction(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ProfileRow row) Launch(row);
    }

    /// <summary>Both "Mở" and "Chuyển": Chromium's single-instance lock turns a second launch with the
    /// same --user-data-dir into "bring the existing window forward".</summary>
    public void Launch(ProfileRow row)
    {
        if (SyncActive)
        {
            // Never start a Claude while a sync (possibly Apply) is in progress.
            row.Error = SyncRefusal;
            Log.Write($"launch [{row.Name}]: refused (sync in progress)");
            return;
        }
        row.Error = null;
        var alias = Paths.AliasExe;
        if (!File.Exists(alias))
        {
            row.Error = "Không tìm thấy claude-desktop.exe. Cài lại Claude Desktop từ Microsoft Store rồi thử lại.";
            Log.Write($"launch [{row.Name}]: alias missing");
            ShowFromTray();
            return;
        }
        try
        {
            AllowSetForegroundWindow(ASFW_ANY);
            var psi = new ProcessStartInfo(alias, $"--user-data-dir=\"{row.Config.LaunchDir}\"")
            {
                UseShellExecute = false,
                WorkingDirectory = Paths.UserProfile,
            };
            using var _ = Process.Start(psi);
            Log.Write($"launch [{row.Name}]: started ({(row.IsRunning ? "switch" : "open")})");
        }
        catch (Exception ex)
        {
            row.Error = $"Không mở được {row.Name}: {ex.Message}";
            Log.Write($"launch [{row.Name}]: {ex.GetType().Name}");
            ShowFromTray();
            return;
        }
        _ = ScanSoonAsync();
    }

    private async Task ScanSoonAsync()
    {
        await Task.Delay(1500);
        await ScanRunningAsync();
    }

    // ───────────────────────── sync bar (background preview) ─────────────────────────

    private async Task RunPreviewAsync()
    {
        if (_syncDialog is not null) return;
        _previewCts?.Cancel();
        var cts = _previewCts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        _lastPreview = DateTime.Now;
        SyncBusy = true;
        SyncState = "";
        SyncTitle = "Đang kiểm tra đồng bộ…";
        SyncDetail = LastSyncText();
        try
        {
            var running = await Task.Run(() => ClaudeProcessScanner.Scan(Paths.AppData));
            var lines = await Task.Run(() => _runner.PreviewAsync(cts.Token));
            SyncOutput = lines;
            var plan = SyncOutputParser.ParsePlan(lines);
            if (plan.IsInSync)
            {
                SyncState = "ok";
                SyncTitle = "Đã khớp";
            }
            else
            {
                SyncState = "pending";
                SyncTitle = $"Có {plan.TotalChanges} thay đổi chờ";
            }
            SyncDetail = LastSyncText() + (running.Count > 0 ? " · có Claude đang mở, số có thể chưa đủ" : "");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            if (ReferenceEquals(_previewCts, cts)) { SyncTitle = "Đồng bộ phiên"; SyncDetail = LastSyncText(); }
        }
        catch (Exception ex)
        {
            if (ex is SyncRunException sre) SyncOutput = sre.Output.Split('\n');
            SyncState = "error";
            SyncTitle = ex is FileNotFoundException
                ? "Không tìm thấy script đồng bộ (skill claude-session-sync)"
                : "Lỗi khi kiểm tra đồng bộ";
            SyncDetail = FirstLine(ex.Message);
            Log.Write($"sync preview failed: {ex.GetType().Name}");
        }
        finally
        {
            if (ReferenceEquals(_previewCts, cts)) SyncBusy = false;
        }
    }

    private static string FirstLine(string s) => s.Split('\n')[0].Trim();

    private static string LastSyncText()
    {
        var at = SyncRunner.LastSyncedAt(Paths.SyncStateFile);
        if (at is null) return "chưa đồng bộ lần nào";
        var local = at.Value.LocalDateTime;
        return local.Date == DateTime.Today ? $"lần cuối {local:HH:mm} hôm nay" : $"lần cuối {local:dd/MM HH:mm}";
    }

    private void OnDetailsClick(object sender, RoutedEventArgs e)
    {
        if (SyncOutput is null) return;
        OutputWindow.Show(this, "Chi tiết đồng bộ", SyncOutput);
    }

    // ───────────────────────── sync flow ─────────────────────────

    private void OnSyncClick(object sender, RoutedEventArgs e) => _ = OpenSyncAsync();

    public async Task OpenSyncAsync()
    {
        ShowFromTray();
        if (_syncDialog is not null) { _syncDialog.Activate(); return; }
        if (SyncActive) return;

        // From here until the end: no launching Claude from this launcher (rows, tray, keyboard),
        // and the state is always restored, whatever fails.
        SyncActive = true;
        SyncDialog? dlg = null;
        try
        {
            _previewCts?.Cancel();
            SyncBusy = false;
            dlg = new SyncDialog { Owner = this };
            dlg.SetZoom(_settings.Zoom);
            _syncDialog = dlg;
            var d = dlg;
            dlg.DetailsRequested += lines => OutputWindow.Show(d, "Chi tiết đồng bộ", lines);

            var quitter = new GuardedQuitter(
                launchDirOf: pid => ClaudeProcessScanner.LaunchDirOf(pid, Paths.AppData),
                tryClose: ClaudeQuitter.TryCloseAsync,
                forceKill: ClaudeQuitter.ForceKillTree);

            var flow = new SyncFlow(
                scan: () => quitter.Remember(ClaudeProcessScanner.ScanStrict(Paths.AppData)),
                tryClose: (pid, timeout) => Task.Run(() => quitter.TryCloseAsync(pid, timeout)),
                forceKill: quitter.ForceKill,
                preview: async () =>
                {
                    var lines = await Task.Run(() => _runner.PreviewAsync(CancellationToken.None));
                    SyncOutput = lines;
                    d.Output = lines;
                    return lines;
                },
                apply: async () =>
                {
                    // Last line of defence (global constraint): never Apply while any main Claude runs.
                    var running = await Task.Run(() => ClaudeProcessScanner.ScanStrict(Paths.AppData));
                    if (running.Count > 0)
                        throw new InvalidOperationException(
                            $"{string.Join(", ", running.Select(p => NameOf(p.LaunchDir)))} đang mở nên không áp dụng. Không có gì bị thay đổi.");
                    Log.Write("sync apply: start");
                    var lines = await Task.Run(() => _runner.ApplyAsync(CancellationToken.None));
                    Log.Write("sync apply: done");
                    SyncOutput = lines;
                    d.Output = lines;
                    return lines;
                },
                nameOf: NameOf,
                ui: dlg);

            Dim.Visibility = Visibility.Visible;
            dlg.Show();
            try
            {
                await flow.RunAsync();
            }
            finally
            {
                dlg.FlowFinished();
            }
            await dlg.WaitClosedAsync();
        }
        catch (Exception ex)
        {
            Log.Write($"sync dialog failed: {ex.GetType().Name}");
            try { dlg?.Close(); } catch { }
        }
        finally
        {
            _syncDialog = null;
            Dim.Visibility = Visibility.Collapsed;
            SyncActive = false;
            foreach (var r in Rows) if (r.Error == SyncRefusal) r.Error = null;
            _ = ScanRunningAsync();
            _ = RunPreviewAsync();
        }
    }

    /// <summary>True while the sync dialog is open (from "Đồng bộ" until it closes). Launching Claude is blocked.</summary>
    private bool _syncActive;
    public bool SyncActive
    {
        get => _syncActive;
        private set { if (Set(ref _syncActive, value)) Raise(nameof(CanLaunch)); }
    }
    public bool CanLaunch => !_syncActive;
    private const string SyncRefusal = "Đang đồng bộ, hãy mở Claude sau khi đồng bộ xong.";

    // ───────────────────────── identity mask ─────────────────────────

    private void OnEyeClick(object sender, RoutedEventArgs e)
    {
        HideIdentity = !HideIdentity;
        foreach (var r in Rows) r.HideIdentity = HideIdentity;
        _settings = _settings with { HideIdentity = HideIdentity };
        SaveSettings();
    }

    // ───────────────────────── window, zoom, settings ─────────────────────────

    private void ApplyWindowSettings()
    {
        Width = Math.Max(MinWidth, _settings.Width);
        Height = Math.Max(MinHeight, _settings.Height);
        if (_settings.Left is { } l && _settings.Top is { } t)
        {
            var r = ScreenFit.EnsureOnScreen(new Rect(l, t, Width, Height), WorkAreasInDips(), SystemParameters.WorkArea);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = r.Left; Top = r.Top; Width = r.Width; Height = r.Height;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (_settings.Maximized) WindowState = WindowState.Maximized;
        SetZoom(_settings.Zoom);
    }

    /// <summary>Work areas of all monitors in DIPs of the primary monitor (finer per-monitor DPI: Task 10).</summary>
    private static IReadOnlyList<Rect> WorkAreasInDips()
    {
        var primaryPx = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea;
        var scale = primaryPx is { Width: > 0 } p && SystemParameters.WorkArea.Width > 0
            ? p.Width / SystemParameters.WorkArea.Width : 1.0;
        return System.Windows.Forms.Screen.AllScreens
            .Select(s => new Rect(s.WorkingArea.Left / scale, s.WorkingArea.Top / scale,
                                  s.WorkingArea.Width / scale, s.WorkingArea.Height / scale))
            .ToList();
    }

    private void SetZoom(double z)
    {
        z = ZoomSteps.Clamp(z);
        ZoomTransform.ScaleX = z;
        ZoomTransform.ScaleY = z;
        _settings = _settings with { Zoom = z };
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        switch (e.Key)
        {
            case Key.OemPlus or Key.Add: SetZoom(ZoomSteps.Next(_settings.Zoom)); break;
            case Key.OemMinus or Key.Subtract: SetZoom(ZoomSteps.Prev(_settings.Zoom)); break;
            case Key.D0 or Key.NumPad0: SetZoom(1.0); break;
            default: return;
        }
        e.Handled = true;
        SaveSettings();
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        SetZoom(e.Delta > 0 ? ZoomSteps.Next(_settings.Zoom) : ZoomSteps.Prev(_settings.Zoom));
        e.Handled = true;
        SaveSettings();
    }

    private void SaveSettings()
    {
        try
        {
            var b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (!b.IsEmpty && double.IsFinite(b.Left) && b.Width > 0)
                _settings = _settings with { Left = b.Left, Top = b.Top, Width = b.Width, Height = b.Height };
            _settings = _settings with { Maximized = WindowState == WindowState.Maximized, HideIdentity = HideIdentity };
            SettingsStore.Save(_settingsPath, _settings);
        }
        catch (Exception ex) { Log.Write($"settings save failed: {ex.GetType().Name}"); }
    }

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            _runTimer.Start();
            _usageTimer.Start();
            _ = ScanRunningAsync();
            if (DateTime.Now - _lastUsageRefresh >= UsageInterval) _ = RefreshUsageAsync();
            if (!SyncBusy && _syncDialog is null && DateTime.Now - _lastPreview >= PreviewMinAge) _ = RunPreviewAsync();
        }
        else
        {
            _runTimer.Stop();
            _usageTimer.Stop();
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        SaveSettings();
        if (_exiting) return;
        e.Cancel = true; // closing = hide to tray (spec 7.6)
        Hide();
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            Tray?.ShowHint("Claude Launcher vẫn chạy trong khay hệ thống. Thoát hẳn từ menu khay.");
        }
    }

    public void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = _settings.Maximized ? WindowState.Maximized : WindowState.Normal;
        Activate();
        Topmost = true;  // reliable bring-to-front without stealing focus rules
        Topmost = false;
        Focus();
    }

    public void ExitApp()
    {
        if (_syncDialog is not null)
        {
            ShowFromTray();
            _syncDialog.Activate();
            return; // finish or cancel the sync first
        }
        _exiting = true;
        _previewCts?.Cancel();
        _runTimer.Stop();
        _usageTimer.Stop();
        Close();
        ((App)System.Windows.Application.Current).ExitApp();
    }

    // ───────────────────────── INotifyPropertyChanged ─────────────────────────

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name!);
        return true;
    }

    private void Raise(params string[] names)
    {
        foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int pid);
}
