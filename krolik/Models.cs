using System;
using System.Globalization;
using System.Text;

namespace krolik
{
    public static class InputRules
    {
        public static bool TryNormalizePassportPart(string raw, int expectedLength, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var sb = new StringBuilder(raw.Length);
            foreach (char ch in raw)
            {
                if (char.IsWhiteSpace(ch)) continue;
                if (ch < '0' || ch > '9') return false;
                sb.Append(ch);
            }
            if (sb.Length != expectedLength) return false;
            normalized = sb.ToString();
            return true;
        }

        public static bool TryNormalizeRussianPhone(string raw, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string text = raw.Trim();
            var digits = new StringBuilder(16);
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch >= '0' && ch <= '9') { digits.Append(ch); continue; }
                if (ch == '+')
                {
                    if (i != 0) return false;
                    continue;
                }
                if (ch == ' ' || ch == '-' || ch == '(' || ch == ')' || ch == '\t') continue;
                return false;
            }
            string d = digits.ToString();
            string body;
            if (text[0] == '+')
            {
                if (d.Length != 11 || d[0] != '7') return false;
                body = d.Substring(1);
            }
            else if (d.Length == 10)
            {
                body = d;
            }
            else if (d.Length == 11 && (d[0] == '7' || d[0] == '8'))
            {
                body = d.Substring(1);
            }
            else
            {
                return false;
            }
            normalized = string.Format("+7 ({0}) {1}-{2}-{3}",
                body.Substring(0, 3), body.Substring(3, 3), body.Substring(6, 2), body.Substring(8, 2));
            return true;
        }
    }

    public sealed class UserSession
    {
        public string Token { get; set; }
        public int UserId { get; set; }
        public string Login { get; set; }
        public string Role { get; set; }
        public int? ClientId { get; set; }
        public bool IsClient => Role == "Client";
        public bool IsAdmin => Role == "Admin";
        public bool IsStaff => Role == "Admin" || Role == "Operator";
        public static string RoleName(string role) => role == "Admin" ? "Администратор" : role == "Operator" ? "Оператор" : role == "Client" ? "Клиент" : "Неизвестная роль";
    }

    public sealed class ClientData
    {
        public int ClientId { get; set; }
        public string LastName { get; set; }
        public string FirstName { get; set; }
        public string MiddleName { get; set; }
        public string BirthDate { get; set; }
        public string PassportSeries { get; set; }
        public string PassportNumber { get; set; }
        public string Address { get; set; }
        public string Phone { get; set; }
        public string FullName => (LastName + " " + FirstName + " " + MiddleName).Trim();
        public string DisplayBirthDate
        {
            get
            {
                DateTime value;
                return DateTime.TryParseExact(BirthDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out value) ? value.ToString("dd.MM.yyyy") : BirthDate;
            }
        }
    }
}
