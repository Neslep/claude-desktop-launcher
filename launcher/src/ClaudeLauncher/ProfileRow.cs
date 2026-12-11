using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using ClaudeLauncher.Core.Profiles;
using ClaudeLauncher.Core.Settings;
using ClaudeLauncher.Core.Usage;

namespace ClaudeLauncher;

/// <summary>One profile line in the main list (spec 7.1 / 7.3 / 7.3b / 7.3c).</summary>
public sealed class ProfileRow : INotifyPropertyChanged
{
    private UsageReading? _reading;
    private UsageStatus? _status;
    private bool _isRunning;
    private bool _hideIdentity;
    private bool _refreshing;
    private string? _error;

    public ProfileRow(ProfileConfig config)
    {
        Config = config;
        AvatarBrush = ParseBrush(config.Color);
    }

    public ProfileConfig Config { get; }
    public string Name => Config.Name;
    public string Initial => UsageFormat.Initial(Config.Name);
    public System.Windows.Media.Brush AvatarBrush { get; }

    public bool IsRunning
    {
        get => _isRunning;
        set { if (Set(ref _isRunning, value)) Raise(nameof(ActionText), nameof(IsPrimaryAction), nameof(ActionTip)); }
    }

    public bool HideIdentity
    {
        get => _hideIdentity;
        set { if (Set(ref _hideIdentity, value)) Raise(nameof(DetailText), nameof(DetailLine)); }
    }

    public bool Refreshing
    {
        get => _refreshing;
        set => Set(ref _refreshing, value);
    }

    public string? Error
    {
        get => _error;
        set { if (Set(ref _error, value)) Raise(nameof(HasError)); }
    }
    public bool HasError => !string.IsNullOrEmpty(_error);

    /// <summary>Cached reading shown before the first refresh finishes (no "stale" note yet).</summary>
    public void ShowCached(UsageReading? r)
    {
        if (_status is not null || r is null) return;
        _reading = r;
        RaiseUsage();
    }

    public void Apply(ProfileUsage u)
    {
        _status = u.Status;
        _reading = u.Reading ?? _reading;
        RaiseUsage();
    }

    private void RaiseUsage() => Raise(nameof(HasUsage), nameof(PctText), nameof(ResetText), nameof(UsedWidth),
        nameof(RestWidth), nameof(Level), nameof(DetailText), nameof(StaleText), nameof(HasStale), nameof(DetailLine), nameof(Plan), nameof(HasPlan),
        nameof(IsSignedOut), nameof(HasDetailLine));

    /// <summary>The API rejected this profile's token: hide the old numbers, say so, keep email/plan.</summary>
    public bool IsSignedOut => _status == UsageStatus.SignedOut || (_status is null && _reading?.SignedOut == true);
    public bool HasUsage => _reading is not null && !IsSignedOut;
    public string PctText => _reading is null ? "" : UsageFormat.Pct(_reading.UsedPct);
    public string ResetText => UsageFormat.Reset(_reading?.ResetsAt, TimeZoneInfo.Local);
    private double Pct => Math.Clamp(_reading?.UsedPct ?? 0, 0, 100);
    public GridLength UsedWidth => new(Pct, GridUnitType.Star);
    public GridLength RestWidth => new(100 - Pct, GridUnitType.Star);
    public string Level => UsageFormat.Level(Pct).ToString();
    public string? Plan => IsSignedOut || string.IsNullOrWhiteSpace(_reading?.Plan) ? null : _reading!.Plan;
    public bool HasPlan => Plan is not null;

    /// <summary>Email (masked when hidden) or the "never read" hint.</summary>
    public string DetailText
    {
        get
        {
            if (IsSignedOut) return ""; // signed out = blank, never the previous account
            if (_reading is null)
                return _status is null ? "đang đọc hạn mức…" : "chưa đọc được hạn mức · mở Claude này một lần";
            var email = _reading.Email;
            return string.IsNullOrEmpty(email) ? "" : IdentityMask.Email(email, _hideIdentity);
        }
    }

    public bool HasStale => _status == UsageStatus.Stale && _reading is not null;
    public string StaleText => HasStale ? $"số từ {_reading!.ReadAt.ToLocalTime():dd/MM HH:mm}" : "";

    /// <summary>Second line of the row: email/hint, then the stale note when the numbers are old.</summary>
    public string DetailLine => string.Join(" · ", new[] { DetailText, StaleText }.Where(s => s.Length > 0));
    public bool HasDetailLine => DetailLine.Length > 0;

    public string ActionText => _isRunning ? "Chuyển" : "Mở";
    public bool IsPrimaryAction => !_isRunning;
    public string ActionTip => _isRunning ? $"Đưa cửa sổ {Name} lên trước" : $"Mở {Name}";

    /// <summary>Tray / tooltip label: name plus masked-or-plain email.</summary>
    public string MenuLabel
    {
        get
        {
            var email = IsSignedOut ? null : _reading?.Email;
            var who = string.IsNullOrEmpty(email) ? "" : "  ·  " + IdentityMask.Email(email, _hideIdentity);
            if (IsSignedOut) who = "  ·  đã đăng xuất";
            return (_isRunning ? "● " : "") + Name + who;
        }
    }

    private static System.Windows.Media.Brush ParseBrush(string? hex)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex) && System.Windows.Media.ColorConverter.ConvertFromString(hex) is System.Windows.Media.Color c)
            {
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }
        }
        catch (FormatException) { }
        return System.Windows.Media.Brushes.Gray;
    }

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
}
