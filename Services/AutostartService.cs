using System;
using System.Diagnostics;

namespace VPNClient.Services
{
    public static class AutostartService
    {
        private const string TaskName = "VPNClientAutostart";

        public static bool IsEnabled()
        {
            return RunSchtasks($"/Query /TN \"{TaskName}\"") == 0;
        }

        public static bool SetEnabled(bool enable)
        {
            if (!enable)
                return RunSchtasks($"/Delete /TN \"{TaskName}\" /F") == 0;

            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath))
                return false;

            var args = $"/Create /TN \"{TaskName}\" /TR \"\\\"{exePath}\\\" --minimized\" /SC ONLOGON /RL HIGHEST /F";
            return RunSchtasks(args) == 0;
        }

        private static int RunSchtasks(string arguments)
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                proc?.WaitForExit(3000);
                return proc?.ExitCode ?? -1;
            }
            catch
            {
                return -1;
            }
        }
    }
}