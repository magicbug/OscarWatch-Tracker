using Avalonia.Media;
using OscarWatch.Views;

namespace OscarWatch.Tests;

public class PassWindowScreenshotTests
{
    [Fact]
    public void Opaque_solid_brush_is_accepted()
    {
        var brush = new SolidColorBrush(Color.FromRgb(32, 32, 32));
        Assert.True(PassWindowScreenshot.TryOpaque(brush, out var opaque));
        Assert.Same(brush, opaque);
    }

    [Fact]
    public void Transparent_or_missing_brush_is_rejected()
    {
        Assert.False(PassWindowScreenshot.TryOpaque(null, out _));
        Assert.False(PassWindowScreenshot.TryOpaque(Brushes.Transparent, out _));
        Assert.False(PassWindowScreenshot.TryOpaque(new SolidColorBrush(Color.FromArgb(128, 32, 32, 32)), out _));
    }

    [Fact]
    public void Fallback_colours_are_opaque()
    {
        Assert.Equal(255, PassWindowScreenshot.FallbackColor(dark: true).A);
        Assert.Equal(255, PassWindowScreenshot.FallbackColor(dark: false).A);
    }
}
