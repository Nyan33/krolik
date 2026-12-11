using System;
using System.Globalization;
using System.Net;
using System.Windows;
using System.Windows.Controls;

namespace krolik
{
    public partial class ClientEditorWindow : Window
    {
        private readonly int? clientId;
        private bool saving;
        private readonly FormFeedback feedback;
        public bool SessionExpired { get; private set; }

        public ClientEditorWindow(ClientData value)
        {
            InitializeComponent();
            feedback = new FormFeedback(StatusText);
            foreach (var input in new Control[] { LastNameBox, FirstNameBox, BirthDatePicker, PassportSeriesBox, PassportNumberBox, AddressBox, PhoneBox })
                feedback.Register(input, FieldsPanel);
            BirthDatePicker.DisplayDateEnd = DateTime.Today;
            TitleText.Text = value == null ? "Новый клиент" : "Изменение клиента";
            Title = "Страховая компания - " + TitleText.Text;
            if (value != null)
            {
                clientId = value.ClientId;
                LastNameBox.Text = value.LastName;
                FirstNameBox.Text = value.FirstName;
                MiddleNameBox.Text = value.MiddleName;
                DateTime birthDate;
                if (DateTime.TryParseExact(value.BirthDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out birthDate))
                    BirthDatePicker.SelectedDate = birthDate;
                PassportSeriesBox.Text = value.PassportSeries;
                PassportNumberBox.Text = value.PassportNumber;
                AddressBox.Text = value.Address;
                PhoneBox.Text = value.Phone;
            }
            Loaded += (sender, args) => LastNameBox.Focus();
            Closing += (sender, args) => { if (saving) args.Cancel = true; };
        }

        private void BirthDate_ValidationError(object sender, DatePickerDateValidationErrorEventArgs e)
        {
            e.ThrowException = false;
            feedback?.SetError(BirthDatePicker, "Введите дату в формате ДД.ММ.ГГГГ.");
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            if (saving) return;
            feedback.Reset();
            foreach (var field in new TextBox[] { LastNameBox, FirstNameBox, PassportSeriesBox, PassportNumberBox, AddressBox, PhoneBox })
                if (string.IsNullOrWhiteSpace(field.Text)) feedback.SetError(field, "Заполните это поле.");
            string series = null, number = null, phone = null;
            if (!string.IsNullOrWhiteSpace(PassportSeriesBox.Text) && !InputRules.TryNormalizePassportPart(PassportSeriesBox.Text, 4, out series))
                feedback.SetError(PassportSeriesBox, "Серия паспорта должна состоять ровно из 4 цифр.");
            if (!string.IsNullOrWhiteSpace(PassportNumberBox.Text) && !InputRules.TryNormalizePassportPart(PassportNumberBox.Text, 6, out number))
                feedback.SetError(PassportNumberBox, "Номер паспорта должен состоять ровно из 6 цифр.");
            if (!string.IsNullOrWhiteSpace(PhoneBox.Text) && !InputRules.TryNormalizeRussianPhone(PhoneBox.Text, out phone))
                feedback.SetError(PhoneBox, "Укажите российский номер телефона из 10 или 11 цифр, например +7 (999) 123-45-67.");
            DateTime typedDate, anyRu;
            string rawDate = (BirthDatePicker.Text ?? "").Trim();
            var ru = CultureInfo.GetCultureInfo("ru-RU");
            bool validDate = DateTime.TryParseExact(rawDate, new[] { "dd.MM.yyyy", "d.M.yyyy" }, ru, DateTimeStyles.None, out typedDate);
            if (!validDate && BirthDatePicker.SelectedDate.HasValue && DateTime.TryParse(rawDate, ru, DateTimeStyles.None, out anyRu) && anyRu.Date == BirthDatePicker.SelectedDate.Value.Date)
            {
                typedDate = BirthDatePicker.SelectedDate.Value.Date;
                validDate = true;
            }
            if (!validDate)
                feedback.SetError(BirthDatePicker, "Укажите дату рождения в формате ДД.ММ.ГГГГ.");
            else if (typedDate.Date < new DateTime(1900, 1, 1))
                feedback.SetError(BirthDatePicker, "Укажите реальную дату рождения.");
            else if (typedDate.Date > DateTime.Today)
                feedback.SetError(BirthDatePicker, "Дата рождения не может быть в будущем.");
            else BirthDatePicker.SelectedDate = typedDate.Date;
            if (feedback.ShowErrors()) return;
            PassportSeriesBox.Text = series;
            PassportNumberBox.Text = number;
            PhoneBox.Text = phone;
            var value = new ClientData
            {
                ClientId = clientId ?? 0,
                LastName = LastNameBox.Text.Trim(), FirstName = FirstNameBox.Text.Trim(),
                MiddleName = string.IsNullOrWhiteSpace(MiddleNameBox.Text) ? null : MiddleNameBox.Text.Trim(),
                BirthDate = BirthDatePicker.SelectedDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                PassportSeries = series, PassportNumber = number,
                Address = AddressBox.Text.Trim(), Phone = phone
            };
            saving = true;
            FieldsPanel.IsEnabled = false;
            ButtonsPanel.IsEnabled = false;
            StatusText.Foreground = UiTheme.Brush("ThemeMuted");
            StatusText.Text = "Сохранение...";
            try
            {
                await App.Api.SaveClientAsync(value, !clientId.HasValue);
                saving = false;
                DialogResult = true;
            }
            catch (Exception error)
            {
                StatusText.Foreground = UiTheme.Brush("ThemeError");
                StatusText.Text = error.Message;
                if (UiTheme.HandleUnauthorized(this, error))
                {
                    SessionExpired = true;
                    saving = false;
                    DialogResult = false;
                }
            }
            finally { saving = false; FieldsPanel.IsEnabled = true; ButtonsPanel.IsEnabled = true; }
        }
    }
}
