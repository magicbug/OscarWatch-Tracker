using CommunityToolkit.Mvvm.ComponentModel;
using OscarWatch.Core.Models;

namespace OscarWatch.ViewModels;

/// <summary>One serial endpoint. Ticking the box alone never grants permission to skip identification.</summary>
public sealed partial class Ft847OneWayOption : ObservableObject
{
    private string? _port;
    private string? _approvedPort;

    [ObservableProperty]
    private bool _isVisible;

    [ObservableProperty]
    private bool _canEnable;

    [ObservableProperty]
    private bool _isChecked;

    public string? ConfirmedPort => IsChecked && CanEnable && _port == _approvedPort ? _port : null;

    internal void Select(RigType? type, string? port, bool alreadyApproved = false)
    {
        IsVisible = type == RigType.YaesuFt847;
        CanEnable = IsVisible && !string.IsNullOrWhiteSpace(port);
        _port = port;
        _approvedPort = CanEnable && alreadyApproved ? port : null;
        IsChecked = _approvedPort is not null;
    }

    partial void OnIsCheckedChanged(bool value)
    {
        if (!value)
            _approvedPort = null;
    }

    internal async Task ConfirmAsync(Func<string, Task<bool>> confirm)
    {
        if (!IsChecked || !CanEnable || _port is not { } port)
            return;

        if (await confirm(port) && IsChecked && CanEnable && _port == port)
            _approvedPort = port;
        else
            IsChecked = false;
    }
}
