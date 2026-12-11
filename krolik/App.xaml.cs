using System.Windows;

namespace krolik
{
    public partial class App : Application
    {
        public static ApiClient Api { get; } = new ApiClient();

        private void Window_Loaded(object sender, RoutedEventArgs e) => UiTheme.DarkTitleBar((Window)sender);

        protected override void OnExit(ExitEventArgs e)
        {
            Api.Dispose();
            base.OnExit(e);
        }
    }
}
