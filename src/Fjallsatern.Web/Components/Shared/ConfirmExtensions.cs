using MudBlazor;

namespace Fjallsatern.Web.Components.Shared;

/// <summary>One way to ask "are you sure?" before an action with consequences, so every page looks and reads the same.</summary>
public static class ConfirmExtensions
{
    /// <summary>
    /// Shows <see cref="ConfirmDialog"/> and returns true only when the person presses the confirm button.
    /// The message should say what will happen (how many weeks, who gets an e-mail, whether it can be undone).
    /// </summary>
    public static async Task<bool> ConfirmAsync(this IDialogService dialogs, string title, string message, string confirmText,
        IEnumerable<string>? details = null, string? warning = null, bool destructive = false)
    {
        var parameters = new DialogParameters<ConfirmDialog>
        {
            { d => d.Title, title },
            { d => d.Message, message },
            { d => d.Details, details?.ToList() },
            { d => d.Warning, warning },
            { d => d.ConfirmText, confirmText },
            { d => d.Destructive, destructive },
        };
        var options = new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseOnEscapeKey = true, BackdropClick = false };
        var dialog = await dialogs.ShowAsync<ConfirmDialog>(title, parameters, options);
        var result = await dialog.Result;
        return result is { Canceled: false };
    }
}
