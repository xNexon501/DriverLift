using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DriverLift.App;

/// <summary>Content dialogs and their text, the same on every page.</summary>
internal static class Dialogs
{
    private static int _open;

    /// <summary>
    /// Whether a dialog shown through <see cref="ShowAsync"/> is open. WHY: only one ContentDialog can be open at a
    /// time; ShowAsync throws for a second one.
    /// </summary>
    public static bool AnyOpen => _open > 0;

    /// <summary>Shows <paramref name="dialog"/>, counted in <see cref="AnyOpen"/> from before it opens until it closed.</summary>
    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        _open++;
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            _open--;
        }
    }

    /// <summary>Waits (on the UI thread) until no dialog is open, so the next one can be shown.</summary>
    public static async Task WaitUntilNoneOpenAsync()
    {
        while (_open > 0)
        {
            await Task.Delay(200);
        }
    }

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
