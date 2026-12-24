using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using OscarWatch.Localization;

namespace OscarWatch.Views;

/// <summary>
/// Saves a pass window as a PNG with an opaque background. Rendering the content grid alone
/// leaves the header and footer transparent, because the window background is not part of that grid.
/// </summary>
internal static class PassWindowScreenshot
{
    public static async Task SaveAsync(Window window, Control root, string suggestedFileName)
    {
        if (root.Bounds.Width <= 0 || root.Bounds.Height <= 0)
            return;

        var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = LocalizationService.Instance.Get("Mutual.Visualizer.Screenshot"),
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "png",
            FileTypeChoices =
            [
                new FilePickerFileType("PNG image") { Patterns = ["*.png"] }
            ]
        });

        if (file is null)
            return;

        var bitmap = Render(window, root);
        await using var stream = await file.OpenWriteAsync();
        bitmap.Save(stream);
    }

    internal static RenderTargetBitmap Render(Window window, Control root)
    {
        var width = Math.Max(1, (int)Math.Ceiling(root.Bounds.Width));
        var height = Math.Max(1, (int)Math.Ceiling(root.Bounds.Height));
        var bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));

        if (root is not Panel panel)
        {
            bitmap.Render(root);
            return bitmap;
        }

        var previous = panel.Background;
        panel.Background = OpaqueBackground(window);
        try
        {
            bitmap.Render(root);
        }
        finally
        {
            panel.Background = previous;
        }

        return bitmap;
    }

    internal static IBrush OpaqueBackground(Window window)
    {
        if (TryOpaque(window.Background, out var windowBrush))
            return windowBrush;

        var variant = window.ActualThemeVariant;
        if (window.TryFindResource("SystemControlBackgroundAltHighBrush", variant, out var resource)
            && resource is IBrush themeBrush
            && TryOpaque(themeBrush, out var opaqueTheme))
            return opaqueTheme;

        return new SolidColorBrush(FallbackColor(variant == ThemeVariant.Dark));
    }

    internal static Color FallbackColor(bool dark) =>
        dark ? Color.FromRgb(32, 32, 32) : Colors.White;

    internal static bool TryOpaque(IBrush? brush, out IBrush opaque)
    {
        opaque = null!;
        if (brush is not ISolidColorBrush solid)
            return false;
        if (solid.Opacity < 1 || solid.Color.A < 255)
            return false;

        opaque = solid;
        return true;
    }
}
