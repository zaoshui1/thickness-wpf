using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Threading;
using ThicknessStation.App.Views;
using ThicknessStation.Core.Config;
using ThicknessStation.Core.Data;
using ThicknessStation.Core.Logging;
using ThicknessStation.Core.Measure;

namespace ThicknessStation.App.ViewModels
{
    /// <summary>
    /// 主窗口：顶栏（两路串口状态 / 测量模式 / 超差与断线提示）、左侧导航、页面切换。
    /// 同时持有全局对象：参数配置、数据库、测量服务。
    /// </summary>
    public sealed class MainViewModel : Observable, IDisposable
    {
        public MainViewModel()
        {
            LoadConfig();

            TraceBus.LogDirectory = Config.ResolveLogDir();

            Store = new RecordStore();
            try
            {
                Store.Open(ConfigPaths.DatabaseFile);
            }
            catch (Exception ex)
            {
                TraceBus.Error("数据库", "打开数据库失败：" + ex.Message);
                MessageBox.Show("打开数据库失败：" + ex.Message, "测厚检测工位", MessageBoxButton.OK, MessageBoxImage.Error);
            }

            Service = new MeasurementService(Config);
            Service.ChannelChanged += OnChannelChanged;
            Service.Notice += OnServiceNotice;

            Data = new DataPageViewModel(this);
            Settings = new SettingsPageViewModel(this);
            Debug = new DebugPageViewModel(this);
            Database = new DatabasePageViewModel(this);

            Data.ModeChanged += () =>
            {
                ModeText = Data.ModeText;
            };

            _currentPage = DataPage;
            SyncTopBar();

            Service.Start();
            StartPortWatch();
        }

        // ===================== 全局对象 =====================

        public ThicknessConfig Config { get; private set; }
        public RecordStore Store { get; private set; }
        public MeasurementService Service { get; private set; }

        public DataPageViewModel Data { get; private set; }
        public SettingsPageViewModel Settings { get; private set; }
        public DebugPageViewModel Debug { get; private set; }
        public DatabasePageViewModel Database { get; private set; }

        /// <summary>配置损坏时的提示（启动时写在标题下方）。</summary>
        public string ConfigWarning { get; private set; }

        private void LoadConfig()
        {
            var result = ConfigBinStore.Load(ConfigPaths.ConfigFile);
            if (result.Ok)
            {
                Config = result.Config;
                return;
            }

            Config = ConfigBinStore.CreateDefault();

            if (result.Missing)
            {
                string error;
                if (!ConfigBinStore.Save(Config, ConfigPaths.ConfigFile, out error))
                {
                    TraceBus.Error("参数", error);
                }
                else
                {
                    ConfigBinStore.MirrorToSource(Config);
                    TraceBus.Info("参数", "首次运行，已生成默认配置文件：" + ConfigPaths.ConfigFile);
                }
                return;
            }

            // 校验失败：保留原文件不覆盖，本次按默认参数启动，允许从设置页导入备份
            ConfigWarning = result.Error;
            TraceBus.Error("参数", result.Error + "；本次按默认参数启动，原文件未覆盖");
        }

        /// <summary>设置页保存成功后调用：热生效配置。</summary>
        public void ApplyConfig(ThicknessConfig config)
        {
            if (config == null) return;
            Config = config.Clone();
            TraceBus.LogDirectory = Config.ResolveLogDir();
            Service.ApplyConfig(Config);
            Data.RefreshHint();
            SyncTopBar();
        }

        // ===================== 顶栏 =====================

        private bool _ch1Connected;
        public bool Ch1Connected { get { return _ch1Connected; } private set { if (Set(ref _ch1Connected, value)) Raise("BrokenText"); } }

        private bool _ch2Connected;
        public bool Ch2Connected { get { return _ch2Connected; } private set { if (Set(ref _ch2Connected, value)) Raise("BrokenText"); } }

        private string _modeText = "单次";
        public string ModeText { get { return _modeText; } private set { Set(ref _modeText, value); } }

        private string _alarmText = string.Empty;
        public string AlarmText { get { return _alarmText; } private set { if (Set(ref _alarmText, value)) Raise("HasAlarm"); } }

        public bool HasAlarm
        {
            get { return !string.IsNullOrEmpty(_alarmText); }
        }

        private string _brokenText = string.Empty;
        public string BrokenText { get { return _brokenText; } private set { if (Set(ref _brokenText, value)) Raise("HasBroken"); } }

        public bool HasBroken
        {
            get { return !string.IsNullOrEmpty(_brokenText); }
        }

        private void SyncTopBar()
        {
            ModeText = Data == null ? "单次" : Data.ModeText;
            UpdateBrokenText();
        }

        private void UpdateBrokenText()
        {
            var parts = new System.Collections.Generic.List<string>();
            if (Config.Sensor1.Enabled && !Ch1Connected) parts.Add("STM2-1 断开");
            if (Config.Sensor2.Enabled && !Ch2Connected) parts.Add("STM2-2 断开");
            BrokenText = parts.Count == 0 ? string.Empty : string.Join("　", parts);
        }

        /// <summary>一次测量完成后更新超差提示（Pass 时清掉）。</summary>
        public void ReportMeasurement(ThicknessResult result, string sn)
        {
            if (result == null) return;
            RunOnUi(() =>
            {
                if (result.Pass)
                {
                    AlarmText = string.Empty;
                }
                else
                {
                    AlarmText = string.Format("超差：{0} mm（{1}，范围 {2} ~ {3}）",
                        result.Thickness.ToString("0.0000"), sn,
                        Config.Judge.LowerLimitMm.ToString("0.0000"),
                        Config.Judge.UpperLimitMm.ToString("0.0000"));
                }
            });
        }

        private void OnChannelChanged(int index, bool connected, string reason)
        {
            RunOnUi(() =>
            {
                if (index == 1) Ch1Connected = connected;
                else if (index == 2) Ch2Connected = connected;

                Data.OnChannelState(index, connected, reason);
                UpdateBrokenText();
            });
        }

        private void OnServiceNotice(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            TraceBus.Info("测量", message);
        }

        private void RunOnUi(Action action)
        {
            var app = Application.Current;
            if (app == null) return;
            var dispatcher = app.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) action();
            else dispatcher.BeginInvoke(DispatcherPriority.Normal, action);
        }

        // ===================== 页面 =====================

        private object _dataView;
        private object _settingsView;
        private object _debugView;
        private object _databaseView;

        private object DataPage
        {
            get
            {
                if (_dataView == null) _dataView = new DataView { DataContext = Data };
                return _dataView;
            }
        }

        private object SettingsPage
        {
            get
            {
                if (_settingsView == null) _settingsView = new SettingsView { DataContext = Settings };
                return _settingsView;
            }
        }

        private object DebugPage
        {
            get
            {
                if (_debugView == null) _debugView = new DebugView { DataContext = Debug };
                return _debugView;
            }
        }

        private object DatabasePage
        {
            get
            {
                if (_databaseView == null) _databaseView = new DatabaseView { DataContext = Database };
                return _databaseView;
            }
        }

        private int _selectedPageIndex;
        public int SelectedPageIndex
        {
            get { return _selectedPageIndex; }
            set
            {
                if (Set(ref _selectedPageIndex, value)) CurrentPage = PageAt(value);
            }
        }

        private object _currentPage;
        public object CurrentPage
        {
            get { return _currentPage; }
            private set { Set(ref _currentPage, value); }
        }

        private object PageAt(int index)
        {
            switch (index)
            {
                case 1: return SettingsPage;
                case 2: return DebugPage;
                case 3: return DatabasePage;
                default: return DataPage;
            }
        }

        // ===================== 串口周期扫描 =====================

        /// <summary>串口周期扫描间隔：每 1.5 s 扫一次本机在位端口，插拔后最多一个周期就在下拉里看到。</summary>
        public const int PortWatchIntervalMs = 1500;

        private System.Windows.Threading.DispatcherTimer _portTimer;

        /// <summary>周期扫描是否在跑（自检与状态显示用）。</summary>
        public bool IsPortWatchRunning
        {
            get { return _portTimer != null && _portTimer.IsEnabled; }
        }

        private void StartPortWatch()
        {
            _portTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(PortWatchIntervalMs)
            };
            _portTimer.Tick += OnPortWatchTick;
            _portTimer.Start();
        }

        /// <summary>一次枚举，分发到设置页与调试页两路下拉；三处共用同一份在位判定。</summary>
        private void OnPortWatchTick(object sender, EventArgs e)
        {
            // 有下拉正展开时不动候选列表：列表在用户眼前被重建，点条目就会选不中
            if (Behaviors.ComboOpenState.AnyOpen) return;

            List<string> ports;
            try { ports = new List<string>(ThicknessStation.Core.Serial.Stm2Client.GetPortNames()); }
            catch (Exception ex) { TracePortWatch("枚举串口失败：" + ex.Message); return; }

            try { Settings.SyncPorts(ports); }
            catch (Exception ex) { TracePortWatch("设置页同步失败：" + ex.Message); }

            try { Debug.Sensor1.SyncPorts(ports); }
            catch (Exception ex) { TracePortWatch("调试页传感器1同步失败：" + ex.Message); }

            try { Debug.Sensor2.SyncPorts(ports); }
            catch (Exception ex) { TracePortWatch("调试页传感器2同步失败：" + ex.Message); }
        }

        private string _lastPortWatchError;
        private DateTime _lastPortWatchErrorAt;

        // 周期扫描的异常不再静默吞掉：同类错误 10 秒内只写一次，避免刷屏又能追到原因
        private void TracePortWatch(string message)
        {
            var now = DateTime.Now;
            if (message == _lastPortWatchError && (now - _lastPortWatchErrorAt).TotalSeconds < 10) return;
            _lastPortWatchError = message;
            _lastPortWatchErrorAt = now;
            try { TraceBus.Error("串口扫描", message); } catch { }
        }

        public void Shutdown()
        {
            if (_portTimer != null)
            {
                try { _portTimer.Stop(); } catch { }
                try { _portTimer.Tick -= OnPortWatchTick; } catch { }
            }
            try { Data.StopContinuous(); } catch { }
            try { Data.Dispose(); } catch { }
            try { Debug.Dispose(); } catch { }
            try { Service.Dispose(); } catch { }
            try { Store.Dispose(); } catch { }
        }

        public void Dispose()
        {
            Shutdown();
        }
    }
}
