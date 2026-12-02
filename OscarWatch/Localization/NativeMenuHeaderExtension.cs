using System.Text;
using Avalonia.Markup.Xaml;

namespace OscarWatch.Localization;

/// <summary>
/// Menu title for a macOS <c>NativeMenuItem</c>. Strips the Windows access-key marker
/// so the system menu bar does not show a literal underscore.
/// </summary>
public sealed class NativeMenuHeaderExtension : MarkupExtension
{
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        WithoutAccessKey(LocalizationService.Instance.Get(Key));

    internal static string WithoutAccessKey(string text)
    {
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '_')
            {
                builder.Append(text[i]);
                continue;
            }

            if (i + 1 < text.Length && text[i + 1] == '_')
            {
                builder.Append('_');
                i++;
                continue;
            }

            if (i + 1 >= text.Length)
                builder.Append('_');
        }

        return builder.ToString();
    }
}
