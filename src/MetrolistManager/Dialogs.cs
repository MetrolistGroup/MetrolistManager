using MetrolistManager.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MetrolistManager;

internal static class Dialogs
{
    public static async Task<bool> ConfirmAsync(XamlRoot root, string title, string message, string confirm,
        CancellationToken cancellationToken = default)
    {
        var dialog = Create(root, title, message);
        dialog.PrimaryButtonText = confirm;
        dialog.CloseButtonText = "Cancel";
        dialog.DefaultButton = ContentDialogButton.Close;
        using var registration = cancellationToken.Register(dialog.Hide);
        return await dialog.ShowAsync() == ContentDialogResult.Primary && !cancellationToken.IsCancellationRequested;
    }

    public static async Task ShowAsync(XamlRoot root, string title, string message)
    {
        var dialog = Create(root, title, message);
        dialog.CloseButtonText = "OK";
        dialog.DefaultButton = ContentDialogButton.Close;
        await dialog.ShowAsync();
    }

    /// <summary>Shows a dialog from a background operation and waits for the answer.</summary>
    public static Task<bool> OnUiThread(DispatcherQueue queue, Func<Task<bool>> show)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = queue.TryEnqueue(async () =>
        {
            try
            {
                answer.SetResult(await show());
            }
            catch (Exception error)
            {
                answer.SetException(error);
            }
        });
        if (!queued)
        {
            answer.SetException(new ManagerException("The manager window closed"));
        }
        return answer.Task;
    }

    private static ContentDialog Create(XamlRoot root, string title, string message) => new()
    {
        XamlRoot = root,
        Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        Title = title,
        Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
    };
}
