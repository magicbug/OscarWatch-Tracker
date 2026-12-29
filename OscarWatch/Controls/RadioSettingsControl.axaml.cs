using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using OscarWatch.Localization;
using OscarWatch.ViewModels;
using OscarWatch.Views;

namespace OscarWatch.Controls;

public partial class RadioSettingsControl : UserControl
{
    public static readonly StyledProperty<bool> ShowAdvancedOptionsProperty =
        AvaloniaProperty.Register<RadioSettingsControl, bool>(nameof(ShowAdvancedOptions), defaultValue: true);

    public static readonly StyledProperty<bool> HideDetailsWhenDisabledProperty =
        AvaloniaProperty.Register<RadioSettingsControl, bool>(nameof(HideDetailsWhenDisabled), defaultValue: false);

    public static readonly StyledProperty<bool> ShowDetailsProperty =
        AvaloniaProperty.Register<RadioSettingsControl, bool>(nameof(ShowDetails), defaultValue: true);

    private SettingsViewModel? _subscribedVm;

    public bool ShowAdvancedOptions
    {
        get => GetValue(ShowAdvancedOptionsProperty);
        set => SetValue(ShowAdvancedOptionsProperty, value);
    }

    public bool HideDetailsWhenDisabled
    {
        get => GetValue(HideDetailsWhenDisabledProperty);
        set => SetValue(HideDetailsWhenDisabledProperty, value);
    }

    public bool ShowDetails
    {
        get => GetValue(ShowDetailsProperty);
        private set => SetValue(ShowDetailsProperty, value);
    }

    public RadioSettingsControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == HideDetailsWhenDisabledProperty)
            UpdateShowDetails();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedVm = null;
        }

        if (DataContext is SettingsViewModel vm)
        {
            _subscribedVm = vm;
            _subscribedVm.PropertyChanged += OnViewModelPropertyChanged;
        }

        UpdateShowDetails();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.RigEnabled))
            UpdateShowDetails();
    }

    private void UpdateShowDetails()
    {
        ShowDetails = !HideDetailsWhenDisabled || (_subscribedVm?.RigEnabled == true);
    }

    private async void OnFt847OneWayClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { IsChecked: true, DataContext: Ft847OneWayOption option })
            return;

        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;

        var l = LocalizationService.Instance;
        await option.ConfirmAsync(port => SimpleConfirmDialog.ShowAsync(
            owner,
            l.Get("Settings.Radio.Ft847OneWay"),
            l.Get("Settings.Radio.Ft847OneWayConfirm", port),
            l.Get("Settings.Radio.Ft847OneWayEnable"),
            confirmByDefault: false));
    }
}
