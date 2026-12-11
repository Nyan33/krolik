using System;
using System.Net;
using System.Windows;

namespace krolik
{
    public partial class MainWindow : Window
    {
        private bool closing;

        public MainWindow()
        {
            InitializeComponent();
            Loaded += (sender, args) => LoginBox.Focus();
            Closing += (sender, args) => closing = true;
        }

        private async void Login_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(LoginBox.Text) || PasswordBox.Password.Length == 0)
            {
                StatusText.Foreground = UiTheme.Brush("ThemeError");
                StatusText.Text = "Введите логин и пароль.";
                return;
            }
            LoginButton.IsEnabled = false;
            StatusText.Foreground = UiTheme.Brush("ThemeMuted");
            StatusText.Text = "Вход...";
            try
            {
                var session = await App.Api.LoginAsync(LoginBox.Text.Trim(), PasswordBox.Password);
                if (closing) return;
                App.Api.Session = session;
                PasswordBox.Clear();
                Window next = session.IsClient && session.ClientId.HasValue
                    ? (Window)new ClientCardWindow(session.ClientId.Value, true)
                    : new ClientsWindow();
                next.Show();
                Close();
            }
            catch (Exception error)
            {
                if (closing) return;
                StatusText.Foreground = UiTheme.Brush("ThemeError");
                StatusText.Text = error.Message;
                var apiError = error as ApiException;
                if (apiError != null && apiError.StatusCode == HttpStatusCode.Unauthorized)
                    PasswordBox.Clear();
            }
            finally { LoginButton.IsEnabled = true; }
        }
    }
}
