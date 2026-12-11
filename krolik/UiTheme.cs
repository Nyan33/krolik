using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace krolik
{
    public static class UiTheme
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public static void DarkTitleBar(Window window)
        {
            try
            {
                int enabled = 1;
                var handle = new WindowInteropHelper(window).Handle;
                if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
                    DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        public static Style Style(string key) => (Style)Application.Current.FindResource(key);
        public static Style StyleForWindow() => (Style)Application.Current.FindResource(typeof(Window));
        public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
        public static TextBlock Title(string text) => new TextBlock { Text = text, Style = Style("PageTitle") };
        public static bool ConfirmDelete(Window owner, string message, string title = "Удаление") => new NoticeWindow(owner, message, title, true).ShowDialog() == true;
        public static void Message(Window owner, string message, string title) => new NoticeWindow(owner, message, title, false).ShowDialog();
        public static bool HandleUnauthorized(Window window, Exception error, bool showDialog = true)
        {
            var apiError = error as ApiException;
            if (apiError == null || apiError.StatusCode != System.Net.HttpStatusCode.Unauthorized) return false;
            if (showDialog && App.Api.Session != null) Message(window, error.Message, "Вход в систему");
            App.Api.Session = null;
            return true;
        }
    }

    public sealed class NoticeWindow : Window
    {
        public NoticeWindow(Window owner, string message, string title, bool confirmDelete)
        {
            Owner = owner; Title = title;
            Style = (Style)Application.Current.FindResource(typeof(Window));
            Width = 480; SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            var panel = new StackPanel { Margin = new Thickness(24) };
            Content = panel;
            panel.Children.Add(UiTheme.Title(title));
            panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,24) });
            var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            if (confirmDelete)
            {
                actions.Children.Add(new Button { Content = "Отмена", IsCancel = true, IsDefault = true, Margin = new Thickness(0,0,8,0) });
                var confirm = new Button { Content = "Удалить", Style = UiTheme.Style("DangerButton") };
                confirm.Click += (s,e) => DialogResult = true; actions.Children.Add(confirm);
            }
            else
            {
                var close = new Button { Content = "Понятно", IsDefault = true, IsCancel = true, Style = UiTheme.Style("PrimaryButton") };
                close.Click += (s,e) => Close(); actions.Children.Add(close);
            }
            panel.Children.Add(actions);
        }
    }
}
