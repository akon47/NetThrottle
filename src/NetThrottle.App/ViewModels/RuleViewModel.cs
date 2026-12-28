using System.Globalization;
using NetThrottle.App.Common;
using NetThrottle.Core.Models;

namespace NetThrottle.App.ViewModels;

/// <summary>
/// Editable wrapper around a <see cref="ThrottleRule"/>. Limits are surfaced in
/// the app's current rate unit (Kbps or Mbps; 0 = unlimited); live rates are
/// pushed in by the host as both a formatted string and a numeric value (for sorting).
/// </summary>
public sealed class RuleViewModel : ViewModelBase
{
    private string _currentDownload = "—";
    private string _currentUpload = "—";
    private double _currentDownloadBps;
    private double _currentUploadBps;
    private bool _isRunning;

    public RuleViewModel(ThrottleRule model) => Model = model;

    public ThrottleRule Model { get; }

    /// <summary>Whether the process is currently running. Drives the red "dead" styling.</summary>
    public bool IsRunning
    {
        get => _isRunning;
        set => SetProperty(ref _isRunning, value);
    }

    /// <summary>True when this row actually constrains traffic in some direction.</summary>
    public bool HasLimit => Model.DownloadBytesPerSec > 0 || Model.UploadBytesPerSec > 0;

    /// <summary>Raised whenever an editable field changes, so the host can persist and re-apply.</summary>
    public event Action? Changed;

    public bool Enabled
    {
        get => Model.Enabled;
        set { if (Model.Enabled != value) { Model.Enabled = value; OnPropertyChanged(); RaiseChanged(); } }
    }

    public string ProcessName
    {
        get => Model.ProcessName;
        set
        {
            string v = value ?? string.Empty;
            if (!string.Equals(Model.ProcessName, v, StringComparison.Ordinal))
            {
                Model.ProcessName = v;
                OnPropertyChanged();
                RaiseChanged();
            }
        }
    }

    public ProtocolKind Protocol
    {
        get => Model.Protocol;
        set { if (Model.Protocol != value) { Model.Protocol = value; OnPropertyChanged(); RaiseChanged(); } }
    }

    /// <summary>Download cap in the current display unit. 0 = unlimited.</summary>
    public double DownloadLimit
    {
        get => Model.DownloadBytesPerSec / DisplayUnits.Instance.BytesPerUnit;
        set
        {
            long bytes = ToBytes(value);
            if (Model.DownloadBytesPerSec != bytes) { Model.DownloadBytesPerSec = bytes; OnPropertyChanged(); OnPropertyChanged(nameof(DownloadLimitText)); OnPropertyChanged(nameof(HasLimit)); RaiseChanged(); }
        }
    }

    /// <summary>Upload cap in the current display unit. 0 = unlimited.</summary>
    public double UploadLimit
    {
        get => Model.UploadBytesPerSec / DisplayUnits.Instance.BytesPerUnit;
        set
        {
            long bytes = ToBytes(value);
            if (Model.UploadBytesPerSec != bytes) { Model.UploadBytesPerSec = bytes; OnPropertyChanged(); OnPropertyChanged(nameof(UploadLimitText)); OnPropertyChanged(nameof(HasLimit)); RaiseChanged(); }
        }
    }

    /// <summary>The download cap as typed: empty (or 0) means no limit. Text that is not a number changes nothing.</summary>
    public string DownloadLimitText
    {
        get => FormatLimit(DownloadLimit);
        set
        {
            if (TryParseLimit(value, out double limit)) DownloadLimit = limit;
            OnPropertyChanged(); // shows the number the way it was understood
        }
    }

    /// <summary>The upload cap as typed: empty (or 0) means no limit. Text that is not a number changes nothing.</summary>
    public string UploadLimitText
    {
        get => FormatLimit(UploadLimit);
        set
        {
            if (TryParseLimit(value, out double limit)) UploadLimit = limit;
            OnPropertyChanged(); // shows the number the way it was understood
        }
    }

    private static string FormatLimit(double limit) => limit > 0 ? limit.ToString("0.###", CultureInfo.CurrentCulture) : string.Empty;

    internal static bool TryParseLimit(string? text, out double limit)
    {
        limit = 0;
        if (string.IsNullOrWhiteSpace(text)) return true;
        return double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out limit)
            && double.IsFinite(limit) && limit >= 0;
    }

    public string CurrentDownload
    {
        get => _currentDownload;
        set => SetProperty(ref _currentDownload, value);
    }

    public string CurrentUpload
    {
        get => _currentUpload;
        set => SetProperty(ref _currentUpload, value);
    }

    /// <summary>Live download rate in bytes/sec — the numeric sort key for the column.</summary>
    public double CurrentDownloadBps
    {
        get => _currentDownloadBps;
        set => SetProperty(ref _currentDownloadBps, value);
    }

    public double CurrentUploadBps
    {
        get => _currentUploadBps;
        set => SetProperty(ref _currentUploadBps, value);
    }

    /// <summary>Shows the live rates in bytes/sec, or a dash when there is nothing to measure.</summary>
    public void SetRates(double? download, double? upload)
    {
        CurrentDownload = download is { } down ? ByteFormat.Rate(down) : "—";
        CurrentUpload = upload is { } up ? ByteFormat.Rate(up) : "—";
        CurrentDownloadBps = download ?? 0;
        CurrentUploadBps = upload ?? 0;
    }

    /// <summary>Re-reads the cap values when the display unit changes.</summary>
    public void NotifyUnitChanged()
    {
        OnPropertyChanged(nameof(DownloadLimit));
        OnPropertyChanged(nameof(UploadLimit));
        OnPropertyChanged(nameof(DownloadLimitText));
        OnPropertyChanged(nameof(UploadLimitText));
    }

    /// <summary>At least one byte per second for anything above zero, so a tiny limit does not
    /// turn into "no limit"; at most 1 TB/s.</summary>
    private static long ToBytes(double limit) =>
        limit <= 0 ? 0 : (long)Math.Clamp(Math.Round(limit * DisplayUnits.Instance.BytesPerUnit), 1, 1e12);

    private void RaiseChanged() => Changed?.Invoke();
}
