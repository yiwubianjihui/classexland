using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace ClassExland.Infra;

/// <summary>设置页共用的高风险操作确认框，避免各页面重复实现确认逻辑。</summary>
internal static class SettingsConfirmation
{
    public static async Task<bool> ConfirmAsync(
        Window? owner,
        string title,
        string message,
        string confirmText = "确认继续")
    {
        var dialog = new Window
        {
            Title = title,
            Width = 460,
            CanResize = false,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = message,
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children =
                        {
                            new Button
                            {
                                Content = "取消",
                                IsCancel = true,
                                MinWidth = 80
                            },
                            new Button
                            {
                                Content = confirmText,
                                IsDefault = true,
                                MinWidth = 100
                            }
                        }
                    }
                }
            }
        };

        var buttons = (StackPanel)((StackPanel)dialog.Content!).Children[1];
        var confirm = (Button)buttons.Children[1];
        var accepted = false;
        confirm.Click += (_, _) =>
        {
            accepted = true;
            dialog.Close(true);
        };

        if (owner is null)
        {
            var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.Closed += (_, _) => closed.TrySetResult(accepted);
            dialog.Show();
            return await closed.Task;
        }

        return await dialog.ShowDialog<bool>(owner);
    }
}
