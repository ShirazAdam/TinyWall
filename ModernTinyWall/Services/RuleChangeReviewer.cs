using System;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ModernTinyWall.Exceptions;

namespace ModernTinyWall.Services;

internal sealed class RuleChangeReviewer(DispatcherQueue dispatcher) : IRuleChangeReviewer
{
    public bool Confirm(string preview)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(() =>
        {
            try
            {
                if (App.MainWindow?.Content?.XamlRoot is not { } root)
                    throw new InvalidOperationException("The rule preview window is unavailable.");
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = "Preview exception changes",
                    Content = new ScrollViewer
                    {
                        MaxHeight = 480,
                        Content = new TextBlock { Text = preview, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }
                    },
                    PrimaryButtonText = "Apply changes",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close
                };
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
                timer.Tick += (_, _) => dialog.Hide();
                var operation = dialog.ShowAsync();
                operation.Completed = (result, _) =>
                {
                    try
                    {
                        completion.TrySetResult(result.GetResults() == ContentDialogResult.Primary);
                    }
                    catch (Exception ex)
                    {
                        completion.TrySetException(ex);
                    }
                    finally
                    {
                        timer.Stop();
                    }
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        }))
            throw new InvalidOperationException("Could not display the rule preview.");
        return completion.Task.GetAwaiter().GetResult();
    }
}
