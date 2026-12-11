using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace krolik
{
    public sealed class FormFeedback
    {
        private readonly Dictionary<Control, TextBlock> messages = new Dictionary<Control, TextBlock>();
        private readonly TextBlock summary;
        private bool showingSummary;
        public int ErrorCount => messages.Values.Count(x => x.Visibility == Visibility.Visible);
        public FormFeedback(TextBlock summaryText) { summary = summaryText; }
        public void Register(Control input, Panel parent)
        {
            var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = UiTheme.Brush("ThemeError"), Visibility = Visibility.Collapsed, Margin = new Thickness(0, -6, 0, 12) };
            parent.Children.Insert(parent.Children.IndexOf(input) + 1, message);
            messages.Add(input, message);
            if (input is TextBox) ((TextBox)input).TextChanged += (s, e) => Clear(input);
            if (input is PasswordBox) ((PasswordBox)input).PasswordChanged += (s, e) => Clear(input);
            if (input is ComboBox) ((ComboBox)input).SelectionChanged += (s, e) => Clear(input);
            if (input is DatePicker) input.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((s, e) => Clear(input)));
            input.IsEnabledChanged += (s, e) => { if (!input.IsEnabled) Clear(input); };
        }
        public void SetError(Control input, string text)
        {
            messages[input].Text = text; messages[input].Visibility = Visibility.Visible;
            input.BorderBrush = UiTheme.Brush("ThemeError");
            AutomationProperties.SetHelpText(input, text);
            if (showingSummary) UpdateSummary();
        }
        public void Clear(Control input)
        {
            if (!messages.ContainsKey(input)) return;
            messages[input].Text = ""; messages[input].Visibility = Visibility.Collapsed;
            input.ClearValue(Control.BorderBrushProperty); input.ClearValue(AutomationProperties.HelpTextProperty);
            if (showingSummary) UpdateSummary();
        }
        public void Reset()
        {
            showingSummary = false;
            foreach (var input in messages.Keys) Clear(input);
            summary.Text = "";
        }
        private void UpdateSummary() => summary.Text = ErrorCount == 0 ? "" : "Проверьте выделенные поля: " + ErrorCount + ".";
        public bool ShowErrors()
        {
            if (ErrorCount == 0) return false;
            showingSummary = true; UpdateSummary();
            var first = messages.First(x => x.Value.Visibility == Visibility.Visible).Key;
            messages[first].BringIntoView();
            first.BringIntoView();
            if (!first.Focus()) first.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            return true;
        }
    }
}
