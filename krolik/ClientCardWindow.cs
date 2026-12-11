using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace krolik
{
    public sealed class ClientCardWindow : Window
    {
        private readonly int clientId;
        private readonly bool isRoot;
        private ClientData client;
        private bool busy;
        private bool hasContracts;
        private bool closedByUser;
        private bool returningToLogin;
        private readonly Grid root = new Grid { Margin = new Thickness(24) };
        private readonly WrapPanel toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        private readonly Button editButton;
        private readonly Button addContractButton;
        private readonly Button deleteButton;
        private readonly Button addCaseButton;
        private readonly Button logoutButton;
        private readonly TextBlock details = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        private readonly TextBlock totals = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12), FontWeight = FontWeights.SemiBold };
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        private readonly TabControl tabs = new TabControl();
        private readonly ListBox contracts = new ListBox();
        private readonly ListBox cases = new ListBox();
        private readonly ListBox payouts = new ListBox();
        private readonly Dictionary<ListBox, TextBlock> emptyMessages = new Dictionary<ListBox, TextBlock>();
        private readonly Dictionary<ListBox, Button> openButtons = new Dictionary<ListBox, Button>();

        public int ClientId => clientId;

        public ClientCardWindow(int selectedClientId, bool isRootWindow = false)
        {
            clientId = selectedClientId;
            isRoot = isRootWindow;
            Title = isRoot ? "Страховая компания - Мои данные" : "Страховая компания - Карточка клиента";
            Width = 1000; Height = 820; MinWidth = 760; MinHeight = 560;
            Language = System.Windows.Markup.XmlLanguage.GetLanguage("ru-RU");
            Style = (Style)Application.Current.FindResource(typeof(Window));
            WindowStartupLocation = isRoot ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            ShowInTaskbar = isRoot;

            for (int i = 0; i < 6; i++) root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Content = root;

            var session = App.Api.Session;
            bool isStaff = session != null && session.IsStaff;

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12), LastChildFill = false };
            if (isRoot && session != null)
            {
                header.Children.Add(new TextBlock
                {
                    Text = session.Login + " · " + UserSession.RoleName(session.Role),
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiTheme.Brush("ThemeMuted")
                });
                logoutButton = new Button { Content = "Выйти" };
                logoutButton.Click += async (s, e) => await LogoutAsync();
                DockPanel.SetDock(logoutButton, Dock.Right);
                header.Children.Add(logoutButton);
            }
            else
            {
                var back = new Button { Content = "Назад", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Left };
                back.Click += (s, e) => Close();
                header.Children.Add(back);
            }
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            var title = UiTheme.Title(isRoot ? "Мои данные" : "Карточка клиента");
            title.Margin = new Thickness(0, 0, 0, 14);
            Grid.SetRow(title, 1);
            root.Children.Add(title);

            toolbar.Children.Add(Action("Обновить", async (s, e) => await Reload()));
            if (isRoot)
            {
                toolbar.Children.Add(Action("Поиск по договорам и случаям", async (s, e) =>
                {
                    if (busy) return;
                    new WorkspaceWindow("contracts") { Owner = this }.ShowDialog();
                    if (App.Api.Session == null) ReturnToLogin();
                }));
            }
            if (isStaff)
            {
                editButton = Action("Изменить данные", async (s, e) =>
                {
                    if (client == null || busy) return;
                    var editor = new ClientEditorWindow(client) { Owner = this };
                    bool? changed = editor.ShowDialog();
                    if (editor.SessionExpired || App.Api.Session == null) { App.Api.Session = null; Close(); return; }
                    if (changed == true) await Reload();
                });
                editButton.IsEnabled = false;
                toolbar.Children.Add(editButton);

                addContractButton = Action("Добавить договор", async (s, e) => await AddRelated("contracts"));
                addContractButton.Style = UiTheme.Style("PrimaryButton");
                addContractButton.IsEnabled = false;
                toolbar.Children.Add(addContractButton);

                if (session.IsAdmin)
                {
                    deleteButton = Action("Удалить клиента", async (s, e) => await DeleteClient());
                    deleteButton.Style = UiTheme.Style("DangerButton");
                    deleteButton.IsEnabled = false;
                    toolbar.Children.Add(deleteButton);
                }
            }
            Grid.SetRow(toolbar, 2);
            root.Children.Add(toolbar);

            Grid.SetRow(details, 3);
            root.Children.Add(details);
            Grid.SetRow(totals, 4);
            root.Children.Add(totals);
            Grid.SetRow(status, 5);
            root.Children.Add(status);

            AddTab("Договоры", contracts, false);
            addCaseButton = AddTab("Страховые случаи", cases, true, isStaff);
            AddTab("Выплаты", payouts, true);
            Grid.SetRow(tabs, 6);
            root.Children.Add(tabs);

            Closing += (s, e) => { if (!returningToLogin) closedByUser = true; };
            Loaded += async (s, e) => await Reload();
        }

        private Button Action(string caption, RoutedEventHandler handler)
        {
            var button = new Button { Content = caption, Margin = new Thickness(0, 0, 8, 8) };
            button.Click += handler;
            return button;
        }

        private Button AddTab(string title, ListBox list, bool isCase, bool allowAddCase = false)
        {
            WorkspaceWindow.FormatList(list);
            var panel = new Grid { Margin = new Thickness(12) };
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var tabTop = new StackPanel();
            var tabButtons = new WrapPanel();
            var open = Action(isCase ? "Открыть случай" : "Открыть договор", async (s, e) => await OpenRecord(list, isCase));
            open.IsEnabled = false;
            open.Visibility = Visibility.Collapsed;
            openButtons.Add(list, open);
            tabButtons.Children.Add(open);

            Button addCase = null;
            if (allowAddCase)
            {
                addCase = Action("Добавить случай", async (s, e) => await AddRelated("insurance-cases"));
                addCase.Style = UiTheme.Style("PrimaryButton");
                addCase.IsEnabled = false;
                tabButtons.Children.Add(addCase);
            }
            tabTop.Children.Add(tabButtons);

            var empty = new TextBlock
            {
                Text = title == "Выплаты" ? "Выплат пока нет." : title == "Договоры" ? "Договоров пока нет." : "Страховых случаев пока нет.",
                Margin = new Thickness(0, 8, 0, 0),
                Visibility = Visibility.Collapsed
            };
            emptyMessages.Add(list, empty);
            tabTop.Children.Add(empty);
            Grid.SetRow(tabTop, 0);
            panel.Children.Add(tabTop);

            list.SelectionChanged += (s, e) => open.IsEnabled = list.SelectedItem is WorkRow;
            list.MouseDoubleClick += async (s, e) =>
            {
                if (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is ListBoxItem)
                    await OpenRecord(list, isCase);
            };
            list.KeyDown += async (s, e) =>
            {
                if (e.Key == Key.Enter && list.SelectedItem is WorkRow)
                {
                    e.Handled = true;
                    await OpenRecord(list, isCase);
                }
            };
            Grid.SetRow(list, 1);
            panel.Children.Add(list);
            tabs.Items.Add(new TabItem { Header = title, Content = panel });
            return addCase;
        }

        private async Task AddRelated(string resource)
        {
            if (busy || client == null) return;
            SetBusy(true);
            try
            {
                var editor = await RecordEditor.Create(resource, null, clientId, null);
                editor.Owner = this;
                bool? changed = editor.ShowDialog();
                if (editor.SessionExpired || App.Api.Session == null)
                {
                    App.Api.Session = null;
                    if (isRoot) ReturnToLogin(); else Close();
                    return;
                }
                SetBusy(false);
                if (changed == true) await Reload();
            }
            catch (Exception error)
            {
                status.Foreground = UiTheme.Brush("ThemeError");
                status.Text = error.Message;
                if (UiTheme.HandleUnauthorized(this, error))
                {
                    if (isRoot) ReturnToLogin(); else Close();
                }
            }
            finally { SetBusy(false); }
        }

        private async Task DeleteClient()
        {
            if (busy || client == null || App.Api.Session == null || !App.Api.Session.IsAdmin) return;
            if (!UiTheme.ConfirmDelete(this, "Удалить клиента " + client.FullName + "?", "Удаление клиента")) return;
            SetBusy(true);
            try
            {
                await App.Api.DeleteClientAsync(clientId);
                Close();
            }
            catch (Exception error)
            {
                status.Foreground = UiTheme.Brush("ThemeError");
                status.Text = error.Message;
                if (UiTheme.HandleUnauthorized(this, error)) Close();
            }
            finally { SetBusy(false); }
        }

        private async Task OpenRecord(ListBox list, bool isCase)
        {
            var row = list.SelectedItem as WorkRow;
            if (row == null || busy) return;
            RecordNavigation.OpenRecord(this, isCase ? "insurance-cases" : "contracts", Convert.ToInt32(row.Data[isCase ? "InsuranceCaseId" : "ContractId"]));
            if (RecordNavigation.IsLeaving(this)) return;
            if (App.Api.Session == null)
            {
                if (isRoot) ReturnToLogin(); else Close();
                return;
            }
            if (App.Api.Session.IsStaff) await Reload();
        }

        private void SetBusy(bool value)
        {
            busy = value;
            toolbar.IsEnabled = !value;
            tabs.IsEnabled = !value;
            if (logoutButton != null) logoutButton.IsEnabled = !value;
            if (!value) UpdateStaffButtons();
        }

        private void UpdateStaffButtons()
        {
            bool hasClient = client != null;
            if (editButton != null) editButton.IsEnabled = hasClient;
            if (addContractButton != null) addContractButton.IsEnabled = hasClient;
            if (deleteButton != null) deleteButton.IsEnabled = hasClient;
            if (addCaseButton != null) addCaseButton.IsEnabled = hasClient && hasContracts;
        }

        private void ReturnToLogin()
        {
            App.Api.Session = null;
            if (closedByUser || returningToLogin) return;
            returningToLogin = true;
            new MainWindow().Show();
            Close();
        }

        private async Task LogoutAsync()
        {
            if (busy) return;
            SetBusy(true);
            try { await App.Api.LogoutAsync(); }
            catch (Exception) { /* Clear local access even when the server is unavailable. */ }
            finally { SetBusy(false); ReturnToLogin(); }
        }

        private async Task Reload()
        {
            if (busy || App.Api.Session == null || closedByUser) return;
            var selectedIds = new Dictionary<ListBox, int>();
            foreach (var list in emptyMessages.Keys)
            {
                var row = list.SelectedItem as WorkRow;
                if (row != null) selectedIds[list] = Convert.ToInt32(row.Data[list == contracts ? "ContractId" : "InsuranceCaseId"]);
            }
            SetBusy(true);
            status.Text = "Загрузка карточки...";
            status.Foreground = UiTheme.Brush("ThemeMuted");
            contracts.ItemsSource = cases.ItemsSource = payouts.ItemsSource = null;
            details.Text = totals.Text = "";
            foreach (var message in emptyMessages.Values) message.Visibility = Visibility.Collapsed;
            try
            {
                client = await App.Api.RequestAsync<ClientData>(HttpMethod.Get, "clients/" + clientId);
                var contractRows = await App.Api.RequestAsync<List<Dictionary<string, object>>>(HttpMethod.Get, "contracts?client_id=" + clientId);
                var caseRows = await App.Api.RequestAsync<List<Dictionary<string, object>>>(HttpMethod.Get, "insurance-cases?client_id=" + clientId);
                hasContracts = contractRows.Count > 0;
                var paid = caseRows.Where(x => Convert.ToDecimal(x["PayoutAmount"], CultureInfo.InvariantCulture) > 0).ToList();
                var ru = CultureInfo.GetCultureInfo("ru-RU");
                details.Text = client.FullName + "\nДата рождения: " + client.DisplayBirthDate + " · Телефон: " + client.Phone
                    + "\nПаспорт: " + client.PassportSeries + " " + client.PassportNumber + "\nАдрес: " + client.Address;
                totals.Text = "Договоров: " + contractRows.Count + " · Случаев: " + caseRows.Count + " · Выплат: " + paid.Count
                    + " · Выплачено: " + paid.Sum(x => Convert.ToDecimal(x["PayoutAmount"], CultureInfo.InvariantCulture)).ToString("N2", ru) + " руб.";
                contracts.ItemsSource = Rows("contracts", contractRows);
                cases.ItemsSource = Rows("insurance-cases", caseRows);
                payouts.ItemsSource = paid.Select(row => new WorkRow { Data = row, Summary = DescribePayout(row) }).ToList();
                foreach (var entry in selectedIds)
                    foreach (WorkRow row in entry.Key.Items)
                        if (Convert.ToInt32(row.Data[entry.Key == contracts ? "ContractId" : "InsuranceCaseId"]) == entry.Value) { entry.Key.SelectedItem = row; break; }
                status.Text = "Выберите запись и откройте её для просмотра или работы с ней.";
            }
            catch (Exception error)
            {
                status.Foreground = UiTheme.Brush("ThemeError");
                status.Text = error.Message;
                if (UiTheme.HandleUnauthorized(this, error))
                {
                    if (isRoot) ReturnToLogin(); else Close();
                }
            }
            finally
            {
                foreach (var entry in emptyMessages)
                {
                    entry.Value.Visibility = entry.Key.HasItems ? Visibility.Collapsed : Visibility.Visible;
                    entry.Key.Visibility = entry.Key.HasItems ? Visibility.Visible : Visibility.Collapsed;
                    openButtons[entry.Key].Visibility = entry.Key.HasItems ? Visibility.Visible : Visibility.Collapsed;
                }
                SetBusy(false);
            }
        }

        private static string DescribePayout(Dictionary<string, object> row)
        {
            var ru = CultureInfo.GetCultureInfo("ru-RU");
            decimal amount;
            string money = decimal.TryParse(WorkspaceWindow.V(row, "PayoutAmount"), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out amount)
                ? amount.ToString("N2", ru)
                : WorkspaceWindow.V(row, "PayoutAmount");
            DateTime paidDate;
            string paidOn = DateTime.TryParse(WorkspaceWindow.V(row, "PaidOn"), CultureInfo.InvariantCulture, DateTimeStyles.None, out paidDate)
                ? paidDate.ToString("dd.MM.yyyy")
                : "-";
            DateTime eventDate;
            string occurredOn = DateTime.TryParse(WorkspaceWindow.V(row, "OccurredOn"), CultureInfo.InvariantCulture, DateTimeStyles.None, out eventDate)
                ? eventDate.ToString("dd.MM.yyyy")
                : "-";
            return "Выплата: " + money + " руб. · Дата выплаты: " + paidOn
                + "\nДоговор " + WorkspaceWindow.V(row, "ContractNumber") + " · Событие: " + occurredOn + ". " + WorkspaceWindow.V(row, "Description");
        }

        private static List<WorkRow> Rows(string mode, List<Dictionary<string, object>> rows) =>
            rows.Select(row => new WorkRow { Data = row, Summary = WorkspaceWindow.Describe(mode, row) }).ToList();
    }
}
