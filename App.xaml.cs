using System.Configuration;
using System.Data;
using System.Threading;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace VPNClient
{
    public partial class App : Application
    {
        private const string MutexName = "VPNClient_SingleInstance_Mutex";
        private const string EventName = "VPNClient_ShowWindow_Event";

        private static Mutex? _instanceMutex;
        private bool _ownsMutex;
        private EventWaitHandle? _showWindowEvent;

        protected override void OnStartup(StartupEventArgs e)
        {
            _instanceMutex = new Mutex(true, MutexName, out _ownsMutex);
            if (!_ownsMutex)
            {
                if (EventWaitHandle.TryOpenExisting(EventName, out var existingEvent))
                {
                    existingEvent.Set();
                    existingEvent.Dispose();
                }

                Shutdown();
                return;
            }

            base.OnStartup(e);

            bool startMinimized = e.Args.Contains("--minimized");

            var mainWindow = new MainWindow();
            MainWindow = mainWindow;

            _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
            Task.Run(() =>
            {
                try
                {
                    while (_showWindowEvent.WaitOne())
                    {
                        Dispatcher.Invoke(() => mainWindow.ShowFromTray());
                    }
                }
                catch (ObjectDisposedException) { }
            });

            if (!startMinimized)
            {
                mainWindow.Show();
            }

            mainWindow.StartAutoConnect(startMinimized);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _showWindowEvent?.Dispose();
            if (_ownsMutex)
            {
                _instanceMutex?.ReleaseMutex();
            }
            _instanceMutex?.Dispose();
            base.OnExit(e);
        }
    }
}