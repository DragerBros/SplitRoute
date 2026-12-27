using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using VPNClient.Models;
using VPNClient.Services;
using Wpf.Ui.Controls;

namespace VPNClient
{
    public partial class MainWindow : FluentWindow
    {
        private readonly ConfigUpdaterService _configUpdater = new();
        private bool _isUpdatingConfigs;
        private readonly ConfigService _configService = new();
        private readonly ProcessManager _processManager = new();
        private readonly MihomoApiService _mihomoApi = new();
        private readonly ZapretTesterService _zapretTester = new();
        private readonly DispatcherTimer _subAutoUpdateTimer = new();

        private AppSettings _settings = new();
        private List<ZapretPreset> _zapretPresets = new();
        private bool _isUpdatingUi = true;
        private TrayService? _trayService;
        private bool _isExplicitExit;
        private bool _trayHintShown;
        private CancellationTokenSource? _strategyTestCts;
        private bool _isRefreshingSub;

        public MainWindow()
        {
            _trayService = new TrayService(
                onOpen: () => Dispatcher.Invoke(ShowFromTray),
                onToggleVpn: () => Dispatcher.Invoke(ToggleVpnFromTray),
                onToggleZapret: () => Dispatcher.Invoke(ToggleZapretFromTray),
                onExit: () => Dispatcher.Invoke(ExitApplication));

            InitializeComponent();
            _processManager.OnLog += msg => Dispatcher.Invoke(() => AppendLog(msg));
            _subAutoUpdateTimer.Tick += SubAutoUpdateTimer_Tick;
            LoadInitialState();
        }

        private void LoadInitialState()
        {
            _isUpdatingUi = true;

            _settings = _configService.LoadSettings();

            // Страховка: не допускаем одновременного включения глобального VPN и "Весь оставшийся трафик" в Zapret
            if (_settings.RoutingMode == "global" && _settings.ZapretAllTraffic)
            {
                _settings.ZapretAllTraffic = false;
                _configService.SaveSettings(_settings);
            }

            SubscriptionBox.Password = _settings.SubscriptionUrl;

            // Выставляем сохранённый режим маршрутизации
            ModeComboBox.SelectedIndex = _settings.RoutingMode == "global" ? 1 : 0;

            // Загружаем стратегии Zapret
            _zapretPresets = _configService.LoadZapretPresets();
            ZapretPresetComboBox.ItemsSource = _zapretPresets;

            var savedPreset = _zapretPresets.FirstOrDefault(p => p.Name == _settings.SelectedZapretPreset)
                              ?? _zapretPresets.FirstOrDefault();
            if (savedPreset != null)
                ZapretPresetComboBox.SelectedItem = savedPreset;

            GameFilterToggle.IsChecked = _settings.ZapretGameFilter;
            AllTrafficToggle.IsChecked = _settings.ZapretAllTraffic;
            AutostartToggle.IsChecked = AutostartService.IsEnabled();
            AutoConnectVpnToggle.IsChecked = _settings.AutoConnectVpn;
            AutoConnectZapretToggle.IsChecked = _settings.AutoConnectZapret;
            ShowLogToggle.IsChecked = _settings.ShowLog;
            LogCard.Visibility = _settings.ShowLog ? Visibility.Visible : Visibility.Collapsed;

            AutoUpdateSubToggle.IsChecked = _settings.AutoUpdateSubscription;
            AutoUpdateIntervalComboBox.IsEnabled = _settings.AutoUpdateSubscription;

            var savedInterval = _settings.AutoUpdateIntervalMinutes.ToString();
            var intervalItem = AutoUpdateIntervalComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(i => i.Tag?.ToString() == savedInterval)
                ?? AutoUpdateIntervalComboBox.Items.OfType<ComboBoxItem>().Skip(1).FirstOrDefault();
            if (intervalItem != null)
                AutoUpdateIntervalComboBox.SelectedItem = intervalItem;

            AutoUpdateConfigsToggle.IsChecked = _settings.AutoUpdateConfigs;
            _isUpdatingUi = false;
            AppendLog("Клиент готов к работе.");
            UpdateTrayStates();
        }

        private void SubscriptionBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingUi) return;

            _settings.SubscriptionUrl = SubscriptionBox.Password.Trim();
            _configService.SaveSettings(_settings);
        }

        private async void VpnToggle_Click(object sender, RoutedEventArgs e)
        {
            if (VpnToggle.IsChecked == true)
            {
                var subUrl = SubscriptionBox.Password.Trim();
                if (string.IsNullOrWhiteSpace(subUrl))
                {
                    VpnToggle.IsChecked = false;
                    UpdateTrayStates();
                    System.Windows.MessageBox.Show("Сначала вставьте ссылку на подписку.", "Нет подписки",
                        System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                    return;
                }

                VpnToggle.IsEnabled = false;
                UpdateTrayStates();
                VpnStatusText.Text = "Запуск ядра...";

                try
                {
                    _settings.SubscriptionUrl = subUrl;
                    _configService.SaveSettings(_settings);

                    var configPath = _configService.BuildMihomoConfig(subUrl, _settings.RoutingMode);
                    _processManager.StartMihomo(configPath);

                    var ready = await _mihomoApi.WaitForReadyAsync();
                    if (!ready)
                        throw new Exception("Ядро Mihomo не ответило по API. Проверьте журнал.");

                    await RefreshProxiesAsync();

                    if (_settings.RoutingMode == "global")
                        await _mihomoApi.SetRoutingModeAsync("global");

                    VpnStatusText.Text = "Подключён";
                    ServerComboBox.IsEnabled = true;
                    PingButton.IsEnabled = true;
                    RefreshSubButton.IsEnabled = true;
                    ConfigureSubAutoUpdateTimer();
                }
                catch (Exception ex)
                {
                    _processManager.StopMihomo();
                    _subAutoUpdateTimer.Stop();
                    RefreshSubButton.IsEnabled = false;
                    VpnToggle.IsChecked = false;
                    VpnStatusText.Text = "Ошибка запуска";
                    AppendLog($"[Ошибка VPN] {ex.Message}");
                }
                finally
                {
                    VpnToggle.IsEnabled = true;
                    UpdateTrayStates();
                }
            }
            else
            {
                _processManager.StopMihomo();
                _subAutoUpdateTimer.Stop();
                VpnStatusText.Text = "Отключён";
                ServerComboBox.IsEnabled = false;
                PingButton.IsEnabled = false;
                RefreshSubButton.IsEnabled = false;

                _isUpdatingUi = true;
                ServerComboBox.ItemsSource = null;
                _isUpdatingUi = false;

                UpdateTrayStates();
            }
        }

        private async Task RefreshProxiesAsync()
        {
            string current = string.Empty;
            List<string> proxies = new();

            // Ждём до 8 секунд, пока Mihomo скачает подписку и заменит заглушку COMPATIBLE на реальные серверы
            for (int i = 0; i < 8; i++)
            {
                (current, proxies) = await _mihomoApi.GetProxiesAsync();
                if (proxies.Count > 0 && !(proxies.Count == 1 && proxies[0] == "COMPATIBLE"))
                    break;

                await Task.Delay(1000);
            }

            _isUpdatingUi = true;
            ServerComboBox.ItemsSource = proxies;
            if (!string.IsNullOrEmpty(current) && proxies.Contains(current))
                ServerComboBox.SelectedItem = current;
            else if (proxies.Count > 0)
                ServerComboBox.SelectedIndex = 0;
            _isUpdatingUi = false;

            AppendLog($"Загружено серверов: {proxies.Count}");
        }

        private async void ServerComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingUi || !_processManager.IsMihomoRunning) return;
            if (ServerComboBox.SelectedItem is not string selectedProxy) return;

            try
            {
                await _mihomoApi.SelectProxyAsync(selectedProxy);
                AppendLog($"Выбран сервер: {selectedProxy}");
            }
            catch (Exception ex)
            {
                AppendLog($"[Ошибка смены сервера] {ex.Message}");
            }
        }

        private async void PingButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_processManager.IsMihomoRunning || ServerComboBox.SelectedItem is not string selectedProxy)
                return;

            PingButton.IsEnabled = false;
            VpnStatusText.Text = "Замер пинга...";

            var (delay, error) = await _mihomoApi.GetDelayAsync(selectedProxy);
            VpnStatusText.Text = delay > 0 ? $"Подключён ({delay} мс)" : "Подключён (таймаут пинга)";
            AppendLog(delay > 0
                ? $"Пинг [{selectedProxy}]: {delay} мс"
                : $"Пинг [{selectedProxy}]: ошибка ({error})");

            PingButton.IsEnabled = true;
        }

        private async void ModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingUi) return;
            if (ModeComboBox.SelectedItem is not ComboBoxItem item || item.Tag is not string mode) return;

            _settings.RoutingMode = mode;

            // Если VPN перевели на "Весь трафик", отключаем "Весь оставшийся трафик" в Zapret
            if (mode == "global" && AllTrafficToggle.IsChecked == true)
            {
                _isUpdatingUi = true;
                AllTrafficToggle.IsChecked = false;
                _isUpdatingUi = false;

                _settings.ZapretAllTraffic = false;
                AppendLog("[Режим] «Весь оставшийся трафик» в Zapret отключён, так как VPN переведён на весь трафик.");

                if (_processManager.IsZapretRunning && ZapretPresetComboBox.SelectedItem is ZapretPreset preset)
                {
                    try
                    {
                        StartZapretWithOptions(preset);
                    }
                    catch (Exception ex)
                    {
                        AppendLog($"[Ошибка перезапуска Zapret] {ex.Message}");
                    }
                }
            }

            _configService.SaveSettings(_settings);

            if (_processManager.IsMihomoRunning)
            {
                try
                {
                    await _mihomoApi.SetRoutingModeAsync(mode);
                    AppendLog($"Режим переключён на: {(mode == "global" ? "Весь трафик" : "Умный")}");
                }
                catch (Exception ex)
                {
                    AppendLog($"[Ошибка смены режима] {ex.Message}");
                }
            }
        }

        private void ZapretToggle_Click(object sender, RoutedEventArgs e)
        {
            if (ZapretToggle.IsChecked == true)
            {
                if (ZapretPresetComboBox.SelectedItem is not ZapretPreset preset)
                {
                    ZapretToggle.IsChecked = false;
                    UpdateTrayStates();
                    AppendLog("[Ошибка Zapret] Не найдены стратегии в templates/zapret_presets.json");
                    return;
                }

                try
                {
                    StartZapretWithOptions(preset);
                    ZapretStatusText.Text = "Активен";
                }
                catch (Exception ex)
                {
                    ZapretToggle.IsChecked = false;
                    ZapretStatusText.Text = "Ошибка запуска";
                    AppendLog($"[Ошибка Zapret] {ex.Message}");
                }
            }
            else
            {
                _processManager.StopZapret();
                ZapretStatusText.Text = "Отключён";
            }

            UpdateTrayStates();
        }

        private async void FindBestStrategyButton_Click(object sender, RoutedEventArgs e)
        {
            // Повторное нажатие останавливает подбор
            if (_strategyTestCts != null)
            {
                _strategyTestCts.Cancel();
                return;
            }

            var presetList = (ZapretPresetComboBox.ItemsSource as IEnumerable<ZapretPreset>)?.ToList();
            if (presetList == null || presetList.Count == 0)
            {
                AppendLog("[Тест] Список стратегий Zapret пуст.");
                return;
            }

            _strategyTestCts = new CancellationTokenSource();
            bool wasVpnRunning = VpnToggle.IsChecked == true;

            VpnToggle.IsEnabled = false;
            ZapretToggle.IsChecked = false;
            ZapretToggle.IsEnabled = false;
            ZapretPresetComboBox.IsEnabled = false;
            FindBestStrategyButton.Content = "Остановить подбор...";
            ZapretStatusText.Text = "Подбор стратегии...";
            UpdateTrayStates();

            try
            {
                // Ставим VPN на паузу на время подбора
                if (wasVpnRunning)
                {
                    AppendLog("[Тест] Временно ставим VPN на паузу для чистой проверки стратегий...");
                    VpnToggle.IsChecked = false;
                    VpnToggle_Click(VpnToggle, new RoutedEventArgs());
                    // Даём Mihomo и TUN-адаптеру время корректно закрыться
                    await Task.Delay(800, _strategyTestCts.Token);
                }

                var best = await _zapretTester.FindBestAsync(
                    presetList,
                    startPreset: preset => StartZapretWithOptions(preset),
                    stopZapret: () => _processManager.StopZapret(),
                    log: msg => AppendLog(msg),
                    ct: _strategyTestCts.Token
                );

                if (best != null)
                {
                    AppendLog($"[Тест] Лучшая стратегия: {best.Preset.Name} ({best.SuccessCount}/{best.TotalCount}, {best.AveragePingMs} мс).");

                    // Присвоение SelectedItem само вызовет ZapretPresetComboBox_SelectionChanged и сохранит выбор
                    ZapretPresetComboBox.SelectedItem = best.Preset;

                    // Включаем Zapret с найденной стратегией
                    ZapretToggle.IsChecked = true;
                    ZapretToggle_Click(ZapretToggle, new RoutedEventArgs());
                }
                else
                {
                    ZapretStatusText.Text = "Отключён";
                    AppendLog("[Тест] Ни одна стратегия не прошла проверку. Проверьте подключение к интернету.");
                }
            }
            catch (OperationCanceledException)
            {
                _processManager.StopZapret();
                ZapretToggle.IsChecked = false;
                ZapretStatusText.Text = "Отключён";
                AppendLog("[Тест] Подбор стратегии остановлен пользователем.");
            }
            finally
            {
                _strategyTestCts.Dispose();
                _strategyTestCts = null;

                FindBestStrategyButton.Content = "Подобрать лучшую стратегию";
                ZapretToggle.IsEnabled = true;
                ZapretPresetComboBox.IsEnabled = true;
                VpnToggle.IsEnabled = true;

                // Возвращаем VPN, если он был включён до начала теста
                if (wasVpnRunning)
                {
                    AppendLog("[Тест] Возобновляем работу VPN...");
                    VpnToggle.IsChecked = true;
                    VpnToggle_Click(VpnToggle, new RoutedEventArgs());
                }

                UpdateTrayStates();
            }
        }

        private async void ZapretOptionToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingUi) return;

            _settings.ZapretGameFilter = GameFilterToggle.IsChecked == true;
            _settings.ZapretAllTraffic = AllTrafficToggle.IsChecked == true;

            // Если включили "Весь оставшийся трафик" в Zapret, возвращаем VPN в "Умный" режим
            if (_settings.ZapretAllTraffic && _settings.RoutingMode == "global")
            {
                _isUpdatingUi = true;
                ModeComboBox.SelectedIndex = 0;
                _isUpdatingUi = false;

                var smartMode = (ModeComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "rule";
                _settings.RoutingMode = smartMode;
                AppendLog("[Режим] VPN переключён в «Умный» режим, так как включён Zapret на весь оставшийся трафик.");

                if (_processManager.IsMihomoRunning)
                {
                    try
                    {
                        await _mihomoApi.SetRoutingModeAsync(smartMode);
                    }
                    catch (Exception ex)
                    {
                        AppendLog($"[Ошибка смены режима VPN] {ex.Message}");
                    }
                }
            }

            _configService.SaveSettings(_settings);

            if (_processManager.IsZapretRunning && ZapretPresetComboBox.SelectedItem is ZapretPreset preset)
            {
                try
                {
                    StartZapretWithOptions(preset);
                    AppendLog($"Параметры Zapret обновлены (Игровой фильтр: {(_settings.ZapretGameFilter ? "Вкл" : "Выкл")}, Весь трафик: {(_settings.ZapretAllTraffic ? "Вкл" : "Выкл")}).");
                }
                catch (Exception ex)
                {
                    AppendLog($"[Ошибка перезапуска Zapret] {ex.Message}");
                }
            }
        }

        private void StartZapretWithOptions(ZapretPreset preset)
        {
            var args = _configService.BuildZapretArguments(
                preset.Arguments,
                _settings.ZapretGameFilter,
                _settings.ZapretAllTraffic);

            _processManager.StartZapret(args);
        }

        private void ZapretPresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingUi) return;
            if (ZapretPresetComboBox.SelectedItem is not ZapretPreset preset) return;

            _settings.SelectedZapretPreset = preset.Name;
            _configService.SaveSettings(_settings);

            if (_processManager.IsZapretRunning)
            {
                try
                {
                    StartZapretWithOptions(preset);
                    AppendLog($"Применена стратегия: {preset.Name}");
                }
                catch (Exception ex)
                {
                    AppendLog($"[Ошибка перезапуска Zapret] {ex.Message}");
                }
            }
        }

        private void ComboBox_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (sender is System.Windows.Controls.ComboBox comboBox && !comboBox.IsDropDownOpen)
            {
                e.Handled = true;

                // Пробрасываем событие родителю, чтобы окно продолжало прокручиваться колесом
                var eventArg = new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                {
                    RoutedEvent = UIElement.MouseWheelEvent,
                    Source = sender
                };

                if (comboBox.Parent is UIElement parent)
                    parent.RaiseEvent(eventArg);
            }
        }

        private void ClearLogButton_Click(object sender, RoutedEventArgs e)
        {
            LogBox.Clear();
        }

        private void AppendLog(string message)
        {
            var time = DateTime.Now.ToString("HH:mm:ss");
            LogBox.AppendText($"[{time}] {message}{Environment.NewLine}");
            LogBox.ScrollToEnd();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!_isExplicitExit)
            {
                e.Cancel = true;
                Hide();

                if (!_trayHintShown)
                {
                    _trayService?.ShowHint("SplitRoute", "Клиент продолжает работать в системном трее.");
                    _trayHintShown = true;
                }
                return;
            }

            _subAutoUpdateTimer.Stop();
            _trayService?.Dispose();
            _processManager.StopMihomo();
            _processManager.StopZapret();
            base.OnClosing(e);
        }

        public void ShowFromTray()
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        }

        private void ExitApplication()
        {
            _isExplicitExit = true;
            Close();
        }

        public async void StartAutoConnect(bool startedMinimized)
        {
            if (startedMinimized)
            {
                await Task.Delay(2000);
            }

            if (_settings.AutoConnectVpn && !string.IsNullOrWhiteSpace(_settings.SubscriptionUrl))
            {
                VpnToggle.IsChecked = true;
                VpnToggle_Click(VpnToggle, new RoutedEventArgs());
            }

            if (_settings.AutoConnectZapret && ZapretPresetComboBox.SelectedItem is ZapretPreset)
            {
                ZapretToggle.IsChecked = true;
                ZapretToggle_Click(ZapretToggle, new RoutedEventArgs());
            }

            if (_settings.AutoUpdateConfigs)
            {
                _ = CheckAndUpdateConfigsAsync(force: false);
            }
        }

        private void AutoConnectOptionToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingUi) return;

            _settings.AutoConnectVpn = AutoConnectVpnToggle.IsChecked == true;
            _settings.AutoConnectZapret = AutoConnectZapretToggle.IsChecked == true;
            _configService.SaveSettings(_settings);
        }

        private void ShowLogToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingUi) return;

            _settings.ShowLog = ShowLogToggle.IsChecked == true;
            LogCard.Visibility = _settings.ShowLog ? Visibility.Visible : Visibility.Collapsed;
            _configService.SaveSettings(_settings);
        }

        private void AutostartToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingUi) return;

            bool enable = AutostartToggle.IsChecked == true;
            bool ok = AutostartService.SetEnabled(enable);

            if (!ok)
            {
                _isUpdatingUi = true;
                AutostartToggle.IsChecked = !enable;
                _isUpdatingUi = false;
                AppendLog("[Ошибка] Не удалось изменить автозапуск в Планировщике задач.");
                return;
            }

            AppendLog(enable ? "Автозапуск с Windows включён." : "Автозапуск с Windows отключён.");
        }

        private void ToggleVpnFromTray()
        {
            if (!VpnToggle.IsEnabled || _strategyTestCts != null) return;

            if (VpnToggle.IsChecked != true && string.IsNullOrWhiteSpace(SubscriptionBox.Password))
            {
                ShowFromTray();
                System.Windows.MessageBox.Show("Сначала вставьте ссылку на подписку во вкладке «Настройки».", "Нет подписки",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                UpdateTrayStates();
                return;
            }

            VpnToggle.IsChecked = !(VpnToggle.IsChecked == true);
            VpnToggle_Click(VpnToggle, new RoutedEventArgs());
        }

        private void ToggleZapretFromTray()
        {
            if (!ZapretToggle.IsEnabled || _strategyTestCts != null) return;

            ZapretToggle.IsChecked = !(ZapretToggle.IsChecked == true);
            ZapretToggle_Click(ZapretToggle, new RoutedEventArgs());
        }

        private void UpdateTrayStates()
        {
            bool busyTesting = _strategyTestCts != null;
            _trayService?.UpdateStates(
                vpnOn: VpnToggle.IsChecked == true,
                vpnEnabled: VpnToggle.IsEnabled && !busyTesting,
                zapretOn: ZapretToggle.IsChecked == true,
                zapretEnabled: ZapretToggle.IsEnabled && !busyTesting);
        }

        private void ConfigureSubAutoUpdateTimer()
        {
            _subAutoUpdateTimer.Stop();

            if (_settings.AutoUpdateSubscription && _processManager.IsMihomoRunning)
            {
                int minutes = Math.Max(15, _settings.AutoUpdateIntervalMinutes);
                _subAutoUpdateTimer.Interval = TimeSpan.FromMinutes(minutes);
                _subAutoUpdateTimer.Start();
            }
        }

        private async void SubAutoUpdateTimer_Tick(object? sender, EventArgs e)
        {
            await UpdateSubscriptionAsync(isAuto: true);
        }

        private async void RefreshSubButton_Click(object sender, RoutedEventArgs e)
        {
            await UpdateSubscriptionAsync(isAuto: false);
        }

        private async Task UpdateSubscriptionAsync(bool isAuto)
        {
            if (_isRefreshingSub || !_processManager.IsMihomoRunning || _strategyTestCts != null)
                return;

            _isRefreshingSub = true;
            RefreshSubButton.IsEnabled = false;
            ServerComboBox.IsEnabled = false;
            PingButton.IsEnabled = false;

            if (!isAuto)
                VpnStatusText.Text = "Обновление серверов...";

            try
            {
                var (updated, error) = await _mihomoApi.UpdateProvidersAsync();
                if (error != null)
                {
                    AppendLog($"{(isAuto ? "[Автообновление]" : "[Подписка]")} Ошибка: {error}");
                    return;
                }

                await RefreshProxiesAsync();
                AppendLog(isAuto
                    ? $"[Автообновление] Подписка обновлена (провайдеров: {updated})."
                    : $"[Подписка] Список серверов обновлён (провайдеров: {updated}).");
            }
            finally
            {
                _isRefreshingSub = false;
                if (_processManager.IsMihomoRunning)
                {
                    RefreshSubButton.IsEnabled = true;
                    ServerComboBox.IsEnabled = true;
                    PingButton.IsEnabled = true;
                    if (!isAuto)
                        VpnStatusText.Text = "Подключён";
                }
            }
        }

        private void AutoUpdateSubToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingUi) return;

            _settings.AutoUpdateSubscription = AutoUpdateSubToggle.IsChecked == true;
            AutoUpdateIntervalComboBox.IsEnabled = _settings.AutoUpdateSubscription;
            _configService.SaveSettings(_settings);

            ConfigureSubAutoUpdateTimer();
            AppendLog(_settings.AutoUpdateSubscription
                ? $"Автообновление подписки включено (каждые {_settings.AutoUpdateIntervalMinutes} мин)."
                : "Автообновление подписки отключено.");
        }

        private void AutoUpdateIntervalComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingUi) return;
            if (AutoUpdateIntervalComboBox.SelectedItem is not ComboBoxItem item) return;
            if (!int.TryParse(item.Tag?.ToString(), out int minutes)) return;

            _settings.AutoUpdateIntervalMinutes = minutes;
            _configService.SaveSettings(_settings);

            ConfigureSubAutoUpdateTimer();
            AppendLog($"Интервал автообновления подписки: {item.Content}.");
        }

        private void OpenListsFolderButton_Click(object sender, RoutedEventArgs e)
        {
            var listsPath = Path.Combine(AppContext.BaseDirectory, "templates", "lists");
            if (!Directory.Exists(listsPath))
            {
                AppendLog($"[Ошибка] Папка не найдена: {listsPath}");
                System.Windows.MessageBox.Show($"Папка со списками не найдена:\n{listsPath}", "Ошибка",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            Process.Start(new ProcessStartInfo { FileName = listsPath, UseShellExecute = true });
        }

        private void OpenVpnConfigButton_Click(object sender, RoutedEventArgs e)
        {
            var configPath = Path.Combine(AppContext.BaseDirectory, "templates", "base_config.yaml");
            if (!File.Exists(configPath))
            {
                AppendLog($"[Ошибка] Файл не найден: {configPath}");
                System.Windows.MessageBox.Show($"Конфиг VPN не найден:\n{configPath}", "Ошибка",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            Process.Start(new ProcessStartInfo { FileName = configPath, UseShellExecute = true });
        }
        private void AutoUpdateConfigsToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingUi) return;

            _settings.AutoUpdateConfigs = AutoUpdateConfigsToggle.IsChecked == true;
            _configService.SaveSettings(_settings);
            AppendLog(_settings.AutoUpdateConfigs
                ? "Автообновление списков и стратегий с GitHub включено."
                : "Автообновление списков и стратегий с GitHub отключено.");
        }

        private async void UpdateConfigsButton_Click(object sender, RoutedEventArgs e)
        {
            await CheckAndUpdateConfigsAsync(force: true);
        }

        private async Task CheckAndUpdateConfigsAsync(bool force)
        {
            if (_isUpdatingConfigs || _strategyTestCts != null)
                return;

            _isUpdatingConfigs = true;
            UpdateConfigsButton.IsEnabled = false;
            UpdateConfigsButton.Content = "Проверка обновлений...";

            try
            {
                var result = await _configUpdater.CheckAndUpdateAsync(
                    _configService.TemplatesDir,
                    _configService.RuntimeDir,
                    _settings.LocalConfigVersion,
                    force);

                AppendLog($"[Списки] {result.Message}");

                if (!result.Updated)
                    return;

                _settings.LocalConfigVersion = result.NewVersion;
                _configService.SaveSettings(_settings);

                // Перезагружаем стратегии Zapret в выпадающий список с сохранением текущей
                var currentPresetName = (ZapretPresetComboBox.SelectedItem as ZapretPreset)?.Name
                                        ?? _settings.SelectedZapretPreset;

                _zapretPresets = _configService.LoadZapretPresets();
                _isUpdatingUi = true;
                ZapretPresetComboBox.ItemsSource = null;
                ZapretPresetComboBox.ItemsSource = _zapretPresets;
                ZapretPresetComboBox.SelectedItem =
                    _zapretPresets.FirstOrDefault(p => p.Name == currentPresetName)
                    ?? _zapretPresets.FirstOrDefault();
                _isUpdatingUi = false;

                // Если Zapret запущен — перезапускаем с новыми списками и стратегиями
                if (_processManager.IsZapretRunning && ZapretPresetComboBox.SelectedItem is ZapretPreset preset)
                {
                    StartZapretWithOptions(preset);
                    AppendLog("[Списки] Zapret перезапущен с обновлёнными файлами.");
                }

                // Если VPN запущен — пересобираем конфиг (base_config.yaml + vpn-domains.yaml) и перезапускаем
                if (VpnToggle.IsChecked == true && VpnToggle.IsEnabled)
                {
                    AppendLog("[Списки] Перезапускаем VPN для применения обновлённого конфига и доменов...");
                    VpnToggle.IsChecked = false;
                    VpnToggle_Click(VpnToggle, new RoutedEventArgs());
                    await Task.Delay(700);
                    VpnToggle.IsChecked = true;
                    VpnToggle_Click(VpnToggle, new RoutedEventArgs());
                }
            }
            finally
            {
                _isUpdatingConfigs = false;
                UpdateConfigsButton.Content = "Обновить списки и стратегии";
                UpdateConfigsButton.IsEnabled = true;
            }
        }
    }
}