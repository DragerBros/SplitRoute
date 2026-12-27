using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VPNClient.Models;

namespace VPNClient.Services
{
    public class ConfigManifest
    {
        public int Version { get; set; }
        public List<string> Files { get; set; } = new();
    }

    public record ConfigUpdateResult(bool Updated, int NewVersion, string Message);

    public class ConfigUpdaterService
    {

        private const string BaseRawUrl =
            "https://raw.githubusercontent.com/DragerBros/SplitRoute/main/templates/";

        private static readonly HttpClient Http = CreateHttpClient();

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SplitRoute-Client/1.0");
            return client;
        }

        public async Task<ConfigUpdateResult> CheckAndUpdateAsync(
            string templatesDir,
            string runtimeDir,
            int currentVersion,
            bool force,
            CancellationToken ct = default)
        {
            var tempDir = Path.Combine(runtimeDir, "templates_tmp");

            try
            {
                var cacheBuster = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var manifestUrl = $"{BaseRawUrl}manifest.json?t={cacheBuster}";

                var manifestJson = await Http.GetStringAsync(manifestUrl, ct);
                var manifest = JsonSerializer.Deserialize<ConfigManifest>(manifestJson, JsonOptions);

                if (manifest == null || manifest.Files.Count == 0)
                    return new ConfigUpdateResult(false, currentVersion, "Файл manifest.json пуст или повреждён.");

                if (!force && manifest.Version <= currentVersion)
                    return new ConfigUpdateResult(false, currentVersion, $"Установлена актуальная версия списков (v{currentVersion}).");

                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
                Directory.CreateDirectory(tempDir);

                var downloadedFiles = new List<(string TempPath, string RelativePath)>();

                foreach (var rawPath in manifest.Files)
                {
                    var relativePath = rawPath.Replace('\\', '/').TrimStart('/');
                    if (string.IsNullOrWhiteSpace(relativePath) ||
                        relativePath.Contains("..") ||
                        Path.IsPathRooted(relativePath))
                    {
                        throw new InvalidOperationException($"Некорректный путь в manifest.json: {rawPath}");
                    }

                    var fileUrl = $"{BaseRawUrl}{relativePath}?t={cacheBuster}";
                    var bytes = await Http.GetByteArrayAsync(fileUrl, ct);

                    var localTempPath = Path.Combine(tempDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
                    var parentDir = Path.GetDirectoryName(localTempPath);
                    if (!string.IsNullOrEmpty(parentDir))
                        Directory.CreateDirectory(parentDir);

                    await File.WriteAllBytesAsync(localTempPath, bytes, ct);
                    downloadedFiles.Add((localTempPath, relativePath));
                }

                // Валидация критических файлов перед заменой рабочих шаблонов
                var tempPresetsPath = Path.Combine(tempDir, "zapret_presets.json");
                if (File.Exists(tempPresetsPath))
                {
                    var presetsJson = await File.ReadAllTextAsync(tempPresetsPath, ct);
                    var presets = JsonSerializer.Deserialize<List<ZapretPreset>>(presetsJson, JsonOptions);
                    if (presets == null || presets.Count == 0)
                        throw new InvalidOperationException("Скачанный zapret_presets.json не содержит стратегий.");
                }

                var tempConfigPath = Path.Combine(tempDir, "base_config.yaml");
                if (File.Exists(tempConfigPath))
                {
                    var yaml = await File.ReadAllTextAsync(tempConfigPath, ct);
                    if (string.IsNullOrWhiteSpace(yaml) || !yaml.Contains("{{SUBSCRIPTION_URL}}"))
                        throw new InvalidOperationException("Скачанный base_config.yaml повреждён (нет {{SUBSCRIPTION_URL}}).");
                }

                // Переносим проверенные файлы в рабочую папку templates
                foreach (var (tempPath, relativePath) in downloadedFiles)
                {
                    var targetPath = Path.Combine(templatesDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
                    var targetDir = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(targetDir))
                        Directory.CreateDirectory(targetDir);

                    File.Copy(tempPath, targetPath, overwrite: true);
                }

                return new ConfigUpdateResult(
                    true,
                    manifest.Version,
                    $"Списки, конфиг и стратегии обновлены до v{manifest.Version} (файлов: {downloadedFiles.Count}).");
            }
            catch (Exception ex)
            {
                return new ConfigUpdateResult(false, currentVersion, $"Не удалось обновить списки: {ex.Message}");
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir))
                        Directory.Delete(tempDir, recursive: true);
                }
                catch
                {
                    // Не критично, если временную папку не удалось сразу удалить
                }
            }
        }
    }
}