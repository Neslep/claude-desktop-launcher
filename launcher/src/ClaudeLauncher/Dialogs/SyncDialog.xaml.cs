using System.ComponentModel;
using System.Windows;
using ClaudeLauncher.Core;
using ClaudeLauncher.Core.Sync;

namespace ClaudeLauncher.Dialogs;

/// <summary>
/// The three steps of spec 7.4 as one dialog implementing <see cref="ISyncUi"/>.
/// Safety: on every question "Huỷ" is the default and cancel button, so Enter/Esc never confirm;
/// closing the window answers "no"; once closed, every later question is answered "no".
/// </summary>
public partial class SyncDialog : Window, ISyncUi
{
    private TaskCompletionSource<bool>? _pending;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _isClosed;
    /// <summary>True once the window has closed. (An owned dialog is also hidden while its owner sits in the tray,
    /// so IsVisible/IsLoaded cannot tell "closed" from "hidden".)</summary>
    public bool IsClosed => _isClosed;
    private bool _applying;
    private bool _final;
    private IReadOnlyList<string>? _output;

    public SyncDialog()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        Closing += OnClosing;
        Closed += (_, _) => { _isClosed = true; Resolve(false); _closed.TrySetResult(); };
        ShowBusy("Đang kiểm tra Claude đang mở…");
    }

    public event Action<IReadOnlyList<string>>? DetailsRequested;

    /// <summary>Full script output of the last preview/apply (for "Xem chi tiết").</summary>
    public IReadOnlyList<string>? Output
    {
        get => _output;
        set { _output = value; Ui(() => DetailsLink.Visibility = value is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed); }
    }

    public void SetZoom(double z) { ZoomTransform.ScaleX = z; ZoomTransform.ScaleY = z; }

    public Task WaitClosedAsync() => _closed.Task;

    /// <summary>Called when <see cref="SyncFlow.RunAsync"/> returns: a declined step leaves nothing to show, so close.</summary>
    public void FlowFinished() => Ui(() =>
    {
        _applying = false;
        if (!_final && !_isClosed) Close();
    });

    // ───────────────────────── ISyncUi ─────────────────────────

    public Task<bool> ConfirmQuitAsync(IReadOnlyList<string> runningNames) => Ask(() =>
    {
        TitleText.Text = "Đóng Claude trước khi đồng bộ";
        ShowBody($"{string.Join(", ", runningNames)} đang mở. Thoát hết rồi đồng bộ?\n\n" +
                 "Launcher sẽ yêu cầu từng Claude thoát như khi tắt máy. Việc đang làm dở trong Claude (tin nhắn đang gõ, tác vụ đang chạy) có thể bị ngắt.");
        ShowButtons("Thoát hết và đồng bộ", danger: false);
    });

    public Task<bool> ConfirmForceAsync(string name) => Ask(() =>
    {
        TitleText.Text = $"{name} chưa chịu thoát";
        ShowBody($"{name} vẫn chạy sau 15 giây. Buộc thoát {name}?\n\n" +
                 "Buộc thoát sẽ dừng ngay mọi tiến trình của Claude này; phần chưa lưu có thể mất.");
        ShowButtons($"Buộc thoát {name}", danger: true);
    });

    public Task<bool> ConfirmApplyAsync(SyncPlan plan) => Ask(() =>
    {
        TitleText.Text = $"Có {plan.TotalChanges} thay đổi";
        AddCount.Text = plan.Targets.Sum(t => t.Add).ToString();
        UpdateCount.Text = plan.Targets.Sum(t => t.Update).ToString();
        DeleteCount.Text = plan.Targets.Sum(t => t.Delete).ToString();
        ConflictCount.Text = plan.Targets.Sum(t => t.Conflicts).ToString();
        TargetsText.Text = $"Trên {plan.Targets.Count(t => t.Add + t.Update + t.Delete > 0)} / {plan.Targets.Count} danh sách phiên.";
        DeletedList.ItemsSource = plan.DeletedTitles;
        DeletedPanel.Visibility = plan.DeletedTitles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ConflictList.ItemsSource = plan.ConflictTitles;
        ConflictPanel.Visibility = plan.ConflictTitles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HideAll();
        PlanPanel.Visibility = Visibility.Visible;
        ShowButtons("Áp dụng", danger: false);
    }, onYes: () => _applying = true);

    public void ShowInSync() => Final(() =>
    {
        TitleText.Text = "Đã khớp";
        ShowBody("Các tài khoản đã có cùng danh sách phiên. Không cần đồng bộ.");
    });

    public void ShowResult(SyncApplyResult r) => Final(() =>
    {
        HideAll();
        ResultPanel.Visibility = Visibility.Visible;
        var (title, text, brush) = r.IntegrityOk switch
        {
            true => ("Đồng bộ xong", "INTEGRITY OK", "OkBrush"),
            false => ("Đồng bộ xong nhưng có cảnh báo", "INTEGRITY WARNING", "DangerBrush"),
            null => ("Không xác nhận được kết quả",
                     "Không xác nhận được kết quả — xem chi tiết và bản sao lưu", "WarnBrush"),
        };
        TitleText.Text = title;
        ResultText.Text = text;
        ResultDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
        ResultText.SetResourceReference(ForegroundProperty, brush);
        WarningList.ItemsSource = r.Warnings;
        BackupLabel.Text = r.IntegrityOk == true ? "Thư mục sao lưu:" : "Sao lưu để hoàn tác (khôi phục từ thư mục này):";
        BackupLabel.SetResourceReference(ForegroundProperty, r.IntegrityOk == true ? "MutedBrush" : brush);
        // The script names the exact backup folder; if it did not, point at the backups root.
        BackupBox.Text = r.BackupPath ?? Paths.SyncBackupsDir;
    });

    public void ShowApplyFailed(string message, IReadOnlyList<string> output) => Final(() =>
    {
        TitleText.Text = "Có thể đã đồng bộ một phần";
        HideAll();
        ErrorBox.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
        if (output.Count > 0) Output = output;
    });

    public void ShowError(string message) => Final(() =>
    {
        TitleText.Text = "Chưa đồng bộ";
        HideAll();
        ErrorBox.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
    });

    // ───────────────────────── plumbing ─────────────────────────

    private Task<bool> Ask(Action show, Action? onYes = null)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Ui(() =>
        {
            if (_isClosed) { tcs.TrySetResult(false); return; }
            Resolve(false); // never leave an older question dangling
            _pending = tcs;
            _onYes = onYes;
            show();
            CancelButton.Focus();
        });
        return tcs.Task;
    }

    private Action? _onYes;

    private void Final(Action show) => Ui(() =>
    {
        if (_isClosed) return;
        _final = true;
        _applying = false;
        HideAll();
        BusyPanel.Visibility = Visibility.Collapsed;
        show();
        PrimaryButton.Visibility = Visibility.Collapsed;
        CancelButton.Content = "Đóng";
        CancelButton.IsEnabled = true;
        CancelButton.Focus();
    });

    private void Resolve(bool answer)
    {
        var p = _pending;
        _pending = null;
        p?.TrySetResult(answer);
    }

    private void OnPrimary(object sender, RoutedEventArgs e)
    {
        if (_pending is null) return;
        _onYes?.Invoke();
        ShowBusy(_applying
            ? "Đang áp dụng… đừng mở Claude cho tới khi xong."
            : "Đang thoát Claude rồi xem trước thay đổi (khoảng 20 giây)…");
        Resolve(true);
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (_pending is not null)
        {
            ShowBusy("Đang huỷ…");
            Resolve(false); // the flow either stops (→ FlowFinished closes) or reports why
            return;
        }
        if (_final) Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_applying) e.Cancel = true; // the script is writing; wait for the result
    }

    private void OnHeaderDrag(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) try { DragMove(); } catch (InvalidOperationException) { }
    }

    /// <summary>✕ = "no" to any pending question (Closed resolves it); refused while applying.</summary>
    private void OnCloseX(object sender, RoutedEventArgs e) => Close();

    private void OnDetails(object sender, RoutedEventArgs e)
    {
        if (_output is { Count: > 0 }) DetailsRequested?.Invoke(_output);
    }

    private void ShowBusy(string text)
    {
        HideAll();
        TitleText.Text = _applying ? "Đang đồng bộ" : "Đồng bộ phiên";
        BusyText.Text = text;
        BusyPanel.Visibility = Visibility.Visible;
        PrimaryButton.Visibility = Visibility.Collapsed;
        CancelButton.Content = "Huỷ";
        CancelButton.IsEnabled = false;
    }

    private void ShowBody(string text)
    {
        HideAll();
        BodyText.Text = text;
        BodyText.Visibility = Visibility.Visible;
    }

    private void ShowButtons(string primary, bool danger)
    {
        PrimaryButton.Content = primary;
        PrimaryButton.Style = (Style)FindResource(danger ? "DangerButton" : "PrimaryButton");
        PrimaryButton.IsDefault = false;
        PrimaryButton.Visibility = Visibility.Visible;
        CancelButton.Content = "Huỷ";
        CancelButton.IsEnabled = true;
    }

    private void HideAll()
    {
        BusyPanel.Visibility = Visibility.Collapsed;
        BodyText.Visibility = Visibility.Collapsed;
        PlanPanel.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Collapsed;
    }

    private void Ui(Action a)
    {
        if (Dispatcher.CheckAccess()) a();
        else Dispatcher.Invoke(a);
    }
}
