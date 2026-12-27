namespace VPNClient.Models
{
    public class AppSettings
    {
        public string SubscriptionUrl { get; set; } = string.Empty;
        public string SelectedZapretPreset { get; set; } = "general (Базовая)";
        public string RoutingMode { get; set; } = "rule";
        public bool ZapretGameFilter { get; set; } = true;
        public bool ZapretAllTraffic { get; set; } = false;
        public bool AutoConnectVpn { get; set; } = false;
        public bool AutoConnectZapret { get; set; } = false;
        public bool ShowLog { get; set; } = false;
        public bool AutoUpdateSubscription { get; set; } = true;
        public int AutoUpdateIntervalMinutes { get; set; } = 60;
        public bool AutoUpdateConfigs { get; set; } = true;
        public int LocalConfigVersion { get; set; } = 0;
    }

    public class ZapretPreset
    {
        public string Name { get; set; } = string.Empty;
        public string Arguments { get; set; } = string.Empty;
    }
}