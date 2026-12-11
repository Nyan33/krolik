using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace krolik
{
    public sealed class WorkRow
    {
        public Dictionary<string, object> Data { get; set; }
        public string Summary { get; set; }
        public override string ToString() => Summary;
    }

    public sealed class PayoutReport
    {
        public List<Dictionary<string, object>> Rows { get; set; }
        public decimal Total { get; set; }
        public string Start { get; set; }
        public string End { get; set; }
    }

    public class WorkspaceWindow : Window
    {
        private readonly StackPanel moduleBar = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        private readonly ComboBox modules = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBox search = new TextBox { Width = 280, MaxLength = 50, Margin = new Thickness(0, 0, 8, 0) };
        private readonly DatePicker start = new DatePicker { SelectedDate = new DateTime(DateTime.Today.Year, 1, 1), Width = 190, Margin = new Thickness(0, 0, 8, 0) };
        private readonly DatePicker end = new DatePicker { SelectedDate = DateTime.Today, Width = 190, Margin = new Thickness(0, 0, 8, 0) };
        private readonly ListBox list = new ListBox { Margin = new Thickness(0, 12, 0, 0) };
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        private readonly WrapPanel filters = new WrapPanel();
        private readonly WrapPanel actions = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        private readonly ComboBox agentFilter = new ComboBox { Width = 200 };
        private readonly ComboBox typeFilter = new ComboBox { Width = 200 };
        private readonly ComboBox stateFilter = new ComboBox { Width = 170, ItemsSource = new[] { "Все состояния", "Действует", "Завершён", "Ожидает начала" }, SelectedIndex = 0 };
        private readonly DatePicker stateDate = new DatePicker { Width = 190, SelectedDate = DateTime.Today };
        private readonly ComboBox payoutFilter = new ComboBox { Width = 200, ItemsSource = new[] { "Все случаи", "С выплатой", "Без выплаты" }, SelectedIndex = 0 };
        private readonly List<Button> selectionActions = new List<Button>();
        private Button exportButton;
        private Button deleteButton;
        private readonly TextBlock heading = UiTheme.Title("");
        private readonly Dictionary<string, string> modes = new Dictionary<string, string>();
        private readonly int? clientId;
        private readonly int? contractId;
        private readonly string clientName;
        private int? selectedRecordId;
        private readonly string contractNumber;
        private bool busy;
        private string mode;
        private List<WorkRow> displayed = new List<WorkRow>();

        public WorkspaceWindow(string initial, int? client, int? contract, string selectedClientName, int? selectedRecord)
            : this(initial, client, contract, selectedClientName, selectedRecord, null) { }

        public WorkspaceWindow(string initial = "contracts", int? client = null, int? contract = null, string selectedClientName = null, int? selectedRecord = null, string selectedContractNumber = null)
        {
            clientId = client;
            contractId = contract;
            clientName = selectedClientName;
            selectedRecordId = selectedRecord;
            contractNumber = selectedContractNumber;
            mode = initial;
            Title = "Страховая компания - Рабочие разделы";
            Width = 1060; Height = 760; MinWidth = 800; MinHeight = 560;
            Language = System.Windows.Markup.XmlLanguage.GetLanguage("ru-RU");
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Style = (Style)Application.Current.FindResource(typeof(Window));

            var root = new Grid { Margin = new Thickness(24) };
            for (int i = 0; i < 6; i++) root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Content = root;

            var session = App.Api.Session;
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12), LastChildFill = false };
            var back = new Button { Content = "Назад", IsCancel = true };
            back.Click += (s, e) => Close();
            DockPanel.SetDock(back, Dock.Left);
            header.Children.Add(back);
            if (session != null)
            {
                var account = new TextBlock
                {
                    Text = session.Login + " · " + UserSession.RoleName(session.Role),
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = UiTheme.Brush("ThemeMuted")
                };
                DockPanel.SetDock(account, Dock.Right);
                header.Children.Add(account);
            }
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            heading.Margin = new Thickness(0, 0, 0, 14);
            Grid.SetRow(heading, 1);
            root.Children.Add(heading);

            modes.Add("Договоры", "contracts");
            modes.Add("Страховые случаи", "insurance-cases");
            if (session != null && session.IsStaff)
            {
                modes.Add("Агенты", "agents");
                modes.Add("Виды страхования", "insurance-types");
                modes.Add("Отчёт о выплатах", "reports/payouts");
                if (session.IsAdmin) modes.Add("Пользователи", "users");
            }
            if (!modes.ContainsValue(mode)) mode = "contracts";
            modules.ItemsSource = modes.Keys;
            modules.SelectedItem = modes.First(x => x.Value == mode).Key;
            var moduleLabel = new TextBlock { Text = "Раздел", Style = UiTheme.Style("FieldLabel") };
            AutomationProperties.SetLabeledBy(modules, moduleLabel);
            moduleBar.Children.Add(moduleLabel);
            moduleBar.Children.Add(modules);
            Grid.SetRow(moduleBar, 2);
            root.Children.Add(moduleBar);

            Grid.SetRow(filters, 3); root.Children.Add(filters);
            Grid.SetRow(actions, 4); root.Children.Add(actions);
            Grid.SetRow(status, 5); root.Children.Add(status);
            Grid.SetRow(list, 6); root.Children.Add(list);

            FormatList(list);
            list.SelectionChanged += (s, e) => UpdateSelectionActions();
            list.MouseDoubleClick += async (s, e) =>
            {
                if (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is ListBoxItem)
                    await OpenSelected();
            };
            list.KeyDown += async (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter)
                {
                    e.Handled = true;
                    await OpenSelected();
                }
            };
            agentFilter.ItemsSource = new[] { new Choice { Id = 0, Name = "Все агенты" } }; agentFilter.SelectedIndex = 0;
            typeFilter.ItemsSource = new[] { new Choice { Id = 0, Name = "Все виды страхования" } }; typeFilter.SelectedIndex = 0;
            search.KeyDown += async (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) await Reload(); };
            modules.SelectionChanged += async (sender, args) =>
            {
                if (modules.SelectedItem == null) return;
                mode = modes[(string)modules.SelectedItem];
                Configure();
                await Reload();
            };
            Configure();
            Loaded += async (sender, args) =>
            {
                if (App.Api.Session != null && App.Api.Session.IsStaff && !contractId.HasValue)
                    await LoadFilterChoices();
                await Reload();
            };
        }

        public static void FormatList(ListBox target)
        {
            target.ItemContainerStyle = new Style(typeof(ListBoxItem), UiTheme.Style("RecordListItemStyle"));
            target.ItemContainerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(14)));
            target.ItemContainerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            var template = new DataTemplate();
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Summary"));
            text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            template.VisualTree = text; target.ItemTemplate = template;
        }

        private Button Button(string caption, RoutedEventHandler action)
        {
            var button = new Button { Content = caption, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 8, 10) };
            if (caption == "Добавить") button.Style = UiTheme.Style("PrimaryButton");
            if (caption == "Удалить") button.Style = UiTheme.Style("DangerButton");
            button.Click += action; return button;
        }

        private bool CanModifyCurrentMode()
        {
            var session = App.Api.Session;
            if (session == null || !session.IsStaff) return false;
            if (mode == "reports/payouts") return false;
            if (mode == "agents" || mode == "insurance-types" || mode == "users") return session.IsAdmin;
            return true;
        }

        private void Configure()
        {
            selectionActions.Clear();
            exportButton = null;
            deleteButton = null;
            filters.Children.Clear(); actions.Children.Clear(); list.ItemsSource = null;
            displayed.Clear();
            bool hasContext = clientId.HasValue || contractId.HasValue;
            moduleBar.Visibility = modules.Visibility = hasContext ? Visibility.Collapsed : Visibility.Visible;
            heading.Text = mode == "contracts" && clientId.HasValue ? "Договоры клиента: " + (clientName ?? ("№ " + clientId.Value))
                : mode == "insurance-cases" && contractId.HasValue ? "Страховые случаи договора № " + (contractNumber ?? contractId.Value.ToString())
                : modes.First(x => x.Value == mode).Key;
            Title = "Страховая компания - " + heading.Text;
            bool isStaff = App.Api.Session != null && App.Api.Session.IsStaff;

            if (mode == "contracts")
            {
                Field("Точный номер договора", search);
                if (isStaff) { Field("Агент", agentFilter); Field("Вид страхования", typeFilter); }
                Field("Состояние договора", stateFilter); Field("На дату", stateDate);
            }
            if (mode == "insurance-cases") Field("Наличие выплаты", payoutFilter);
            if (mode == "contracts" || mode == "insurance-cases" || mode == "reports/payouts")
                SelectionButton("Открыть", async (s, e) => await OpenSelected());

            if (mode == "reports/payouts")
            {
                Field("Дата выплаты с", start); Field("Дата выплаты по", end);
                exportButton = Button("Сохранить CSV", Export);
                exportButton.IsEnabled = false;
                actions.Children.Add(exportButton);
            }
            else if (CanModifyCurrentMode())
            {
                actions.Children.Add(Button("Добавить", async (s, e) => await Edit(false)));
                SelectionButton("Изменить", async (s, e) => await Edit(true));
                bool canDeleteMode = App.Api.Session.IsAdmin
                    ? mode != "users"
                    : mode == "insurance-cases";
                if (canDeleteMode)
                {
                    deleteButton = Button("Удалить", Delete);
                    selectionActions.Add(deleteButton);
                    actions.Children.Add(deleteButton);
                }
            }
            if (mode == "contracts") SelectionButton("Случаи договора", OpenCases);
            if (mode == "insurance-cases" || mode == "reports/payouts") SelectionButton("К договору", OpenContract);
            if (isStaff && (mode == "contracts" || mode == "insurance-cases" || mode == "reports/payouts"))
                SelectionButton("Карточка клиента", OpenClientCard);

            bool hasFilters = mode == "contracts" || mode == "insurance-cases" || mode == "reports/payouts";
            filters.Children.Add(Button(hasFilters ? "Применить" : "Обновить", async (s, e) => await Reload()));
            if (mode == "contracts" || mode == "insurance-cases") filters.Children.Add(Button("Сбросить фильтры", async (s, e) =>
            {
                search.Clear(); agentFilter.SelectedIndex = typeFilter.SelectedIndex = stateFilter.SelectedIndex = payoutFilter.SelectedIndex = 0;
                stateDate.SelectedDate = DateTime.Today; await Reload();
            }));
            UpdateSelectionActions();
        }

        private void Field(string label, Control control)
        {
            var oldParent = control.Parent as Panel;
            if (oldParent != null) oldParent.Children.Remove(control);
            var field = new StackPanel { Margin = new Thickness(0, 0, 12, 10) };
            field.Children.Add(new TextBlock { Text = label, Style = UiTheme.Style("FieldLabel") });
            field.Children.Add(control); filters.Children.Add(field);
        }

        private void SelectionButton(string caption, RoutedEventHandler handler)
        {
            var button = Button(caption, handler); selectionActions.Add(button); actions.Children.Add(button);
        }

        private void UpdateSelectionActions()
        {
            var selectedRow = list.SelectedItem as WorkRow;
            bool selected = !busy && selectedRow != null;
            foreach (var button in selectionActions) button.IsEnabled = selected;
            if (deleteButton != null && selected && mode == "insurance-cases" && App.Api.Session != null && !App.Api.Session.IsAdmin)
            {
                decimal payout;
                bool hasPayout = (decimal.TryParse(V(selectedRow.Data, "PayoutAmount"), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out payout) && payout > 0)
                    || !string.IsNullOrEmpty(V(selectedRow.Data, "PaidOn"));
                deleteButton.IsEnabled = !hasPayout;
                deleteButton.ToolTip = hasPayout ? "Удаление выплаченного страхового случая доступно только администратору." : null;
            }
            else if (deleteButton != null)
            {
                deleteButton.ToolTip = null;
            }
            if (exportButton != null) exportButton.IsEnabled = !busy && displayed.Count > 0;
        }

        private void SetBusy(bool value)
        {
            busy = value;
            moduleBar.IsEnabled = !value;
            filters.IsEnabled = !value;
            actions.IsEnabled = !value;
            list.IsEnabled = !value;
            UpdateSelectionActions();
        }

        private async Task LoadFilterChoices()
        {
            if (App.Api.Session == null || !App.Api.Session.IsStaff) return;
            int? currentAgent = (agentFilter.SelectedItem as Choice)?.Id;
            int? currentType = (typeFilter.SelectedItem as Choice)?.Id;
            SetBusy(true);
            try
            {
                var agents = await App.Api.RequestAsync<List<Dictionary<string, object>>>(HttpMethod.Get, "agents");
                var types = await App.Api.RequestAsync<List<Dictionary<string, object>>>(HttpMethod.Get, "insurance-types");
                var agentChoices = new[] { new Choice { Id = 0, Name = "Все агенты" } }
                    .Concat(agents.Select(x => new Choice { Id = Convert.ToInt32(x["AgentId"]), Name = V(x, "FullName") })).ToList();
                var typeChoices = new[] { new Choice { Id = 0, Name = "Все виды страхования" } }
                    .Concat(types.Select(x => new Choice { Id = Convert.ToInt32(x["InsuranceTypeId"]), Name = V(x, "Name") })).ToList();
                agentFilter.ItemsSource = agentChoices;
                typeFilter.ItemsSource = typeChoices;
                agentFilter.SelectedItem = agentChoices.FirstOrDefault(x => x.Id == (currentAgent ?? 0)) ?? agentChoices[0];
                typeFilter.SelectedItem = typeChoices.FirstOrDefault(x => x.Id == (currentType ?? 0)) ?? typeChoices[0];
            }
            catch (Exception error) { HandleError(error); }
            finally { SetBusy(false); }
        }

        private static bool TryParsePickerDate(DatePicker picker, out DateTime date)
        {
            string raw = (picker.Text ?? "").Trim();
            var ru = CultureInfo.GetCultureInfo("ru-RU");
            if (raw.Length == 0)
            {
                if (picker.SelectedDate.HasValue) { date = picker.SelectedDate.Value.Date; return true; }
                date = default(DateTime);
                return false;
            }
            if (DateTime.TryParseExact(raw, new[] { "dd.MM.yyyy", "d.M.yyyy" }, ru, DateTimeStyles.None, out date))
                return true;
            DateTime anyRu;
            if (picker.SelectedDate.HasValue
                && DateTime.TryParse(raw, ru, DateTimeStyles.None, out anyRu)
                && anyRu.Date == picker.SelectedDate.Value.Date)
            {
                date = picker.SelectedDate.Value.Date;
                return true;
            }
            return false;
        }

        private static DateTime ParsePickerDate(DatePicker picker, string errorMessage)
        {
            DateTime parsed;
            if (!TryParsePickerDate(picker, out parsed)) throw new Exception(errorMessage);
            picker.SelectedDate = parsed.Date;
            return parsed.Date;
        }

        private string RequestPath(out DateTime? activeStateDate)
        {
            activeStateDate = null;
            var query = new List<string>();
            if (mode == "contracts")
            {
                query.Add("number=" + Uri.EscapeDataString(search.Text.Trim()));
                var agent = agentFilter.SelectedItem as Choice; var type = typeFilter.SelectedItem as Choice;
                if (agent != null && agent.Id > 0) query.Add("agent_id=" + agent.Id);
                if (type != null && type.Id > 0) query.Add("insurance_type_id=" + type.Id);
                DateTime onDate = ParsePickerDate(stateDate, "Укажите дату для определения состояния договора в формате ДД.ММ.ГГГГ.");
                activeStateDate = onDate;
                query.Add("on_date=" + onDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                if (stateFilter.SelectedIndex > 0) query.Add("status=" + new[] { "", "active", "expired", "upcoming" }[stateFilter.SelectedIndex]);
            }
            if (mode == "insurance-cases")
            {
                if (contractId.HasValue) query.Add("contract_id=" + contractId.Value);
                if (payoutFilter.SelectedIndex > 0) query.Add("has_payout=" + (payoutFilter.SelectedIndex == 1 ? "true" : "false"));
            }
            if ((mode == "contracts" || mode == "insurance-cases") && clientId.HasValue) query.Add("client_id=" + clientId.Value);
            return mode + (query.Count > 0 ? "?" + string.Join("&", query) : "");
        }

        private async Task Reload()
        {
            if (App.Api.Session == null || busy) return;
            var selected = list.SelectedItem as WorkRow;
            int? restoreId = selected == null ? selectedRecordId : Convert.ToInt32(selected.Data[Key(mode)]);
            selectedRecordId = null;
            SetBusy(true);
            status.Foreground = UiTheme.Brush("ThemeMuted");
            status.Text = "Загрузка...";
            try
            {
                List<Dictionary<string, object>> values;
                DateTime? activeStateDate = null;
                var ru = CultureInfo.GetCultureInfo("ru-RU");
                if (mode == "reports/payouts")
                {
                    DateTime startDate = ParsePickerDate(start, "Укажите дату начала периода в формате ДД.ММ.ГГГГ.");
                    DateTime endDate = ParsePickerDate(end, "Укажите дату окончания периода в формате ДД.ММ.ГГГГ.");
                    if (endDate < startDate) throw new Exception("Конец периода не может быть раньше начала.");
                    var report = await App.Api.RequestAsync<PayoutReport>(HttpMethod.Get,
                        "reports/payouts?start=" + startDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        + "&end=" + endDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    values = report.Rows;
                    status.Text = "Выплат: " + values.Count + ". Итого: " + report.Total.ToString("N2", ru) + " руб.";
                }
                else
                {
                    string path = RequestPath(out activeStateDate);
                    values = await App.Api.RequestAsync<List<Dictionary<string, object>>>(HttpMethod.Get, path);
                    string readOnlyHint = (mode == "insurance-types" || mode == "agents") && App.Api.Session != null && !App.Api.Session.IsAdmin
                        ? " (только просмотр)"
                        : "";
                    status.Text = values.Count == 0
                        ? (mode == "contracts" || mode == "insurance-cases"
                            ? "По заданным условиям записи не найдены. Измените или сбросьте фильтры."
                            : "В этом разделе пока нет записей." + readOnlyHint)
                        : "Записей: " + values.Count + readOnlyHint;
                }
                displayed = values.Select(x => new WorkRow { Data = x, Summary = Describe(mode, x, activeStateDate) }).ToList();
                list.ItemsSource = displayed;
                if (restoreId.HasValue)
                {
                    list.SelectedItem = displayed.FirstOrDefault(x => Convert.ToInt32(x.Data[Key(mode)]) == restoreId.Value);
                    if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
                }
            }
            catch (Exception error) { list.ItemsSource = null; displayed.Clear(); HandleError(error); }
            finally { SetBusy(false); }
        }

        private void HandleError(Exception error)
        {
            status.Foreground = UiTheme.Brush("ThemeError");
            status.Text = error.Message;
            if (UiTheme.HandleUnauthorized(this, error)) Close();
        }

        public static string V(Dictionary<string, object> row, string key)
        {
            object value; return row.TryGetValue(key, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        private static string Date(Dictionary<string, object> row, string key)
        {
            DateTime value;
            return DateTime.TryParse(V(row, key), CultureInfo.InvariantCulture, DateTimeStyles.None, out value)
                ? value.ToString("dd.MM.yyyy")
                : "—";
        }

        public static string Describe(string mode, Dictionary<string, object> row, DateTime? stateOnDate = null)
        {
            if (mode == "agents") return V(row, "FullName") + "\nТелефон: " + V(row, "Phone") + ". Договоров: " + V(row, "ContractsCount");
            if (mode == "insurance-types") return V(row, "Name");
            if (mode == "users")
            {
                string clientLabel = V(row, "ClientName");
                string clientIdValue = V(row, "ClientId");
                string clientPart = string.IsNullOrEmpty(clientLabel)
                    ? (string.IsNullOrEmpty(clientIdValue) ? "" : " · Клиент № " + clientIdValue)
                    : " · " + clientLabel;
                return V(row, "Login") + " · " + UserSession.RoleName(V(row, "Role")) + " · "
                    + (Convert.ToBoolean(row["IsActive"]) ? "Активен" : "Заблокирован") + clientPart;
            }
            if (mode == "contracts")
            {
                string statusText = V(row, "Status");
                if (stateOnDate.HasValue && stateOnDate.Value.Date != DateTime.Today)
                    statusText += " (на " + stateOnDate.Value.ToString("dd.MM.yyyy") + ")";
                return "Договор " + V(row, "Number") + " · " + statusText + "\n" + V(row, "ClientName") + " · " + V(row, "TypeName")
                    + "\nАгент: " + V(row, "AgentName") + "\nСрок: " + Date(row, "StartsOn") + " - " + Date(row, "EndsOn")
                    + ". Страховая сумма: " + Money(row, "CoverageAmount") + " руб.";
            }
            return "Договор " + V(row, "ContractNumber") + " · " + V(row, "ClientName") + "\nСобытие: " + Date(row, "OccurredOn") + ". " + V(row, "Description")
                + (string.IsNullOrEmpty(V(row, "PaidOn")) ? "\nВыплата не произведена." : "\nВыплата: " + Money(row, "PayoutAmount") + " руб. Дата выплаты: " + Date(row, "PaidOn"));
        }

        private static string Money(Dictionary<string, object> row, string key)
        {
            decimal amount;
            return decimal.TryParse(V(row, key), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out amount)
                ? amount.ToString("N2", CultureInfo.GetCultureInfo("ru-RU")) : V(row, key);
        }

        private static string Key(string mode)
        {
            return mode == "agents" ? "AgentId" : mode == "insurance-types" ? "InsuranceTypeId" : mode == "contracts" ? "ContractId" : mode == "users" ? "UserId" : "InsuranceCaseId";
        }

        private string DeletePrompt(Dictionary<string, object> row)
        {
            if (mode == "contracts") return "Удалить договор № " + V(row, "Number") + "?";
            if (mode == "insurance-cases") return "Удалить страховой случай по договору № " + V(row, "ContractNumber") + "?";
            if (mode == "agents") return "Удалить агента " + V(row, "FullName") + "?";
            if (mode == "insurance-types") return "Удалить вид страхования “" + V(row, "Name") + "”?";
            return "Удалить выбранную запись?";
        }

        private async Task Edit(bool existing)
        {
            if (busy || !CanModifyCurrentMode()) return;
            var row = existing ? list.SelectedItem as WorkRow : null;
            if (existing && row == null)
            {
                status.Foreground = UiTheme.Brush("ThemeError");
                status.Text = "Выберите запись.";
                return;
            }
            SetBusy(true);
            try
            {
                var editor = await RecordEditor.Create(mode, row == null ? null : row.Data, clientId, contractId);
                editor.Owner = this;
                bool changed = editor.ShowDialog() == true;
                if (editor.SessionExpired || App.Api.Session == null) { App.Api.Session = null; Close(); return; }
                SetBusy(false);
                if (changed)
                {
                    if (mode == "agents" || mode == "insurance-types") await LoadFilterChoices();
                    await Reload();
                }
            }
            catch (Exception error) { HandleError(error); }
            finally { SetBusy(false); }
        }

        private async void Delete(object sender, RoutedEventArgs e)
        {
            if (busy || !CanModifyCurrentMode()) return;
            var row = list.SelectedItem as WorkRow;
            if (row == null)
            {
                status.Foreground = UiTheme.Brush("ThemeError");
                status.Text = "Выберите запись.";
                return;
            }
            if (!UiTheme.ConfirmDelete(this, DeletePrompt(row.Data))) return;
            SetBusy(true);
            try
            {
                await App.Api.RequestAsync<object>(HttpMethod.Delete, mode + "/" + V(row.Data, Key(mode)));
                SetBusy(false);
                if (mode == "agents" || mode == "insurance-types") await LoadFilterChoices();
                await Reload();
            }
            catch (Exception error) { HandleError(error); }
            finally { SetBusy(false); }
        }

        private async void OpenCases(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            var row = list.SelectedItem as WorkRow;
            if (row == null)
            {
                status.Foreground = UiTheme.Brush("ThemeError");
                status.Text = "Выберите договор.";
                return;
            }
            RecordNavigation.OpenCases(this, Convert.ToInt32(row.Data["ClientId"]), Convert.ToInt32(row.Data["ContractId"]), V(row.Data, "ClientName"), V(row.Data, "Number"));
            if (RecordNavigation.IsLeaving(this)) return;
            if (App.Api.Session == null) { Close(); return; }
            if (App.Api.Session.IsStaff) await Reload();
        }

        private async void OpenContract(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            var row = list.SelectedItem as WorkRow;
            if (row == null) return;
            RecordNavigation.OpenRecord(this, "contracts", Convert.ToInt32(row.Data["ContractId"]));
            if (RecordNavigation.IsLeaving(this)) return;
            if (App.Api.Session == null) { Close(); return; }
            if (App.Api.Session.IsStaff) await Reload();
        }

        public bool IsCaseListFor(int id) => mode == "insurance-cases" && contractId == id;

        private async Task OpenSelected()
        {
            if (busy) return;
            var row = list.SelectedItem as WorkRow;
            if (row == null) return;
            if (mode == "contracts" || mode == "insurance-cases" || mode == "reports/payouts")
            {
                string resource = mode == "reports/payouts" ? "insurance-cases" : mode;
                DateTime? refDate = mode == "contracts" ? stateDate.SelectedDate : null;
                RecordNavigation.OpenRecord(this, resource, Convert.ToInt32(row.Data[Key(resource)]), refDate);
                if (RecordNavigation.IsLeaving(this)) return;
                if (App.Api.Session == null) { Close(); return; }
                if (App.Api.Session.IsStaff) await Reload();
                return;
            }
            if (CanModifyCurrentMode()) await Edit(true);
        }

        private async void OpenClientCard(object sender, RoutedEventArgs e)
        {
            if (busy || App.Api.Session == null || !App.Api.Session.IsStaff) return;
            var row = list.SelectedItem as WorkRow;
            if (row == null) return;
            RecordNavigation.OpenClientCard(this, Convert.ToInt32(row.Data["ClientId"]));
            if (RecordNavigation.IsLeaving(this)) return;
            if (App.Api.Session == null) { Close(); return; }
            await Reload();
        }

        private static string CsvCell(string raw)
        {
            string value = raw ?? "";
            if (value.Length > 0 && (value[0] == '=' || value[0] == '+' || value[0] == '-' || value[0] == '@'))
                value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        private void Export(object sender, RoutedEventArgs e)
        {
            if (displayed.Count == 0) return;
            var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "Выплаты.csv" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                var ru = CultureInfo.GetCultureInfo("ru-RU");
                string[] fields = { "ClientName", "ContractNumber", "OccurredOn", "PaidOn", "Description", "PayoutAmount" };
                var lines = new List<string> { "Клиент;Договор;Дата события;Дата выплаты;Описание;Сумма" };
                decimal total = 0;
                foreach (var row in displayed)
                {
                    var cells = new List<string>();
                    foreach (string field in fields)
                    {
                        string val = V(row.Data, field);
                        if (field == "OccurredOn" || field == "PaidOn")
                        {
                            DateTime dt;
                            if (DateTime.TryParse(val, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                                val = dt.ToString("dd.MM.yyyy");
                        }
                        else if (field == "PayoutAmount")
                        {
                            decimal amount;
                            if (decimal.TryParse(val, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out amount))
                            {
                                total += amount;
                                val = amount.ToString("F2", ru);
                            }
                        }
                        cells.Add(CsvCell(val));
                    }
                    lines.Add(string.Join(";", cells));
                }
                string period = start.SelectedDate.HasValue && end.SelectedDate.HasValue
                    ? start.SelectedDate.Value.ToString("dd.MM.yyyy") + " - " + end.SelectedDate.Value.ToString("dd.MM.yyyy")
                    : "";
                lines.Add(string.Join(";", new[] { CsvCell("Итого"), CsvCell(period), CsvCell(""), CsvCell(""), CsvCell(""), CsvCell(total.ToString("F2", ru)) }));
                System.IO.File.WriteAllLines(dialog.FileName, lines, new UTF8Encoding(true));
                status.Foreground = UiTheme.Brush("ThemeMuted");
                status.Text = "Отчёт сохранён: " + dialog.FileName;
            }
            catch (Exception error)
            {
                status.Foreground = UiTheme.Brush("ThemeError");
                status.Text = error.Message;
            }
        }
    }

    public sealed class Choice
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public override string ToString() => Name;
    }

    public sealed class RoleChoice
    {
        public string Code { get; set; }
        public string Name { get; set; }
    }

    public sealed class RecordEditor : Window
    {
        private readonly StackPanel panel = new StackPanel();
        private readonly StackPanel footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        private readonly Dictionary<string, Control> fields = new Dictionary<string, Control>();
        private readonly Dictionary<int, Tuple<DateTime, DateTime>> contractRanges = new Dictionary<int, Tuple<DateTime, DateTime>>();
        private readonly TextBlock error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), Foreground = UiTheme.Brush("ThemeError") };
        private readonly FormFeedback feedback;
        private readonly string mode;
        private readonly Dictionary<string, object> original;
        private bool saving;
        public bool SessionExpired { get; private set; }

        private RecordEditor(string resource, Dictionary<string, object> value)
        {
            mode = resource; original = value;
            var names = new Dictionary<string, string[]> {
                {"contracts", new[] {"Новый договор", "Изменение договора"}},
                {"insurance-cases", new[] {"Новый страховой случай", "Изменение страхового случая"}},
                {"agents", new[] {"Новый агент", "Изменение агента"}},
                {"insurance-types", new[] {"Новый вид страхования", "Изменение вида страхования"}},
                {"users", new[] {"Новая учётная запись", "Изменение пользователя"}} };
            Title = names[resource][value == null ? 0 : 1];
            if (value != null && resource == "contracts") Title += " № " + WorkspaceWindow.V(value, "Number");
            if (value != null && resource == "insurance-cases") Title += " по договору № " + WorkspaceWindow.V(value, "ContractNumber");
            Width = 520; Height = 730; MinWidth = 440; MinHeight = 420;
            Style = (Style)Application.Current.FindResource(typeof(Window));
            Language = System.Windows.Markup.XmlLanguage.GetLanguage("ru-RU");
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            var root = new Grid { Margin = new Thickness(24) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var title = UiTheme.Title(Title);
            title.Margin = new Thickness(0, 0, 0, 8);
            var headerPanel = new StackPanel();
            headerPanel.Children.Add(title);
            headerPanel.Children.Add(new TextBlock
            {
                Text = "Необязательные поля помечены отдельно; остальные поля обязательны.",
                Foreground = UiTheme.Brush("ThemeMuted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });
            root.Children.Add(headerPanel);
            var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
            Grid.SetRow(scroll, 1); root.Children.Add(scroll);
            Grid.SetRow(footer, 2); root.Children.Add(footer); footer.Children.Add(error);
            Content = root;
            Title = "Страховая компания - " + Title;
            feedback = new FormFeedback(error);
            Closing += (s, e) => { if (saving) e.Cancel = true; };
            Loaded += (s, e) =>
            {
                var first = fields.Values.FirstOrDefault(x => x.IsEnabled);
                if (first != null) first.Focus();
            };
        }

        private void Add(string key, string label, Control input, bool withFieldLabel = true)
        {
            fields.Add(key, input); input.Margin = new Thickness(0, 0, 0, 12);
            if (withFieldLabel) panel.Children.Add(new TextBlock { Text = label, Style = UiTheme.Style("FieldLabel") });
            panel.Children.Add(input);
            AutomationProperties.SetName(input, label);
            feedback.Register(input, panel);
        }

        private string Old(string key, string fallback = "") => original == null ? fallback : WorkspaceWindow.V(original, key);

        private void Text(string key, string label, int length = 100, string fallback = "", bool multiline = false)
        {
            var box = new TextBox { Text = Old(key, fallback), MaxLength = length };
            if (multiline)
            {
                box.TextWrapping = TextWrapping.Wrap;
                box.MinHeight = 72;
                box.VerticalContentAlignment = VerticalAlignment.Top;
                box.AcceptsReturn = true;
            }
            Add(key, label, box);
        }

        private DatePicker Day(string key, string label, bool optional = false, DateTime? defaultDate = null, bool noFuture = false)
        {
            DateTime parsed;
            var picker = new DatePicker
            {
                SelectedDate = DateTime.TryParse(Old(key), CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)
                    ? parsed
                    : (original == null && !optional ? defaultDate ?? DateTime.Today : (DateTime?)null)
            };
            if (noFuture) picker.DisplayDateEnd = DateTime.Today;
            picker.DateValidationError += (s, e) =>
            {
                e.ThrowException = false;
                feedback.SetError(picker, "Введите дату в формате ДД.ММ.ГГГГ.");
            };
            Add(key, label, picker);
            return picker;
        }

        private async Task<ComboBox> Lookup(string key, string label, string path, string id, string name, int? initial = null, bool optional = false, HashSet<int> excludeIds = null)
        {
            var rows = await App.Api.RequestAsync<List<Dictionary<string, object>>>(HttpMethod.Get, path);
            int current; if (!int.TryParse(Old(key), out current)) current = initial ?? 0;
            var choices = new List<Choice>();
            foreach (var row in rows)
            {
                int rowId = Convert.ToInt32(row[id]);
                if (excludeIds != null && excludeIds.Contains(rowId) && rowId != current) continue;
                string display;
                if (path == "clients")
                {
                    display = (WorkspaceWindow.V(row, "LastName") + " " + WorkspaceWindow.V(row, "FirstName") + " " + WorkspaceWindow.V(row, "MiddleName")).Trim()
                        + " · " + DisplayDate(WorkspaceWindow.V(row, "BirthDate"));
                }
                else if (path.StartsWith("contracts"))
                {
                    DateTime sOn, eOn;
                    if (DateTime.TryParse(WorkspaceWindow.V(row, "StartsOn"), CultureInfo.InvariantCulture, DateTimeStyles.None, out sOn)
                        && DateTime.TryParse(WorkspaceWindow.V(row, "EndsOn"), CultureInfo.InvariantCulture, DateTimeStyles.None, out eOn))
                    {
                        contractRanges[rowId] = Tuple.Create(sOn.Date, eOn.Date);
                    }
                    display = "№ " + WorkspaceWindow.V(row, "Number") + " · " + WorkspaceWindow.V(row, "ClientName")
                        + " (" + DisplayDate(WorkspaceWindow.V(row, "StartsOn")) + " - " + DisplayDate(WorkspaceWindow.V(row, "EndsOn")) + ")";
                }
                else
                {
                    display = WorkspaceWindow.V(row, name);
                }
                choices.Add(new Choice { Id = rowId, Name = display });
            }
            if (optional) choices.Insert(0, new Choice { Id = 0, Name = "Не выбран" });
            var input = new ComboBox { ItemsSource = choices, MinWidth = 280 };
            input.SelectedItem = choices.FirstOrDefault(x => x.Id == current);
            Add(key, label, input);
            return input;
        }

        public static async Task<RecordEditor> Create(string mode, Dictionary<string, object> value, int? clientId, int? contractId)
        {
            var window = new RecordEditor(mode, value);
            if (mode == "agents")
            {
                window.Text("LastName", "Фамилия", 50); window.Text("FirstName", "Имя", 50);
                window.Text("MiddleName", "Отчество (при наличии)", 50); window.Text("Phone", "Телефон", 25);
                window.fields["Phone"].ToolTip = "Российский номер, например +7 (999) 123-45-67 или 89991234567";
            }
            if (mode == "insurance-types") window.Text("Name", "Название вида страхования", 100);
            if (mode == "contracts")
            {
                window.Text("Number", "Номер договора", 50);
                var clientCombo = await window.Lookup("ClientId", "Клиент", "clients", "ClientId", "LastName", clientId);
                if (value == null && clientId.HasValue && clientCombo.SelectedItem != null)
                {
                    clientCombo.IsEnabled = false;
                    clientCombo.ToolTip = "Договор создаётся для выбранного клиента.";
                }
                await window.Lookup("AgentId", "Агент", "agents", "AgentId", "FullName");
                await window.Lookup("InsuranceTypeId", "Вид страхования", "insurance-types", "InsuranceTypeId", "Name");
                window.Day("SignedOn", "Дата заключения"); window.Day("StartsOn", "Начало действия");
                window.Day("EndsOn", "Окончание действия", false, DateTime.Today.AddYears(1));
                window.Text("CoverageAmount", "Страховая сумма, руб.", 30, "");
            }
            if (mode == "insurance-cases")
            {
                string contractPath = value == null && clientId.HasValue ? "contracts?client_id=" + clientId.Value : "contracts";
                var contractCombo = await window.Lookup("ContractId", "Договор", contractPath, "ContractId", "Number", contractId);
                if (value == null && contractId.HasValue && contractCombo.SelectedItem != null)
                {
                    contractCombo.IsEnabled = false;
                    contractCombo.ToolTip = "Страховой случай создаётся для выбранного договора.";
                }
                DateTime defaultOccurred = DateTime.Today;
                if (value == null && contractId.HasValue && window.contractRanges.ContainsKey(contractId.Value))
                {
                    var range = window.contractRanges[contractId.Value];
                    DateTime maxAllowed = range.Item2 < DateTime.Today ? range.Item2 : DateTime.Today;
                    if (defaultOccurred > maxAllowed) defaultOccurred = maxAllowed;
                    if (defaultOccurred < range.Item1) defaultOccurred = range.Item1;
                }
                window.Day("OccurredOn", "Дата страхового события", false, defaultOccurred, true);
                window.Text("Description", "Описание события", 1000, "", true);
                window.Text("PayoutAmount", "Сумма произведённой выплаты, руб.", 30, "0");
                window.Day("PaidOn", "Дата выплаты (если произведена)", true, null, true);
            }
            if (mode == "users")
            {
                var existingUsers = await App.Api.RequestAsync<List<Dictionary<string, object>>>(HttpMethod.Get, "users");
                int editingUserId = value == null ? 0 : Convert.ToInt32(value["UserId"]);
                var usedClients = new HashSet<int>();
                foreach (var u in existingUsers)
                {
                    string cidText = WorkspaceWindow.V(u, "ClientId");
                    int cid;
                    if (int.TryParse(cidText, out cid) && Convert.ToInt32(u["UserId"]) != editingUserId)
                        usedClients.Add(cid);
                }
                window.Text("Login", "Логин", 64);
                window.Add("Password", value == null ? "Пароль (от 8 символов)" : "Новый пароль (пусто — сохранить прежний)", new PasswordBox { MaxLength = 1024 });
                var roleCombo = new ComboBox
                {
                    ItemsSource = new[] {
                        new RoleChoice { Code = "Admin", Name = "Администратор" },
                        new RoleChoice { Code = "Operator", Name = "Оператор" },
                        new RoleChoice { Code = "Client", Name = "Клиент" }
                    },
                    DisplayMemberPath = "Name",
                    SelectedValuePath = "Code",
                    SelectedValue = window.Old("Role", "Operator")
                };
                window.Add("Role", "Роль", roleCombo);
                var clientInput = await window.Lookup("ClientId", "Карточка клиента (для клиентской учётной записи)", "clients", "ClientId", "LastName", null, true, usedClients);
                Action updateClientLink = () =>
                {
                    bool isClient = (roleCombo.SelectedItem as RoleChoice)?.Code == "Client";
                    clientInput.IsEnabled = isClient;
                    if (!isClient) clientInput.SelectedIndex = 0;
                };
                roleCombo.SelectionChanged += (sender, args) => updateClientLink();
                updateClientLink();
                var activeCheck = new CheckBox { Content = "Доступ разрешён", IsChecked = value == null || Convert.ToBoolean(value["IsActive"]) };
                window.Add("IsActive", "Доступ разрешён", activeCheck, false);
                if (value != null && App.Api.Session != null && editingUserId == App.Api.Session.UserId)
                {
                    roleCombo.IsEnabled = false;
                    activeCheck.IsEnabled = false;
                    string selfHint = "Нельзя изменить собственную роль или отключить свою учётную запись.";
                    roleCombo.ToolTip = selfHint;
                    activeCheck.ToolTip = selfHint;
                }
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var save = new Button { Content = "Сохранить", IsDefault = true, Style = UiTheme.Style("PrimaryButton"), Margin = new Thickness(0, 0, 8, 0) }; save.Click += window.Save;
            buttons.Children.Add(save); buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true });
            window.footer.Children.Add(buttons);
            return window;
        }

        private static string DisplayDate(string value)
        {
            DateTime date;
            return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out date) ? date.ToString("dd.MM.yyyy") : value;
        }

        private Dictionary<string, object> ValidateInput()
        {
            feedback.Reset();
            var data = new Dictionary<string, object>();
            foreach (var field in fields)
            {
                var input = field.Value;
                if (input is PasswordBox)
                {
                    string password = ((PasswordBox)input).Password;
                    if (password.Length == 0 && original == null) feedback.SetError(input, "Задайте пароль от 8 символов.");
                    else if (password.Length > 0 && string.IsNullOrWhiteSpace(password)) feedback.SetError(input, "Пароль не может состоять только из пробелов.");
                    else if (password.Length > 0 && password.Length < 8) feedback.SetError(input, "Пароль должен содержать не менее 8 символов.");
                    else if (password.Length > 0) data[field.Key] = password;
                }
                else if (input is TextBox)
                {
                    string text = ((TextBox)input).Text.Trim();
                    if (field.Key == "CoverageAmount" || field.Key == "PayoutAmount")
                    {
                        string normalized = text.Replace(" ", "").Replace("\u00A0", "").Replace(',', '.');
                        decimal amount;
                        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amount))
                            feedback.SetError(input, "Введите сумму числом, например 15000,50.");
                        else if (amount < 0 || (field.Key == "CoverageAmount" && amount == 0))
                            feedback.SetError(input, field.Key == "CoverageAmount" ? "Страховая сумма должна быть больше нуля." : "Сумма выплаты не может быть отрицательной.");
                        else if (amount > 9999999999999999.99m)
                            feedback.SetError(input, "Сумма превышает допустимый предел.");
                        else if (decimal.Round(amount, 2) != amount) feedback.SetError(input, "Укажите не более двух знаков после запятой.");
                        else data[field.Key] = amount;
                    }
                    else if (field.Key == "Phone")
                    {
                        string normalizedPhone;
                        if (text.Length == 0) feedback.SetError(input, "Заполните это поле.");
                        else if (!InputRules.TryNormalizeRussianPhone(text, out normalizedPhone))
                            feedback.SetError(input, "Укажите российский номер телефона из 10 или 11 цифр, например +7 (999) 123-45-67.");
                        else
                        {
                            ((TextBox)input).Text = normalizedPhone;
                            data[field.Key] = normalizedPhone;
                        }
                    }
                    else if (text.Length == 0 && field.Key != "MiddleName") feedback.SetError(input, "Заполните это поле.");
                    else data[field.Key] = text.Length == 0 ? null : text;
                }
                else if (input is DatePicker)
                {
                    var picker = (DatePicker)input;
                    string raw = (picker.Text ?? "").Trim();
                    var ru = CultureInfo.GetCultureInfo("ru-RU");
                    DateTime date, anyRu;
                    if (raw.Length == 0 && !picker.SelectedDate.HasValue && field.Key == "PaidOn") data[field.Key] = null;
                    else if (raw.Length == 0 && picker.SelectedDate.HasValue) data[field.Key] = picker.SelectedDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    else if (DateTime.TryParseExact(raw, new[] { "dd.MM.yyyy", "d.M.yyyy" }, ru, DateTimeStyles.None, out date))
                    {
                        picker.SelectedDate = date.Date;
                        data[field.Key] = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    }
                    else if (picker.SelectedDate.HasValue && DateTime.TryParse(raw, ru, DateTimeStyles.None, out anyRu) && anyRu.Date == picker.SelectedDate.Value.Date)
                    {
                        data[field.Key] = picker.SelectedDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    }
                    else feedback.SetError(input, "Укажите дату в формате ДД.ММ.ГГГГ.");
                }
                else if (input is ComboBox)
                {
                    if (field.Key == "Role") data[field.Key] = (((ComboBox)input).SelectedItem as RoleChoice)?.Code;
                    else
                    {
                        var choice = ((ComboBox)input).SelectedItem as Choice;
                        bool optional = field.Key == "ClientId" && mode == "users" && !input.IsEnabled;
                        if (optional) data[field.Key] = null;
                        else if (choice == null || choice.Id == 0) feedback.SetError(input, "Выберите значение из списка.");
                        else data[field.Key] = choice.Id;
                    }
                }
                else if (input is CheckBox) data[field.Key] = ((CheckBox)input).IsChecked == true;
            }
            if (mode == "contracts")
            {
                if (data.ContainsKey("SignedOn") && data.ContainsKey("StartsOn") && String.CompareOrdinal((string)data["StartsOn"], (string)data["SignedOn"]) < 0)
                    feedback.SetError(fields["StartsOn"], "Начало действия не может быть раньше даты заключения.");
                if (data.ContainsKey("StartsOn") && data.ContainsKey("EndsOn") && String.CompareOrdinal((string)data["EndsOn"], (string)data["StartsOn"]) < 0)
                    feedback.SetError(fields["EndsOn"], "Окончание действия не может быть раньше начала.");
            }
            if (mode == "insurance-cases")
            {
                string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                foreach (string key in new[] { "OccurredOn", "PaidOn" })
                    if (data.ContainsKey(key) && data[key] != null && String.CompareOrdinal((string)data[key], today) > 0)
                        feedback.SetError(fields[key], "Дата не может быть в будущем.");
                if (data.ContainsKey("ContractId") && data.ContainsKey("OccurredOn"))
                {
                    int cid = (int)data["ContractId"];
                    Tuple<DateTime, DateTime> range;
                    DateTime occurred;
                    if (contractRanges.TryGetValue(cid, out range)
                        && DateTime.TryParseExact((string)data["OccurredOn"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out occurred))
                    {
                        if (occurred.Date < range.Item1 || occurred.Date > range.Item2)
                            feedback.SetError(fields["OccurredOn"], "Дата события должна входить в срок договора (" + range.Item1.ToString("dd.MM.yyyy") + " - " + range.Item2.ToString("dd.MM.yyyy") + ").");
                    }
                }
                if (data.ContainsKey("OccurredOn") && data.ContainsKey("PaidOn") && data["PaidOn"] != null && String.CompareOrdinal((string)data["PaidOn"], (string)data["OccurredOn"]) < 0)
                    feedback.SetError(fields["PaidOn"], "Дата выплаты не может быть раньше события.");
                if (data.ContainsKey("PayoutAmount") && data.ContainsKey("PaidOn"))
                {
                    bool paid = (decimal)data["PayoutAmount"] > 0;
                    if (paid && data["PaidOn"] == null) feedback.SetError(fields["PaidOn"], "Укажите дату произведённой выплаты.");
                    if (!paid && data["PaidOn"] != null) feedback.SetError(fields["PayoutAmount"], "Для заполненной даты выплаты укажите положительную сумму.");
                }
            }
            return feedback.ShowErrors() ? null : data;
        }

        private async void Save(object sender, RoutedEventArgs e)
        {
            if (saving) return;
            var data = ValidateInput();
            if (data == null) return;
            try
            {
                string key = mode == "agents" ? "AgentId" : mode == "insurance-types" ? "InsuranceTypeId" : mode == "contracts" ? "ContractId" : mode == "users" ? "UserId" : "InsuranceCaseId";
                string path = mode + (original == null ? "" : "/" + WorkspaceWindow.V(original, key));
                saving = true; panel.IsEnabled = false; footer.IsEnabled = false;
                error.Foreground = UiTheme.Brush("ThemeMuted");
                error.Text = "Сохранение...";
                await App.Api.RequestAsync<object>(original == null ? HttpMethod.Post : HttpMethod.Put, path, data);
                saving = false; DialogResult = true;
            }
            catch (Exception exception)
            {
                error.Foreground = UiTheme.Brush("ThemeError");
                error.Text = exception.Message;
                if (UiTheme.HandleUnauthorized(this, exception))
                {
                    SessionExpired = true; saving = false; DialogResult = false;
                }
            }
            finally { saving = false; panel.IsEnabled = true; footer.IsEnabled = true; }
        }
    }
}
