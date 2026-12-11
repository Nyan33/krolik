using System;
using System.Collections.Generic;
using System.Configuration;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace krolik
{
    public sealed class ApiException : Exception
    {
        public HttpStatusCode StatusCode { get; }
        public ApiException(string message, HttpStatusCode statusCode) : base(message) { StatusCode = statusCode; }
    }

    public sealed class ApiClient : IDisposable
    {
        private readonly HttpClient client;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer();
        public UserSession Session { get; set; }

        public ApiClient()
        {
            string url = ConfigurationManager.AppSettings["ApiBaseUrl"] ?? "http://127.0.0.1:8000/";
            client = new HttpClient { BaseAddress = new Uri(url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(15) };
        }

        public Task<UserSession> LoginAsync(string login, string password) =>
            SendAsync<UserSession>(HttpMethod.Post, "auth/login", new { Login = login, Password = password });

        public Task<List<ClientData>> GetClientsAsync(string search, string contractNumber = "") =>
            SendAsync<List<ClientData>>(HttpMethod.Get, "clients?search=" + Uri.EscapeDataString(search ?? "")
                + "&contract_number=" + Uri.EscapeDataString(contractNumber ?? ""));

        public Task<ClientData> GetMyClientAsync() => SendAsync<ClientData>(HttpMethod.Get, "me/client");

        public Task<ClientData> SaveClientAsync(ClientData value, bool isNew)
        {
            var body = new { value.LastName, value.FirstName, value.MiddleName, value.BirthDate,
                value.PassportSeries, value.PassportNumber, value.Address, value.Phone };
            return SendAsync<ClientData>(isNew ? HttpMethod.Post : HttpMethod.Put,
                isNew ? "clients" : "clients/" + value.ClientId, body);
        }

        public Task<object> DeleteClientAsync(int id) => SendAsync<object>(HttpMethod.Delete, "clients/" + id);
        public Task<object> LogoutAsync() => SendAsync<object>(HttpMethod.Post, "auth/logout");

        public Task<T> RequestAsync<T>(HttpMethod method, string path, object body = null) => SendAsync<T>(method, path, body);

        private async Task<T> SendAsync<T>(HttpMethod method, string path, object body = null)
        {
            try
            {
                using (var request = new HttpRequestMessage(method, path))
                {
                    if (Session != null)
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Session.Token);
                    if (body != null)
                        request.Content = new StringContent(json.Serialize(body), Encoding.UTF8, "application/json");
                    using (var response = await client.SendAsync(request))
                    {
                        string text = await response.Content.ReadAsStringAsync();
                        if (!response.IsSuccessStatusCode)
                        {
                            string message = "Не удалось выполнить запрос.";
                            try
                            {
                                var error = json.Deserialize<Dictionary<string, object>>(text);
                                if (error.ContainsKey("detail") && error["detail"] is string)
                                    message = (string)error["detail"];
                            }
                            catch (ArgumentException) { }
                            catch (InvalidOperationException) { }
                            throw new ApiException(message, response.StatusCode);
                        }
                        return string.IsNullOrWhiteSpace(text) ? default(T) : json.Deserialize<T>(text);
                    }
                }
            }
            catch (HttpRequestException)
            {
                throw new Exception("Нет соединения с сервером. Проверьте, что FastAPI запущен, и повторите попытку.");
            }
            catch (TaskCanceledException) { throw new Exception("Сервер не ответил вовремя. Повторите попытку."); }
        }

        public void Dispose() => client.Dispose();
    }
}
