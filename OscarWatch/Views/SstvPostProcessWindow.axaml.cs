using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public partial class SstvPostProcessWindow : Window
{
    private bool _draggingSplit;

    public SstvPostProcessWindow()
    {
        InitializeComponent();
        HoldCompareButton.AddHandler(PointerPressedEvent, OnHoldComparePressed, RoutingStrategies.Tunnel);
        HoldCompareButton.AddHandler(PointerReleasedEvent, OnHoldCompareReleased, RoutingStrategies.Tunnel);
        HoldCompareButton.AddHandler(PointerCaptureLostEvent, OnHoldCompareCaptureLost, RoutingStrategies.Tunnel);
        Opened += OnOpened;
        Closed += OnClosed;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is SstvPostProcessViewModel vm)
        {
            vm.SavedAndReadyToClose += OnSavedAndReadyToClose;
            vm.PropertyChanged += OnViewModelPropertyChanged;
        }
        UpdateSplitLinePosition();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is SstvPostProcessViewModel vm)
        {
            vm.SavedAndReadyToClose -= OnSavedAndReadyToClose;
            vm.PropertyChanged -= OnViewModelPropertyChanged;
            vm.Dispose();
        }
    }

    private void OnSavedAndReadyToClose(object? sender, EventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SstvPostProcessViewModel.SplitRatio) or nameof(SstvPostProcessViewModel.ShowSplitHandle))
            UpdateSplitLinePosition();
    }

    private void OnStageSizeChanged(object? sender, SizeChangedEventArgs e) => UpdateSplitLinePosition();

    private void OnStagePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not SstvPostProcessViewModel { ShowSplitHandle: true } vm)
            return;

        _draggingSplit = true;
        e.Pointer.Capture(PreviewStage);
        UpdateSplitFromPoint(vm, e.GetPosition(PreviewStage).X);
        e.Handled = true;
    }

    private void OnStagePointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_draggingSplit || DataContext is not SstvPostProcessViewModel vm)
            return;

        UpdateSplitFromPoint(vm, e.GetPosition(PreviewStage).X);
        e.Handled = true;
    }

    private void OnStagePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_draggingSplit)
            return;
        _draggingSplit = false;
        if (ReferenceEquals(e.Pointer.Captured, PreviewStage))
            e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void UpdateSplitFromPoint(SstvPostProcessViewModel vm, double stageX)
    {
        var (imgLeft, imgWidth) = GetDisplayedImageHorizontalBounds();
        if (imgWidth <= 1)
            return;
        vm.SplitRatio = Math.Clamp((stageX - imgLeft) / imgWidth, 0.05, 0.95);
    }

    private void UpdateSplitLinePosition()
    {
        if (DataContext is not SstvPostProcessViewModel vm)
            return;

        var (imgLeft, imgWidth) = GetDisplayedImageHorizontalBounds();
        if (imgWidth <= 1 || PreviewStage.Bounds.Height <= 1)
            return;

        Canvas.SetLeft(SplitLine, imgLeft + imgWidth * vm.SplitRatio - 1);
        Canvas.SetTop(SplitLine, 0);
        SplitLine.Height = PreviewStage.Bounds.Height;
    }

    private (double Left, double Width) GetDisplayedImageHorizontalBounds()
    {
        var stageW = PreviewStage.Bounds.Width;
        var stageH = PreviewStage.Bounds.Height;
        if (PreviewImage.Source is not { Size: { Width: > 0, Height: > 0 } size } || stageW <= 0 || stageH <= 0)
            return (0, stageW);

        var scale = Math.Min(stageW / size.Width, stageH / size.Height);
        var drawnW = size.Width * scale;
        var left = (stageW - drawnW) * 0.5;
        return (left, drawnW);
    }

    private void OnHoldComparePressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is SstvPostProcessViewModel vm)
            vm.IsHoldingOriginal = true;
    }

    private void OnHoldCompareReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (DataContext is SstvPostProcessViewModel vm)
            vm.IsHoldingOriginal = false;
    }

    private void OnHoldCompareCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (DataContext is SstvPostProcessViewModel vm)
            vm.IsHoldingOriginal = false;
    }
}
