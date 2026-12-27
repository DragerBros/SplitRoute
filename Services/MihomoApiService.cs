using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;

namespace VPNClient.Services
{
    public class MihomoApiService : IDisposable
    {
        private readonly HttpClient _http;
        private const string BaseUrl = "http://127.0.0.1:9090";
        private const string Secret = "local-app-secret";

        public MihomoApiService()
        {
            _http = new HttpClient
            {
                BaseAddress = new Uri(BaseUrl),
                Timeout = TimeSpan.FromSeconds(20)
            };
            _http.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", Secret);
        }

        // Ждём, пока mihomo.exe поднимет локальный API после запуска
        public async Task<bool> WaitForReadyAsync(int maxAttempts = 20)
        {
            for (int i = 0; i < maxAttempts; i++)
            {
                try
                {
                    var response = await _http.GetAsync("/version");
                    if (response.IsSuccessStatusCode)
                        return true;
                }
                catch
                {
                    // Ядро ещё запускается
                }
                await Task.Delay(300);
            }
            return false;
        }

        // Получить список всех серверов и текущий выбранный из группы "VPN"
        public async Task<(string Current, List<string> Proxies)> GetProxiesAsync()
        {
            var json = await _http.GetStringAsync("/proxies/VPN");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var current = root.TryGetProperty("now", out var nowProp)
                ? nowProp.GetString() ?? string.Empty
                : string.Empty;

            var list = new List<string>();
            if (root.TryGetProperty("all", out var allProp) && allProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in allProp.EnumerateArray())
                {
                    var name = item.GetString();
                    if (!string.IsNullOrEmpty(name))
                        list.Add(name);
                }
            }

            return (current, list);
        }

        // Переключить активный сервер без перезапуска ядра
        public async Task SelectProxyAsync(string proxyName)
        {
            var payload = JsonSerializer.Serialize(new { name = proxyName });
            var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var response = await _http.PutAsync("/proxies/VPN", content);
            response.EnsureSuccessStatusCode();
        }

        // Измерить пинг до конкретного сервера (возвращает -1 при таймауте)
        // Измерить пинг до конкретного сервера (возвращает -1 и текст ошибки при неудаче)
        public async Task<(int Delay, string? Error)> GetDelayAsync(string proxyName)
        {
            try
            {
                var testUrl = Uri.EscapeDataString("http://cp.cloudflare.com/generate_204");
                var url = $"/group/VPN/delay?timeout=5000&url={testUrl}";

                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
                var response = await _http.GetAsync(url, cts.Token);
                var body = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                    return (-1, $"HTTP {(int)response.StatusCode}: {body.Trim()}");

                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty(proxyName, out var delayProp))
                    return (delayProp.GetInt32(), null);

                return (-1, "Сервер не ответил в пределах таймаута");
            }
            catch (Exception ex)
            {
                return (-1, ex.Message);
            }
        }

        // Переключить режим: "rule" (умный) или "global" (весь трафик в VPN)
        public async Task SetRoutingModeAsync(string mode)
        {
            var payload = JsonSerializer.Serialize(new { mode });
            var request = new HttpRequestMessage(HttpMethod.Patch, "/configs")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            var response = await _http.SendAsync(request);
            response.EnsureSuccessStatusCode();

            // В режиме global Mihomo использует встроенную группу GLOBAL.
            // Направляем её на нашу группу "VPN", чтобы работал выбранный пользователем сервер.
            if (mode == "global")
            {
                var globalPayload = JsonSerializer.Serialize(new { name = "VPN" });
                var content = new StringContent(globalPayload, Encoding.UTF8, "application/json");
                await _http.PutAsync("/proxies/GLOBAL", content);
            }
        }

        // Принудительно обновить все HTTP-подписки без перезапуска ядра
        public async Task<(int UpdatedCount, string? Error)> UpdateProvidersAsync()
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var resp = await _http.GetAsync("/providers/proxies", cts.Token);
                resp.EnsureSuccessStatusCode();

                var json = await resp.Content.ReadAsStringAsync(cts.Token);
                using var doc = JsonDocument.Parse(json);

                if (!doc.RootElement.TryGetProperty("providers", out var providers))
                    return (0, "В ответе Mihomo нет секции providers.");

                int updated = 0;
                foreach (var prop in providers.EnumerateObject())
                {
                    if (prop.Value.TryGetProperty("vehicleType", out var vt) &&
                        string.Equals(vt.GetString(), "HTTP", StringComparison.OrdinalIgnoreCase))
                    {
                        var putUrl = $"/providers/proxies/{Uri.EscapeDataString(prop.Name)}";
                        using var putResp = await _http.PutAsync(putUrl, null, cts.Token);
                        putResp.EnsureSuccessStatusCode();
                        updated++;
                    }
                }

                return (updated, null);
            }
            catch (Exception ex)
            {
                return (0, ex.Message);
            }
        }
        public void Dispose()
        {
            _http.Dispose();
        }
    }
}