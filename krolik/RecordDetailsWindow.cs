using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace krolik
{
    public static class RecordNavigation
    {
        private static readonly DependencyProperty LeavingProperty = DependencyProperty.RegisterAttached(
            "Leaving", typeof(bool), typeof(RecordNavigation), new PropertyMetadata(false));
        public static bool IsLeaving(Window window) => (bool)window.GetValue(LeavingProperty);

        private static void ReturnTo(Window source, Window target)
        {
            var closing = new List<Window>();
            for (var window = source; window != target; window = window.Owner) closing.Add(window);
            foreach (var window in closing) window.SetValue(LeavingProperty, true);
            foreach (var window in closing) window.Close();
            target.Activate();
        }

        public static void OpenRecord(Window source, string resource, int id, DateTime? referenceDate = null)
        {
            for (var window = source; window != null; window = window.Owner)
            {
                var existing = window as RecordDetailsWindow;
                if (existing != null && existing.Resource == resource && existing.RecordId == id)
                {
                    if (existing != source) ReturnTo(source, existing);
                    return;
                }
            }
            new RecordDetailsWindow(resource, id, referenceDate) { Owner = source }.ShowDialog();
        }

        public static void OpenCases(Window source, int clientId, int contractId, string clientName, string number)
        {
            for (var window = source.Owner; window != null; window = window.Owner)
            {
                var existing = window as WorkspaceWindow;
                if (existing != null && existing.IsCaseListFor(contractId)) { ReturnTo(source, existing); return; }
            }
            new WorkspaceWindow("insurance-cases", clientId, contractId, clientName, null, number) { Owner = source }.ShowDialog();
        }

        public static void OpenClientCard(Window source, int clientId)
        {
            for (var window = source; window != null; window = window.Owner)
            {
                var existing = window as ClientCardWindow;
                if (existing != null && existing.ClientId == clientId)
                {
                    if (existing != source) ReturnTo(source, existing);
                    return;
                }
            }
            new ClientCardWindow(clientId) { Owner = source }.ShowDialog();
        }
    }

    public sealed class RecordDetailsWindow : Window
    {
        public string Resource { get; }
        public int RecordId { get; }
        private readonly DateTime? referenceDate;
        private readonly TextBlock heading = UiTheme.Title("");
        private readonly StackPanel values = new StackPanel();
        private readonly DockPanel headerPanel = new DockPanel { Margin = new Thickness(0, 0, 0, 12), LastChildFill = false };
        private readonly WrapPanel actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        private Dictionary<string, object> record;
        private bool busy;

        public RecordDetailsWindow(string resource, int id, DateTime? stateDate = null)
        {
            Resource = resource; RecordId = id; referenceDate = stateDate;
            string caption = resource == "contracts" ? "Договор" : "Страховой случай";
            Title = "Страховая компания - " + caption;
            Width = 760; Height = 720; MinWidth = 540; MinHeight = 440;
            Style = UiTheme.StyleForWindow();
            Language = System.Windows.Markup.XmlLanguage.GetLanguage("ru-RU");
            WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
            var root = new Grid { Margin = new Thickness(24) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Content = root;
            var back = new Button { Content = "Назад", IsCancel = true };
            back.Click += (s, e) => Close();
            headerPanel.Children.Add(back);
            root.Children.Add(headerPanel);
            heading.Text = caption; heading.Margin = new Thickness(0, 0, 0, 14);
            Grid.SetRow(heading, 1); root.Children.Add(heading);
            Grid.SetRow(actions, 2); root.Children.Add(actions);
            var scroll = new ScrollViewer { Content = values, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetRow(scroll, 3); root.Children.Add(scroll);
            Grid.SetRow(status, 4); root.Children.Add(status);
            Loaded += async (s, e) => await Reload();
        }

        private Button Action(string caption, RoutedEventHandler handler)
        {
            var button = new Button { Content = caption, Margin = new Thickness(0, 0, 8, 8) };
            button.Click += handler; actions.Children.Add(button); return button;
        }

        private void Field(string label, string value)
        {
            values.Children.Add(new TextBlock { Text = label, Style = UiTheme.Style("FieldLabel") });
            values.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(value) ? "Не указано" : value,
                FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        }

        private string V(string key) => WorkspaceWindow.V(record, key);
        private string Day(string key)
        {
            DateTime date;
            return DateTime.TryParse(V(key), CultureInfo.InvariantCulture, DateTimeStyles.None, out date) ? date.ToString("dd.MM.yyyy") : "Не указана";
        }
        private string Money(string key) => Convert.ToDecimal(record[key], CultureInfo.InvariantCulture).ToString("N2", CultureInfo.GetCultureInfo("ru-RU")) + " руб.";

        private void Populate()
        {
            values.Children.Clear(); actions.Children.Clear();
            bool contract = Resource == "contracts";
            bool isStaff = App.Api.Session != null && App.Api.Session.IsStaff;
            bool isAdmin = App.Api.Session != null && App.Api.Session.IsAdmin;
            bool paidCase = !contract && (Convert.ToDecimal(record["PayoutAmount"], CultureInfo.InvariantCulture) > 0 || !string.IsNullOrEmpty(V("PaidOn")));
            heading.Text = contract ? "Договор № " + V("Number") : "Страховой случай по договору № " + V("ContractNumber");
            Title = "Страховая компания - " + heading.Text;
            Action("Обновить", async (s, e) => await Reload());
            if (isStaff)
            {
                Action("Изменить", async (s, e) => await Edit());
                if (isAdmin || (!contract && !paidCase))
                {
                    var del = Action("Удалить", async (s, e) => await Delete());
                    del.Style = UiTheme.Style("DangerButton");
                }
            }
            if (contract) Action("Случаи договора", async (s, e) =>
            {
                RecordNavigation.OpenCases(this, Convert.ToInt32(record["ClientId"]), RecordId, V("ClientName"), V("Number"));
                if (RecordNavigation.IsLeaving(this)) return;
                if (App.Api.Session == null) { Close(); return; }
                if (App.Api.Session.IsStaff) await Reload();
            });
            else Action("К договору", async (s, e) =>
            {
                RecordNavigation.OpenRecord(this, "contracts", Convert.ToInt32(record["ContractId"]));
                if (RecordNavigation.IsLeaving(this)) return;
                if (App.Api.Session == null) { Close(); return; }
                if (App.Api.Session.IsStaff) await Reload();
            });
            if (isStaff) Action("Карточка клиента", async (s, e) =>
            {
                RecordNavigation.OpenClientCard(this, Convert.ToInt32(record["ClientId"]));
                if (RecordNavigation.IsLeaving(this)) return;
                if (App.Api.Session == null) { Close(); return; }
                if (App.Api.Session.IsStaff) await Reload();
            });
            Field("Клиент", V("ClientName"));
            if (contract)
            {
                Field("Состояние на " + (referenceDate ?? DateTime.Today).ToString("dd.MM.yyyy"), V("Status"));
                Field("Агент", V("AgentName")); Field("Вид страхования", V("TypeName"));
                Field("Дата заключения", Day("SignedOn")); Field("Начало действия", Day("StartsOn"));
                Field("Окончание действия", Day("EndsOn")); Field("Страховая сумма", Money("CoverageAmount"));
            }
            else
            {
                Field("Дата события", Day("OccurredOn")); Field("Описание события", V("Description"));
                bool paid = Convert.ToDecimal(record["PayoutAmount"], CultureInfo.InvariantCulture) > 0;
                Field("Выплата", paid ? Money("PayoutAmount") : "Выплата пока не внесена");
                if (paid) Field("Дата выплаты", Day("PaidOn"));
            }
        }

        private async Task Reload()
        {
            if (busy || RecordNavigation.IsLeaving(this) || App.Api.Session == null) return;
            busy = true; actions.IsEnabled = false; status.Foreground = UiTheme.Brush("ThemeMuted"); status.Text = "Загрузка...";
            try
            {
                string path = Resource + "/" + RecordId;
                if (Resource == "contracts" && referenceDate.HasValue)
                    path += "?on_date=" + referenceDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                record = await App.Api.RequestAsync<Dictionary<string, object>>(HttpMethod.Get, path);
                Populate();
                status.Text = App.Api.Session != null && App.Api.Session.IsStaff
                    ? "Для редактирования нажмите “Изменить”."
                    : "Запись доступна только для просмотра.";
            }
            catch (Exception error)
            {
                values.Children.Clear(); actions.Children.Clear();
                Action("Повторить", async (s, e) => await Reload());
                status.Foreground = UiTheme.Brush("ThemeError"); status.Text = error.Message;
                if (UiTheme.HandleUnauthorized(this, error)) Close();
            }
            finally { busy = false; actions.IsEnabled = true; }
        }

        private async Task Edit()
        {
            if (record == null || busy || App.Api.Session == null || !App.Api.Session.IsStaff) return;
            busy = true; actions.IsEnabled = false;
            try
            {
                var editor = await RecordEditor.Create(Resource, record, Convert.ToInt32(record["ClientId"]),
                    Resource == "contracts" ? RecordId : Convert.ToInt32(record["ContractId"]));
                editor.Owner = this;
                bool changed = editor.ShowDialog() == true;
                if (editor.SessionExpired || App.Api.Session == null) { App.Api.Session = null; Close(); return; }
                busy = false;
                if (changed) await Reload();
            }
            catch (Exception error)
            {
                status.Foreground = UiTheme.Brush("ThemeError"); status.Text = error.Message;
                if (UiTheme.HandleUnauthorized(this, error)) Close();
            }
            finally { busy = false; actions.IsEnabled = true; }
        }

        private async Task Delete()
        {
            if (record == null || busy || App.Api.Session == null || !App.Api.Session.IsStaff) return;
            bool paidCase = Resource == "insurance-cases"
                && (Convert.ToDecimal(record["PayoutAmount"], CultureInfo.InvariantCulture) > 0 || !string.IsNullOrEmpty(V("PaidOn")));
            if ((Resource == "contracts" || paidCase) && !App.Api.Session.IsAdmin) return;
            string prompt = Resource == "contracts"
                ? "Удалить договор № " + V("Number") + "?"
                : "Удалить страховой случай по договору № " + V("ContractNumber") + "?";
            if (!UiTheme.ConfirmDelete(this, prompt)) return;
            busy = true; actions.IsEnabled = false;
            try
            {
                await App.Api.RequestAsync<object>(HttpMethod.Delete, Resource + "/" + RecordId);
                Close();
            }
            catch (Exception error)
            {
                status.Foreground = UiTheme.Brush("ThemeError"); status.Text = error.Message;
                if (UiTheme.HandleUnauthorized(this, error)) Close();
            }
            finally { busy = false; actions.IsEnabled = true; }
        }
    }
}
