using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace krolik
{
    public partial class ClientsWindow : Window
    {
        private bool busy;
        private bool suppressModeChange;
        private bool closedByUser;
        private bool returningToLogin;

        public ClientsWindow()
        {
            InitializeComponent();
            SearchMode.SelectionChanged += async (sender, args) =>
            {
                bool byContract = SearchMode.SelectedIndex == 1;
                SearchLabel.Text = byContract ? "Точный номер договора" : "Часть фамилии, имени или отчества";
                SearchBox.ToolTip = SearchLabel.Text;
                SearchBox.MaxLength = byContract ? 50 : 150;
                bool hadText = !string.IsNullOrWhiteSpace(SearchBox.Text);
                SearchBox.Clear();
                if (!suppressModeChange && hadText) await ReloadAsync();
                SearchBox.Focus();
            };
            var session = App.Api.Session;
            AccountText.Text = session.Login + " · " + UserSession.RoleName(session.Role);
            ClientsList.SelectionChanged += (sender, args) => UpdateSelectionActions();
            UsersSectionButton.Visibility = session.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
            DeleteButton.Visibility = session.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
            if (!session.IsStaff)
            {
                Title = "Страховая компания - Мои данные";
                TitleText.Text = "Мои данные";
                ContractsSectionButton.Content = "Мои договоры и случаи";
                CasesSectionButton.Visibility = Visibility.Collapsed;
                AgentsSectionButton.Visibility = Visibility.Collapsed;
                TypesSectionButton.Visibility = Visibility.Collapsed;
                ReportSectionButton.Visibility = Visibility.Collapsed;
                SearchPanel.Visibility = Visibility.Collapsed;
                ClientCardButton.Content = "Моя карточка";
                AddButton.Visibility = Visibility.Collapsed;
                EditButton.Visibility = Visibility.Collapsed;
                DeleteButton.Visibility = Visibility.Collapsed;
            }
            Closing += (sender, args) => { if (!returningToLogin) closedByUser = true; };
            Loaded += async (sender, args) => await ReloadAsync();
        }

        private void UpdateSelectionActions()
        {
            bool selected = !busy && ClientsList.SelectedItem is ClientData;
            ClientCardButton.IsEnabled = selected;
            EditButton.IsEnabled = selected;
            DeleteButton.IsEnabled = selected;
        }

        private void SetBusy(bool value)
        {
            busy = value;
            SectionsPanel.IsEnabled = !value;
            SearchPanel.IsEnabled = !value;
            ActionsPanel.IsEnabled = !value;
            ClientsList.IsEnabled = !value;
            LogoutButton.IsEnabled = !value;
            UpdateSelectionActions();
        }

        private async Task ReloadAsync()
        {
            if (busy || App.Api.Session == null || closedByUser) return;
            SetBusy(true);
            StatusText.Foreground = UiTheme.Brush("ThemeMuted");
            StatusText.Text = "Загрузка...";
            int? selectedId = (ClientsList.SelectedItem as ClientData)?.ClientId;
            ClientsList.ItemsSource = null;
            try
            {
                List<ClientData> clients;
                if (!App.Api.Session.IsStaff)
                    clients = new List<ClientData> { await App.Api.GetMyClientAsync() };
                else clients = await App.Api.GetClientsAsync(
                    SearchMode.SelectedIndex == 0 ? SearchBox.Text.Trim() : "",
                    SearchMode.SelectedIndex == 1 ? SearchBox.Text.Trim() : "");
                ClientsList.ItemsSource = clients;
                if (!App.Api.Session.IsStaff && clients.Count > 0) ClientsList.SelectedIndex = 0;
                else if (selectedId.HasValue) ClientsList.SelectedItem = clients.Find(x => x.ClientId == selectedId.Value);
                if (clients.Count == 0)
                {
                    if (string.IsNullOrWhiteSpace(SearchBox.Text))
                        StatusText.Text = "Клиентов пока нет.";
                    else
                        StatusText.Text = SearchMode.SelectedIndex == 1
                            ? "Клиент не найден. Проверьте полный номер договора или сбросьте поиск."
                            : "Клиенты не найдены. Уточните ФИО или сбросьте поиск.";
                }
                else StatusText.Text = "Записей: " + clients.Count;
            }
            catch (Exception error) { HandleError(error); }
            finally { SetBusy(false); }
        }

        private void HandleError(Exception error)
        {
            StatusText.Foreground = UiTheme.Brush("ThemeError");
            StatusText.Text = error.Message;
            if (UiTheme.HandleUnauthorized(this, error)) ReturnToLogin();
        }

        private void ReturnToLogin()
        {
            App.Api.Session = null;
            if (closedByUser || returningToLogin) return;
            returningToLogin = true;
            new MainWindow().Show();
            Close();
        }

        private async void Search_Click(object sender, RoutedEventArgs e) => await ReloadAsync();

        private async void Section_Click(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            var section = (string)((Button)sender).Tag;
            new WorkspaceWindow(section) { Owner = this }.ShowDialog();
            if (App.Api.Session == null) { ReturnToLogin(); return; }
            if (App.Api.Session.IsStaff) await ReloadAsync();
        }

        private async void ClientCard_Click(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            var selected = ClientsList.SelectedItem as ClientData;
            if (selected == null)
            {
                StatusText.Foreground = UiTheme.Brush("ThemeError");
                StatusText.Text = "Выберите клиента.";
                return;
            }
            new ClientCardWindow(selected.ClientId) { Owner = this }.ShowDialog();
            if (App.Api.Session == null) { ReturnToLogin(); return; }
            if (App.Api.Session.IsStaff) await ReloadAsync();
        }

        private void ClientsList_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(ClientsList, e.OriginalSource as DependencyObject) is ListBoxItem)
                ClientCard_Click(sender, e);
        }

        private void ClientsList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && ClientsList.SelectedItem is ClientData)
            {
                e.Handled = true;
                ClientCard_Click(sender, e);
            }
        }

        private async void Search_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) await ReloadAsync();
        }

        private async void Reset_Click(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            suppressModeChange = true;
            try
            {
                SearchMode.SelectedIndex = 0;
                SearchBox.Clear();
            }
            finally { suppressModeChange = false; }
            await ReloadAsync();
        }

        private async void Add_Click(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            var editor = new ClientEditorWindow(null) { Owner = this };
            if (editor.ShowDialog() == true) await ReloadAsync();
            if (editor.SessionExpired || App.Api.Session == null) ReturnToLogin();
        }

        private async void Edit_Click(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            var selected = ClientsList.SelectedItem as ClientData;
            if (selected == null)
            {
                StatusText.Foreground = UiTheme.Brush("ThemeError");
                StatusText.Text = "Выберите клиента.";
                return;
            }
            var editor = new ClientEditorWindow(selected) { Owner = this };
            if (editor.ShowDialog() == true) await ReloadAsync();
            if (editor.SessionExpired || App.Api.Session == null) ReturnToLogin();
        }

        private async void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (busy || App.Api.Session == null || !App.Api.Session.IsAdmin) return;
            var selected = ClientsList.SelectedItem as ClientData;
            if (selected == null)
            {
                StatusText.Foreground = UiTheme.Brush("ThemeError");
                StatusText.Text = "Выберите клиента.";
                return;
            }
            if (!UiTheme.ConfirmDelete(this, "Удалить клиента " + selected.FullName + "?", "Удаление клиента")) return;
            SetBusy(true);
            try { await App.Api.DeleteClientAsync(selected.ClientId); }
            catch (Exception error) { HandleError(error); return; }
            finally { SetBusy(false); }
            await ReloadAsync();
        }

        private async void Logout_Click(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            SetBusy(true);
            try { await App.Api.LogoutAsync(); }
            catch (Exception) { /* Clear local access even when the server is unavailable. */ }
            finally { SetBusy(false); ReturnToLogin(); }
        }
    }
}
