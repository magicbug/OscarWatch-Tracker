using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public partial class SatellitePickerWindow : Window
{
    public SatellitePickerWindow()
    {
        InitializeComponent();
    }

    private async void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SatellitePickerViewModel vm)
            await vm.SaveCommand.ExecuteAsync(null);
        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}

/// <summary>
/// Satellite list whose section titles are headings, not selectable rows.
/// Keyboard movement skips them because they are not focusable. A screen reader
/// sees a header (heading level 2) rather than a disabled list item.
/// </summary>
public class SatellitePickerListBox : ListBox
{
    private static readonly object HeaderRecycleKey = new();

    // A subclass does not inherit the ListBox control theme unless it asks for it.
    // Without that theme there is no items panel, so the dialogue list stays blank.
    protected override Type StyleKeyOverride => typeof(ListBox);

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        if (item is SatellitePickerSectionHeaderViewModel)
        {
            recycleKey = HeaderRecycleKey;
            return true;
        }

        return base.NeedsContainerOverride(item, index, out recycleKey);
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        item is SatellitePickerSectionHeaderViewModel
            ? new SatellitePickerSectionHeader()
            : base.CreateContainerForItemOverride(item, index, recycleKey);

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);

        if (container is SatellitePickerSectionHeader && item is SatellitePickerSectionHeaderViewModel header)
        {
            AutomationProperties.SetName(container, header.Title);
            AutomationProperties.SetHeadingLevel(container, 2);
        }
    }

    protected override void ClearContainerForItemOverride(Control container)
    {
        base.ClearContainerForItemOverride(container);

        if (container is SatellitePickerSectionHeader)
            container.ClearValue(AutomationProperties.NameProperty);
    }

    protected override void ContainerForItemPreparedOverride(Control container, object? item, int index)
    {
        if (item is not SatellitePickerSectionHeaderViewModel)
        {
            base.ContainerForItemPreparedOverride(container, item, index);
            return;
        }

        // Preparing a heading must not become the control that receives Tab into the list.
        var tabTarget = KeyboardNavigation.GetTabOnceActiveElement(this);
        base.ContainerForItemPreparedOverride(container, item, index);
        KeyboardNavigation.SetTabOnceActiveElement(this, tabTarget);
    }
}

/// <summary>
/// Non-interactive section title. Reported to assistive tech as a level-2 header,
/// with the inner text left out of the automation tree so the title is announced once.
/// </summary>
public class SatellitePickerSectionHeader : ContentPresenter
{
    public SatellitePickerSectionHeader()
    {
        Focusable = false;
        IsHitTestVisible = false;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(SatellitePickerSectionHeader owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Header;

        protected override IReadOnlyList<AutomationPeer> GetChildrenCore() => [];

        protected override bool IsContentElementCore() => true;

        protected override bool IsControlElementCore() => true;
    }
}
