using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DriverLift.App;

/// <summary>Content dialogs and their text, the same on every page.</summary>
internal static class Dialogs
{
    public static ContentDialog Create(XamlRoot root, string title, object content, string? primary, string? secondary, string close)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = title,
            Content = content,
            CloseButtonText = close,
        };
        if (primary is not null)
        {
            dialog.PrimaryButtonText = primary;
        }

        if (secondary is not null)
        {
            dialog.SecondaryButtonText = secondary;
        }

        return dialog;
    }

    public static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}
