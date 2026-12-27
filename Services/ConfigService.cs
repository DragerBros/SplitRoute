using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using VPNClient.Models;

namespace VPNClient.Services
{
    public class ConfigService
    {
        public string BaseDir { get; } = AppDomain.CurrentDomain.BaseDirectory;
        public string RuntimeDir { get; }
        public string TemplatesDir { get; }
        public string SettingsPath { get; }
        public string GeneratedConfigPath { get; }

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public ConfigService()
        {
            RuntimeDir = Path.Combine(BaseDir, "runtime");
            TemplatesDir = Path.Combine(BaseDir, "templates");
            SettingsPath = Path.Combine(RuntimeDir, "settings.json");
            GeneratedConfigPath = Path.Combine(RuntimeDir, "config.yaml");

            Directory.CreateDirectory(RuntimeDir);
        }

        public AppSettings LoadSettings()
        {
            if (!File.Exists(SettingsPath))
                return new AppSettings();

            try
            {
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
            catch
            {
                return new AppSettings();
            }
        }

        public void SaveSettings(AppSettings settings)
        {
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(SettingsPath, json);
        }

        public string BuildMihomoConfig(string subscriptionUrl, string routingMode)
        {
            var templatePath = Path.Combine(TemplatesDir, "base_config.yaml");
            if (!File.Exists(templatePath))
                throw new FileNotFoundException("Не найден шаблон конфига: " + templatePath);

            var sourceList = Path.Combine(TemplatesDir, "lists", "vpn-domains.yaml");
            var targetList = Path.Combine(RuntimeDir, "vpn-domains.yaml");
            if (File.Exists(sourceList))
                File.Copy(sourceList, targetList, overwrite: true);

            var template = File.ReadAllText(templatePath);
            var finalConfig = template
                .Replace("{{SUBSCRIPTION_URL}}", subscriptionUrl.Trim())
                .Replace("{{ROUTING_MODE}}", routingMode);

            File.WriteAllText(GeneratedConfigPath, finalConfig);
            return GeneratedConfigPath;
        }

        public string BuildZapretArguments(string rawArguments, bool gameFilter, bool allTraffic)
        {
            var args = rawArguments;

            if (!gameFilter)
                args = args.Replace("1024-65535", "12");

            if (allTraffic)
                args = args.Replace(" --ipset=\"templates\\lists\\ipset-all.txt\"", string.Empty);

            return args;
        }

        public List<ZapretPreset> LoadZapretPresets()
        {
            var presetsPath = Path.Combine(TemplatesDir, "zapret_presets.json");
            if (!File.Exists(presetsPath))
                return new List<ZapretPreset>();

            var json = File.ReadAllText(presetsPath);
            return JsonSerializer.Deserialize<List<ZapretPreset>>(json, JsonOptions) ?? new List<ZapretPreset>();
        }
    }
}