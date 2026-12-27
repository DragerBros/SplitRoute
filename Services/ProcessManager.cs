using System;
using System.Diagnostics;
using System.IO;

namespace VPNClient.Services
{
    public class ProcessManager : IDisposable
    {
        private Process? _mihomoProcess;
        private Process? _zapretProcess;

        private readonly string _baseDir = AppDomain.CurrentDomain.BaseDirectory;
        private readonly string _binDir;
        private readonly string _runtimeDir;

        public bool IsMihomoRunning => _mihomoProcess is { HasExited: false };
        public bool IsZapretRunning => _zapretProcess is { HasExited: false };

        public event Action<string>? OnLog;

        public ProcessManager()
        {
            _binDir = Path.Combine(_baseDir, "bin_core");
            _runtimeDir = Path.Combine(_baseDir, "runtime");
        }

        public void StartMihomo(string configPath)
        {
            StopMihomo();

            var exePath = Path.Combine(_binDir, "mihomo.exe");
            if (!File.Exists(exePath))
                throw new FileNotFoundException("Не найден mihomo.exe в папке bin_core");

            var startInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"-d \"{_runtimeDir}\" -f \"{configPath}\"",
                WorkingDirectory = _baseDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            _mihomoProcess = StartProcess(startInfo, "Mihomo");
        }

        public void StopMihomo()
        {
            KillProcess(ref _mihomoProcess, "Mihomo");
            KillExistingByName("mihomo");
        }

        public void StartZapret(string arguments)
        {
            StopZapret();

            var exePath = Path.Combine(_binDir, "winws.exe");
            if (!File.Exists(exePath))
                throw new FileNotFoundException("Не найден winws.exe в папке bin_core");

            var startInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                WorkingDirectory = _baseDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            _zapretProcess = StartProcess(startInfo, "Zapret");
        }

        public void StopZapret()
        {
            KillProcess(ref _zapretProcess, "Zapret");
            KillExistingByName("winws");
            UnloadWinDivert();
        }

        private static void UnloadWinDivert()
        {
            try
            {
                using var sc = Process.Start(new ProcessStartInfo
                {
                    FileName = "sc.exe",
                    Arguments = "stop WinDivert",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                sc?.WaitForExit(2000);
            }
            catch { }
        }

        public void StopAll()
        {
            StopMihomo();
            StopZapret();
        }

        private Process StartProcess(ProcessStartInfo startInfo, string tag)
        {
            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };

            process.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    OnLog?.Invoke($"[{tag}] {e.Data}");
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    OnLog?.Invoke($"[{tag} ERR] {e.Data}");
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            OnLog?.Invoke($"[{tag}] Запущен (PID: {process.Id})");
            return process;
        }

        private void KillProcess(ref Process? process, string tag)
        {
            if (process == null) return;

            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(3000);
                    OnLog?.Invoke($"[{tag}] Остановлен");
                }
            }
            catch (Exception ex)
            {
                OnLog?.Invoke($"[{tag}] Ошибка остановки: {ex.Message}");
            }
            finally
            {
                process.Dispose();
                process = null;
            }
        }

        public void Dispose()
        {
            StopAll();
        }

        private static void KillExistingByName(string processName)
        {
            foreach (var proc in Process.GetProcessesByName(processName))
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(2000);
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }
        }
    }
}