using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using iNKORE.UI.WPF.Modern.Controls;

namespace FeverLauncherClient.Common
{
    /// <summary>
    /// Small helpers that show information / confirmations as iNKORE
    /// ContentDialogs instead of classic MessageBox windows.
    /// </summary>
    public static class AppDialog
    {
        public static async Task ShowMessageAsync(string title, string message)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = BuildContent(message, null),
                CloseButtonText = "确定"
            };

            await ShowCoreAsync(dialog).ConfigureAwait(true);
        }

        public static async Task ShowDetailsAsync(
            string title,
            string message,
            IReadOnlyList<string> details)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = BuildContent(message, details),
                CloseButtonText = "确定"
            };

            await ShowCoreAsync(dialog).ConfigureAwait(true);
        }

        public static async Task<bool> ConfirmAsync(
            string title,
            string message,
            string primaryText = "确定",
            string closeText = "取消")
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = BuildContent(message, null),
                PrimaryButtonText = primaryText,
                CloseButtonText = closeText,
                DefaultButton = ContentDialogButton.Close
            };

            ContentDialogResult result = await ShowCoreAsync(dialog).ConfigureAwait(true);
            return result == ContentDialogResult.Primary;
        }

        private static Task<ContentDialogResult> ShowCoreAsync(ContentDialog dialog)
        {
            Window owner = Application.Current == null ? null : Application.Current.MainWindow;
            return owner == null ? dialog.ShowAsync() : dialog.ShowAsync(owner);
        }

        private static FrameworkElement BuildContent(string message, IReadOnlyList<string> details)
        {
            var panel = new StackPanel { MaxWidth = 640 };

            if (!string.IsNullOrEmpty(message))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            if (details != null && details.Count > 0)
            {
                var items = new ItemsControl { ItemsSource = details };

                var factory = new FrameworkElementFactory(typeof(TextBlock));
                factory.SetBinding(TextBlock.TextProperty, new Binding());
                factory.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Consolas"));
                factory.SetValue(TextBlock.FontSizeProperty, 11.0);
                factory.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
                items.ItemTemplate = new DataTemplate { VisualTree = factory };

                var scroll = new ScrollViewer
                {
                    Content = items,
                    MaxHeight = 240,
                    Margin = new Thickness(0, 10, 0, 0),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
                };

                panel.Children.Add(scroll);
            }

            return panel;
        }
    }
}
