using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using VPNClient.Models; // поправь namespace, если ZapretPreset лежит в другом

namespace VPNClient.Services
{
    public class StrategyTestResult
    {
        public required ZapretPreset Preset { get; init; }
        public int SuccessCount { get; init; }
        public int TotalCount { get; init; }
        public long AveragePingMs { get; init; }
    }

    public class ZapretTesterService
    {
        // Контрольные адреса YouTube и Discord (проверяем прохождение TLS-рукопожатия)
        private static readonly string[] TestUrls =
        {
            "https://www.youtube.com/generate_204",
            "https://i.ytimg.com/generate_204",
            "https://discord.com/api/v10/gateway",
            "https://cdn.discordapp.com",
            "https://gateway.discord.gg"
        };

        public async Task<StrategyTestResult?> FindBestAsync(
            IReadOnlyList<ZapretPreset> presets,
            Action<ZapretPreset> startPreset,
            Action stopZapret,
            Action<string> log,
            CancellationToken ct)
        {
            var results = new List<StrategyTestResult>();

            for (int i = 0; i < presets.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var preset = presets[i];

                log($"[Тест {i + 1}/{presets.Count}] Проверка стратегии: {preset.Name}...");

                stopZapret();
                await Task.Delay(350, ct);

                startPreset(preset);
                // Даём WinDivert и winws.exe время подняться
                await Task.Delay(700, ct);

                var (success, avgPing) = await TestEndpointsAsync(ct);

                results.Add(new StrategyTestResult
                {
                    Preset = preset,
                    SuccessCount = success,
                    TotalCount = TestUrls.Length,
                    AveragePingMs = avgPing
                });

                log($"   → Доступно: {success}/{TestUrls.Length} (ср. отклик: {(success > 0 ? $"{avgPing} мс" : "—")})");
            }

            stopZapret();

            // Выбираем стратегию с максимумом успешных ответов и минимальной задержкой
            return results
                .Where(r => r.SuccessCount > 0)
                .OrderByDescending(r => r.SuccessCount)
                .ThenBy(r => r.AveragePingMs)
                .FirstOrDefault();
        }

        private static async Task<(int Success, long AvgPingMs)> TestEndpointsAsync(CancellationToken ct)
        {
            // Для каждой стратегии создаём новый Handler, чтобы не переиспользовались старые TCP/TLS-сессии
            using var handler = new HttpClientHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false
            };
            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMilliseconds(2500)
            };

            var tasks = TestUrls.Select(async url =>
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    // Читаем только заголовки — сам факт ответа от сервера означает, что DPI не оборвал TLS
                    using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                    sw.Stop();
                    return (Ok: true, Ms: sw.ElapsedMilliseconds);
                }
                catch
                {
                    return (Ok: false, Ms: 0L);
                }
            });

            var checks = await Task.WhenAll(tasks);
            var passed = checks.Where(c => c.Ok).ToList();

            if (passed.Count == 0)
                return (0, long.MaxValue);

            return (passed.Count, (long)passed.Average(c => c.Ms));
        }
    }
}