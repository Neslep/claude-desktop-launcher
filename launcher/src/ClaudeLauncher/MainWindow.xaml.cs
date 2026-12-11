using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeLauncher.Core;
using ClaudeLauncher.Core.Fonts;
using ClaudeLauncher.Core.Logging;
using ClaudeLauncher.Core.Processes;
using ClaudeLauncher.Core.Profiles;
using ClaudeLauncher.Core.Settings;
using ClaudeLauncher.Core.Sync;
using ClaudeLauncher.Core.Usage;
using ClaudeLauncher.Tray;
using ClaudeLauncher.Dialogs;
using Microsoft.Win32;

namespace ClaudeLauncher;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    // No auto-redirect: the bearer token must never follow a redirect; a 3xx is a failure (not success).
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false });
    private static readonly TimeSpan PreviewTimeout = TimeSpan.FromMinutes(3);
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

    private static readonly TimeSpan RecheckDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan ToastTime = TimeSpan.FromSeconds(1);
    private const double CaptionHeight = 40;
    private readonly DispatcherTimer _recheckTimer;
    private readonly DispatcherTimer _toastTimer;
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);
    private readonly DispatcherTimer _saveTimer;
    private readonly bool _dwmCorners = WindowGeometry.UseDwmCorners(Environment.OSVersion.Version.Build);
    private WindowState _lastNonMinimized = WindowState.Normal;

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
        // Sign-in / sign-out / account switch in any profile: re-read that profile and re-check sync, also from the tray.
        _loginTimer = new DispatcherTimer { Interval = LoginPollInterval };
        _loginTimer.Tick += (_, _) => _ = CheckLoginsAsync();
        _loginTimer.Start();
        _syncRecheckTimer = new DispatcherTimer { Interval = SyncRecheckDelay };
        _syncRecheckTimer.Tick += (_, _) =>
        {
            _syncRecheckTimer.Stop();
            if (!SyncBusy && _syncDialog is null) _ = RunPreviewAsync();
            else _syncRecheckTimer.Start(); // try again once the current sync work is done
        };

        _recheckTimer = new DispatcherTimer { Interval = RecheckDelay };
        _recheckTimer.Tick += (_, _) => { _recheckTimer.Stop(); RecheckScreen(); };
        _toastTimer = new DispatcherTimer { Interval = ToastTime };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ZoomToast.Visibility = Visibility.Collapsed; };
        _saveTimer = new DispatcherTimer { Interval = SaveDelay };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveSettings(); };

        ConfigureChrome();
        SourceInitialized += OnSourceInitialized;
        StateChanged += (_, _) => UpdateFrame();
        SizeChanged += (_, _) => { if (WindowState == WindowState.Maximized) UpdateFrame(); };
        IsVisibleChanged += OnVisibleChanged;
        Closing += OnClosing;
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewMouseWheel += OnPreviewMouseWheel;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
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

    // ───────────────────────── login changes ─────────────────────────

    private static readonly TimeSpan LoginPollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SyncRecheckDelay = TimeSpan.FromSeconds(15);
    private readonly DispatcherTimer _loginTimer;
    private readonly DispatcherTimer _syncRecheckTimer;
    private readonly Dictionary<string, string> _loginPrints = new(StringComparer.OrdinalIgnoreCase);
    private bool _checkingLogins;

    /// <summary>Reads each profile's login fingerprint (config.json only, no API). The first round just records them;
    /// afterwards a change means sign-in, sign-out, account switch or token refresh → refresh that row's usage, email
    /// and plan, and re-run the sync preview shortly after (a new account's session folder appears a bit later).</summary>
    private async Task CheckLoginsAsync()
    {
        if (_checkingLogins || Rows.Count == 0) return;
        _checkingLogins = true;
        try
        {
            var rows = Rows.ToList();
            var prints = await Task.Run(() => rows.Select(r =>
            {
                var dir = DataDirResolver.Resolve(r.Config, Paths.AppData, Paths.LocalAppData);
                return (row: r, print: dir is null ? null : LoginWatch.Fingerprint(dir));
            }).ToList());
            var changed = false;
            foreach (var (row, print) in prints)
            {
                if (print is null) continue; // unreadable this round (mid-write): try again next tick
                var key = row.Config.LaunchDir;
                if (_loginPrints.TryGetValue(key, out var old) && old != print)
                {
                    Log.Write($"login change [{row.Name}]");
                    changed = true;
                    if (!row.Refreshing)
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(1));
                        await RefreshOneAsync(row, cts.Token);
                    }
                }
                _loginPrints[key] = print;
            }
            if (changed) { _syncRecheckTimer.Stop(); _syncRecheckTimer.Start(); }
        }
        catch (Exception ex) { Log.Write($"login check failed: {ex.GetType().Name}"); }
        finally { _checkingLogins = false; }
    }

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
            var psi = new ProcessStartInfo(alias)
            {
                UseShellExecute = false,
                WorkingDirectory = Paths.UserProfile,
            };
            // ArgumentList quotes correctly (spaces, trailing backslash before a quote).
            var dir = Environment.ExpandEnvironmentVariables(row.Config.LaunchDir).TrimEnd('\\');
            psi.ArgumentList.Add($"--user-data-dir={dir}");
            using var _ = Process.Start(psi);
            Log.Write($"launch [{row.Name}]: started ({(row.IsRunning ? "switch" : "open")})");
        }
        catch (Exception ex)
        {
            row.Error = SyncErrors.WithHint($"Không mở được {row.Name}: {ex.Message}", ex);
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
        var cts = _previewCts = new CancellationTokenSource(PreviewTimeout);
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
            var hint = SyncErrors.AntivirusHint(ex);
            var output = ex is SyncRunException sre ? sre.Output.Split('\n').ToList() : new List<string>();
            if (hint is not null)
            {
                if (output.Count == 0) output.Add(ex.Message);
                output.Add("");
                output.Add(hint);
            }
            if (output.Count > 0) SyncOutput = output;
            SyncState = "error";
            SyncTitle = ex is FileNotFoundException
                ? "Không tìm thấy script đồng bộ (skill claude-session-sync)"
                : "Lỗi khi kiểm tra đồng bộ";
            SyncDetail = FirstLine(ex.Message) +
                         (hint is null ? "" : " · có thể bị phần mềm diệt virus chặn — xem chi tiết");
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
        if (SyncDialogOpen()) { _syncDialog!.Activate(); return; }
        if (SyncActive) return;

        // From here until the end: no launching Claude from this launcher (rows, tray, keyboard),
        // and the state is always restored, whatever fails.
        SyncActive = true;
        SyncDialog? dlg = null;
        var closedCts = new CancellationTokenSource();
        _syncClosedCts = closedCts;
        try
        {
            _previewCts?.Cancel();
            SyncBusy = false;
            dlg = new SyncDialog { Owner = this };
            dlg.SetZoom(_settings.Zoom);
            _syncDialog = dlg;
            var d = dlg;
            dlg.DetailsRequested += lines => OutputWindow.Show(d, "Chi tiết đồng bộ", lines);
            // ✕ while previewing: stop the preview so the flow unwinds and the launcher is released.
            // (Closing is refused while applying, and Apply never takes this token.)
            dlg.Closed += (_, _) => { try { closedCts.Cancel(); } catch (ObjectDisposedException) { } };

            var quitter = new GuardedQuitter(
                launchDirOf: pid => ClaudeProcessScanner.LaunchDirOf(pid, Paths.AppData),
                tryClose: ClaudeQuitter.TryCloseAsync,
                forceKill: ClaudeQuitter.ForceKillTree);

            var flow = new SyncFlow(
                scan: () => quitter.Remember(ClaudeProcessScanner.ScanStrict(Paths.AppData)),
                // Once the dialog is closed the launcher may be released (SyncDialogOpen) and the user may reopen a
                // queued profile: never signal or kill anything after that. IsCancellationRequested is safe after Dispose.
                tryClose: (pid, timeout) => closedCts.IsCancellationRequested
                    ? Task.FromResult(false)
                    : Task.Run(() => quitter.TryCloseAsync(pid, timeout)),
                forceKill: pid => { if (!closedCts.IsCancellationRequested) quitter.ForceKill(pid); },
                preview: async () =>
                {
                    // Same bound as the background preview; also cancelled when the dialog closes.
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(closedCts.Token);
                    cts.CancelAfter(PreviewTimeout);
                    IReadOnlyList<string> lines;
                    try
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        lines = await Task.Run(() => _runner.PreviewAsync(cts.Token));
                    }
                    catch (OperationCanceledException) when (!closedCts.IsCancellationRequested)
                    {
                        throw new TimeoutException(
                            $"Xem trước đồng bộ chạy quá {PreviewTimeout.TotalMinutes:0} phút nên đã dừng. Không có gì bị thay đổi.");
                    }
                    SyncOutput = lines;
                    d.Output = lines;
                    return lines;
                },
                apply: async () =>
                {
                    if (closedCts.IsCancellationRequested)
                        throw new SyncNotStartedException("Hộp thoại đồng bộ đã đóng nên không áp dụng. Không có gì bị thay đổi.");
                    // Last line of defence (global constraint): never Apply while any main Claude runs.
                    // A ClaudeScanException here also means the script never started.
                    var running = await Task.Run(() => ClaudeProcessScanner.ScanStrict(Paths.AppData));
                    if (running.Count > 0)
                        throw new SyncNotStartedException(
                            $"{string.Join(", ", running.Select(p => NameOf(p.LaunchDir)))} đang mở nên không áp dụng. Không có gì bị thay đổi.");
                    Log.Write("sync apply: start");
                    IReadOnlyList<string> lines;
                    try
                    {
                        lines = await Task.Run(() => _runner.ApplyAsync(CancellationToken.None));
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"sync apply: failed {ex.GetType().Name}");
                        if (ex is SyncRunException sre) SyncOutput = sre.Output.Split('\n');
                        throw;
                    }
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
                // Pre-flight before any Claude is touched: script present, Claude exe not renamed (fail closed).
                var refusal = await Task.Run(() => SyncPreflight.Check(Paths.SyncScript, ClaudePackage.RootFolder()));
                if (refusal is not null)
                {
                    Log.Write("sync: refused by pre-flight check");
                    dlg.ShowError(refusal);
                }
                else
                {
                    await flow.RunAsync();
                }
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
            // A later sync may already own the state if this one was released early (SyncDialogOpen).
            if (_syncDialog is null || ReferenceEquals(_syncDialog, dlg))
            {
                _syncDialog = null;
                _syncClosedCts = null;
                Dim.Visibility = Visibility.Collapsed;
                SyncActive = false;
                foreach (var r in Rows) if (r.Error == SyncRefusal) r.Error = null;
                _ = ScanRunningAsync();
                _ = RunPreviewAsync();
            }
            closedCts.Dispose();
        }
    }

    private CancellationTokenSource? _syncClosedCts;

    /// <summary>True while the sync dialog is really open. A dialog that was closed but whose flow has not unwound
    /// yet is released here (preview cancelled, dim overlay and launch block lifted). Safe: a closed dialog answers
    /// "no" to every question, so that flow can no longer reach Apply.</summary>
    private bool SyncDialogOpen()
    {
        if (_syncDialog is null) return false;
        if (!_syncDialog.IsClosed) return true;
        Log.Write("sync: releasing a closed dialog whose flow had not finished");
        try { _syncClosedCts?.Cancel(); } catch (ObjectDisposedException) { }
        _syncDialog = null;
        _syncClosedCts = null;
        Dim.Visibility = Visibility.Collapsed;
        SyncActive = false;
        foreach (var r in Rows) if (r.Error == SyncRefusal) r.Error = null;
        return false;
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
            var (areas, primary) = Native.WorkAreasInDips();
            var r = ScreenFit.EnsureOnScreen(new Rect(l, t, Width, Height), areas, primary);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = r.Left; Top = r.Top; Width = r.Width; Height = r.Height;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (_settings.Maximized) { WindowState = WindowState.Maximized; _lastNonMinimized = WindowState.Maximized; }
        SetZoom(_settings.Zoom, toast: false);
    }

    // ── custom frame: rounded corners, caption buttons, maximized inset ──

    /// <summary>Windows 11: DWM rounds the corners (needs a glass frame so WPF sets no window region).
    /// Windows 10: WindowChrome clips the window with a rounded region (CreateRoundRectRgn), recomputed by WPF on every
    /// size/position change at the window's current DPI and replaced by the work-area rect while maximized.</summary>
    private void ConfigureChrome()
    {
        if (_dwmCorners)
        {
            Chrome.GlassFrameThickness = new Thickness(0, 0, 0, 1);
            Chrome.CornerRadius = new CornerRadius(0);
        }
        else
        {
            Chrome.GlassFrameThickness = new Thickness(0);
            Chrome.CornerRadius = new CornerRadius(WindowGeometry.ChromeRegionRadius(WindowGeometry.CornerRadiusDip));
        }
        UpdateFrame();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ThemeManager.ApplyTitleBar(this);
        if (_dwmCorners && !Native.TrySetDwmRoundCorners(new WindowInteropHelper(this).Handle))
            Log.Write("window: DWM corner preference not accepted");
        UpdateFrame(); // a window restored maximized gets its inset before the first frame
        // Left/Top were applied before the HWND existed (creation DPI); re-check in physical pixels.
        if (WindowState == WindowState.Normal) EnsureOnScreenPx("startup");
    }

    /// <summary>Physical-pixel off-screen fix (mixed-DPI safe); see <see cref="ScreenFitPx"/>.</summary>
    private void EnsureOnScreenPx(string why)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0 && Native.EnsureWindowOnScreen(hwnd, VisualTreeHelper.GetDpi(this).DpiScaleX))
            Log.Write($"window: moved back on screen ({why})");
    }

    /// <summary>Corner radius, border and caption for the current state. Maximized: no radius/border and an inset equal
    /// to the frame that hangs off the work area (so the caption and close button are fully visible).</summary>
    private void UpdateFrame()
    {
        if (WindowState != WindowState.Minimized) _lastNonMinimized = WindowState;
        var max = WindowState == WindowState.Maximized;
        var r = _dwmCorners ? 8 : WindowGeometry.CornerRadiusDip;
        var inset = max ? MaximizedInset() : new Thickness(0);
        Frame.Margin = inset;
        Frame.CornerRadius = new CornerRadius(max ? 0 : r);
        Frame.BorderThickness = new Thickness(max ? 0 : 1);
        CloseButton.Tag = new CornerRadius(0, max ? 0 : r - 1, 0, 0);
        Dim.CornerRadius = new CornerRadius(0, 0, max ? 0 : r - 1, max ? 0 : r - 1);
        Chrome.CaptionHeight = CaptionHeight + inset.Top;
        MaxButton.Content = max ? "\uE923" : "\uE922"; // ChromeRestore : ChromeMaximize
        var tip = max ? "Khôi phục" : "Phóng to";
        MaxButton.ToolTip = tip;
        AutomationProperties.SetName(MaxButton, tip);
    }

    private Thickness MaximizedInset()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (Native.WindowAndWorkArea(hwnd) is not { } m) return new Thickness(0);
        return WindowGeometry.MaximizedOverhang(m.Window, m.Work, VisualTreeHelper.GetDpi(this).DpiScaleX);
    }

    private void OnCaptionMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnCaptionMaxRestore(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void OnCaptionClose(object sender, RoutedEventArgs e) => Close(); // = hide to tray (OnClosing)

    // ── DPI / display / RDP changes (spec 7.6b) ──

    /// <summary>WPF (PerMonitorV2) already resizes the window to the suggested rect so its DIP size is unchanged;
    /// never set Width/Height here. Refresh the DPI-dependent bits now, and re-check the on-screen fit once the
    /// suggested rect has been applied (debounced).</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Log.Write($"window: dpi {oldDpi.PixelsPerDip:0.##} -> {newDpi.PixelsPerDip:0.##}");
        UpdateFrame();
        Tray?.RefreshIcon();
        InvalidateVisual();
        ScheduleRecheck("dpi changed");
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => ScheduleRecheck("display settings changed");

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.RemoteConnect or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.SessionUnlock)
            ScheduleRecheck($"session {e.Reason}");
    }

    /// <summary>SystemEvents fire on their own thread and DPI may settle a moment after an RDP reconnect: debounce on the UI thread.</summary>
    private void ScheduleRecheck(string why) => Dispatcher.BeginInvoke(() =>
    {
        Log.Write($"window: recheck ({why})");
        _recheckTimer.Stop();
        _recheckTimer.Start();
    });

    /// <summary>Pulls the window back onto a current monitor if it ended up off-screen, refreshes the frame and the tray icon.</summary>
    private void RecheckScreen()
    {
        try
        {
            if (new WindowInteropHelper(this).Handle == 0) return;
            if (WindowState == WindowState.Normal) EnsureOnScreenPx("recheck");
            UpdateFrame();
            Tray?.RefreshIcon();
            InvalidateVisual();
        }
        catch (Exception ex) { Log.Write($"window: recheck failed: {ex.GetType().Name}"); }
    }

    private void DetachSystemEvents()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
    }

    // ── zoom ──

    private void SetZoom(double z, bool toast = true)
    {
        z = ZoomSteps.Clamp(z);
        ZoomTransform.ScaleX = z;
        ZoomTransform.ScaleY = z;
        _settings = _settings with { Zoom = z };
        _syncDialog?.SetZoom(z);
        if (!toast) return;
        ZoomToastText.Text = ZoomText.Percent(z);
        ZoomToast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        if ((mods & ModifierKeys.Control) == 0 || (mods & ModifierKeys.Alt) != 0) return;
        switch (e.Key)
        {
            case Key.OemPlus or Key.Add: SetZoom(ZoomSteps.Next(_settings.Zoom)); break; // Ctrl+= / Ctrl++ / numpad +
            case Key.OemMinus or Key.Subtract: SetZoom(ZoomSteps.Prev(_settings.Zoom)); break;
            case Key.D0 or Key.NumPad0: SetZoom(1.0); break;
            default: return;
        }
        e.Handled = true;
        SaveSettings();
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        SetZoom(e.Delta > 0 ? ZoomSteps.Next(_settings.Zoom) : ZoomSteps.Prev(_settings.Zoom));
        e.Handled = true;
        // a wheel spin is many steps: save once it settles (closing saves anyway)
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    // ── remembered state ──

    private void SaveSettings()
    {
        try
        {
            _settings = WindowStateCapture.Capture(_settings, WindowState, new Rect(Left, Top, ActualWidth, ActualHeight),
                                                   RestoreBounds, _lastNonMinimized == WindowState.Maximized)
                        with { HideIdentity = HideIdentity };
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
            // the display may have changed while the window sat in the tray (RDP reconnect, monitor unplugged)
            ScheduleRecheck("shown");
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
        if (WindowState == WindowState.Minimized) WindowState = _lastNonMinimized;
        Activate();
        Topmost = true;  // reliable bring-to-front without stealing focus rules
        Topmost = false;
        Focus();
    }

    public void ExitApp()
    {
        if (SyncDialogOpen())
        {
            ShowFromTray();
            _syncDialog!.Activate();
            return; // finish or cancel the sync first
        }
        _exiting = true;
        _previewCts?.Cancel();
        _runTimer.Stop();
        _usageTimer.Stop();
        _saveTimer.Stop();
        _recheckTimer.Stop();
        DetachSystemEvents();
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
