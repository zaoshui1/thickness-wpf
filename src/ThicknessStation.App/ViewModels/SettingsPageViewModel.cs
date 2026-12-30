using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Win32;
using System.Windows;
using ThicknessStation.App.Controls;
using ThicknessStation.Core.Config;
using ThicknessStation.Core.Logging;
using ThicknessStation.Core.Serial;

namespace ThicknessStation.App.ViewModels
{
    /// <summary>
    /// 设置页：串口参数 / 测量参数 / 判定参数 / 文件与命名，全部写本地 bin 文件。
    /// 保存时只弹“是否保存”确认框，改动明细写进页面下方的变更记录与全局日志。
    /// </summary>
    public sealed class SettingsPageViewModel : Observable, Behaviors.IPortListRefresh
    {
        private readonly MainViewModel _owner;

        public SettingsPageViewModel(MainViewModel owner)
        {
            _owner = owner;

            Commands.Save = new RelayCommand(Save);
            Commands.Restore = new RelayCommand(RestoreDefaults);
            Commands.Export = new RelayCommand(Export);
            Commands.Import = new RelayCommand(Import);
            Commands.RefreshPorts = new RelayCommand(RefreshPorts);
            Commands.ScanPorts = new RelayCommand(ScanPorts);

            BaudRates = new ObservableCollection<int> { 9600, 19200, 38400, 115200, 460800 };
            Ports = new ObservableCollection<string>();
            LinkModes = new ObservableCollection<string> { ModeTwoPorts, ModeOnePort };

            LoadFromConfig(owner.Config);
        }

        public SettingsCommands Commands { get; private set; } = new SettingsCommands();

        public ObservableCollection<int> BaudRates { get; private set; }
        public ObservableCollection<string> Ports { get; private set; }

        // ===================== 连接方式 =====================

        public const string ModeTwoPorts = "两个串口（各带自己的 ID）";
        public const string ModeOnePort = "一个串口（两个 ID 共挂一条总线）";

        public ObservableCollection<string> LinkModes { get; private set; }

        private string _selectedLinkMode = ModeTwoPorts;
        /// <summary>连接方式下拉：两个串口 / 一个串口两个 ID。</summary>
        public string SelectedLinkMode
        {
            get { return _selectedLinkMode; }
            set
            {
                if (value == null) return;
                if (!Set(ref _selectedLinkMode, value)) return;

                Raise("IsTwoPorts");
                Raise("LinkModeHint");
                Raise("PortHint");

                if (_loading) return;

                // 切到一个串口时，第二路立刻跟着第一路的口与波特率走，界面上不再出现“两个口”的错觉
                if (!IsTwoPorts)
                {
                    if (!string.IsNullOrWhiteSpace(Port1)) Port2 = Port1;
                    if (Baud1 > 0) Baud2 = Baud1;
                }
            }
        }

        /// <summary>true = 两个串口（原来的方式）；false = 一个串口两个 ID。</summary>
        public bool IsTwoPorts
        {
            get { return string.Equals(_selectedLinkMode, ModeTwoPorts, StringComparison.Ordinal); }
        }

        public SensorLinkMode CurrentLinkMode
        {
            get { return IsTwoPorts ? SensorLinkMode.TwoPorts : SensorLinkMode.OnePortShared; }
        }

        public string LinkModeHint
        {
            get
            {
                return IsTwoPorts
                    ? "两个串口：上、下传感器各占一个串口，各自带自己的 ID，互不影响。"
                    : "一个串口两个 ID：两路同挂一条总线，读位移按 ID 寻址（01_MEASURE / 02_MEASURE），ID 上限 99 且不能相同；串口号与波特率以串口 1 为准。";
            }
        }

        public string PortHint
        {
            get
            {
                return IsTwoPorts
                    ? "两路设备 ID 不能相同（1~254）。ASCII 指令集里 ID 只决定读取按哪个 ID 寻址；调试页临时改 ID 不会写回这里，需在此同步。"
                    : "两路设备 ID 不能相同（1~99）。读取按 ID 寻址，两路共用同一串口的收发锁，同一时刻总线上只有一帧。";
            }
        }

        // ===================== 串口参数 =====================

        private string _port1;
        public string Port1
        {
            get { return _port1; }
            set
            {
                if (value == null) return;
                if (_port1 == value) return;
                string old = _port1;
                Set(ref _port1, value);
                OnPortPicked(1, old, value);

                // 一个串口两个 ID 时第二路就是同一个口，第一路改了立刻跟上（不走回执，避免重复提示）
                if (!IsTwoPorts && !_loading)
                {
                    _port2 = value;
                    Raise("Port2");
                }
            }
        }

        private int _baud1;
        public int Baud1
        {
            get { return _baud1; }
            set
            {
                if (!Set(ref _baud1, value)) return;
                if (!IsTwoPorts && !_loading)
                {
                    _baud2 = value;
                    Raise("Baud2");
                }
            }
        }

        private string _slave1;
        public string Slave1 { get { return _slave1; } set { Set(ref _slave1, value); } }

        private bool _enabled1;
        public bool Enabled1 { get { return _enabled1; } set { Set(ref _enabled1, value); } }

        private string _port2;
        public string Port2
        {
            get { return _port2; }
            set
            {
                if (value == null) return;
                if (_port2 == value) return;
                string old = _port2;
                Set(ref _port2, value);
                OnPortPicked(2, old, value);
            }
        }

        private int _baud2;
        public int Baud2 { get { return _baud2; } set { Set(ref _baud2, value); } }

        private string _slave2;
        public string Slave2 { get { return _slave2; } set { Set(ref _slave2, value); } }

        private bool _enabled2;
        public bool Enabled2 { get { return _enabled2; } set { Set(ref _enabled2, value); } }

        // ===================== 测量参数 =====================

        private string _baseGap;
        public string BaseGap { get { return _baseGap; } set { Set(ref _baseGap, value); } }

        private string _offset;
        public string Offset { get { return _offset; } set { Set(ref _offset, value); } }

        private bool _offsetInJudge;
        public bool OffsetInJudge { get { return _offsetInJudge; } set { Set(ref _offsetInJudge, value); } }

        private string _pollInterval;
        public string PollInterval { get { return _pollInterval; } set { Set(ref _pollInterval, value); } }

        private string _syncWindow;
        public string SyncWindow { get { return _syncWindow; } set { Set(ref _syncWindow, value); } }

        private string _brokenAfterFailures;
        public string BrokenAfterFailures { get { return _brokenAfterFailures; } set { Set(ref _brokenAfterFailures, value); } }

        private string _rangeMin;
        public string RangeMin { get { return _rangeMin; } set { Set(ref _rangeMin, value); } }

        private string _rangeMax;
        public string RangeMax { get { return _rangeMax; } set { Set(ref _rangeMax, value); } }

        private string _maxJump;
        public string MaxJump { get { return _maxJump; } set { Set(ref _maxJump, value); } }

        // ===================== 判定参数 =====================

        private string _upperLimit;
        public string UpperLimit { get { return _upperLimit; } set { Set(ref _upperLimit, value); } }

        private string _lowerLimit;
        public string LowerLimit { get { return _lowerLimit; } set { Set(ref _lowerLimit, value); } }

        // ===================== 文件与命名 =====================

        private string _reportDir;
        public string ReportDir { get { return _reportDir; } set { Set(ref _reportDir, value); } }

        private string _logDir;
        public string LogDir { get { return _logDir; } set { Set(ref _logDir, value); } }

        private string _snPrefix;
        public string SnPrefix { get { return _snPrefix; } set { Set(ref _snPrefix, value); } }

        // ===================== 页面状态 =====================

        private string _errorText = string.Empty;
        public string ErrorText { get { return _errorText; } private set { if (Set(ref _errorText, value)) Raise("HasError"); } }

        public bool HasError
        {
            get { return !string.IsNullOrEmpty(_errorText); }
        }

        private string _changeLog = "本次启动后尚未保存过参数。";
        public string ChangeLog { get { return _changeLog; } private set { Set(ref _changeLog, value); } }

        public string ConfigPathText
        {
            get { return ConfigPaths.ConfigFile; }
        }

        private string _detectedPortsText = "本机端口：--";
        public string DetectedPortsText { get { return _detectedPortsText; } private set { Set(ref _detectedPortsText, value); } }

        /// <summary>最近一次下拉选择/扫描的即时回执，界面上一直可见，选一次就更新一次。</summary>
        private string _portPickText = string.Empty;
        public string PortPickText { get { return _portPickText; } private set { Set(ref _portPickText, value); } }

        // ===================== 载入 / 保存 =====================

        /// <summary>载入配置期间不回执：那时串口列表还没枚举，判“在位”会误报未检测到。</summary>
        private bool _loading;

        public void LoadFromConfig(ThicknessConfig config)
        {
            _loading = true;
            SelectedLinkMode = config.LinkMode == SensorLinkMode.OnePortShared ? ModeOnePort : ModeTwoPorts;

            Port1 = config.Sensor1.Port;
            Baud1 = config.Sensor1.BaudRate;
            Slave1 = config.Sensor1.SlaveId.ToString();
            Enabled1 = config.Sensor1.Enabled;

            Port2 = config.Sensor2.Port;
            Baud2 = config.Sensor2.BaudRate;
            Slave2 = config.Sensor2.SlaveId.ToString();
            Enabled2 = config.Sensor2.Enabled;

            BaseGap = config.Measure.BaseGapMm.ToString("0.####", CultureInfo.InvariantCulture);
            Offset = config.Measure.OffsetMm.ToString("0.####", CultureInfo.InvariantCulture);
            OffsetInJudge = config.Measure.OffsetInJudge;
            PollInterval = config.Measure.PollIntervalMs.ToString();
            SyncWindow = config.Measure.SyncWindowMs.ToString();
            BrokenAfterFailures = config.Comm.BrokenAfterFailures.ToString();
            RangeMin = config.Measure.RangeMinMm.ToString("0.####", CultureInfo.InvariantCulture);
            RangeMax = config.Measure.RangeMaxMm.ToString("0.####", CultureInfo.InvariantCulture);
            MaxJump = config.Measure.MaxJumpPercent.ToString("0.#", CultureInfo.InvariantCulture);

            UpperLimit = config.Judge.UpperLimitMm.ToString("0.####", CultureInfo.InvariantCulture);
            LowerLimit = config.Judge.LowerLimitMm.ToString("0.####", CultureInfo.InvariantCulture);

            ReportDir = config.Files.ReportDir;
            LogDir = config.Files.LogDir;
            SnPrefix = config.Files.SnPrefix;

            RefreshPorts();
            _loading = false;
            PortPickText = string.Empty;
            ErrorText = string.Empty;
        }

        public void RefreshPorts()
        {
            RefreshPortsCore(false);
        }

        /// <summary>“扫描串口”按钮与下拉弹出前用：现场枚举一次再同步。</summary>
        private void RefreshPortsCore(bool stamp)
        {
            var ports = new List<string>();
            try
            {
                ports.AddRange(Stm2Client.GetPortNames());
            }
            catch { }

            ApplyPorts(ports);
            UpdateDetectedText(ports, stamp);
        }

        /// <summary>周期扫描回调：外部已枚举好的在位端口，增量同步；只在列表真变了才更新提示与写日志。</summary>
        public void SyncPorts(IList<string> ports)
        {
            if (ports == null) return;

            string before = string.Join(",", Ports);
            ApplyPorts(ports);
            if (string.Join(",", Ports) == before) return;

            UpdateDetectedText(ports, false);
            TraceBus.Info("参数", string.Format("串口列表变化：本机在位 {0} 个（{1}），当前配置 串口1={2}、串口2={3}",
                Ports.Count, Ports.Count == 0 ? "无" : string.Join("、", Ports), Port1 ?? "空", Port2 ?? "空"));
        }

        /// <summary>
        /// 增量同步候选列表：在位端口按顺序排前面，当前配置值即使不在位也保留在最后。
        /// 配置值必须留在列表里，否则下拉找不到匹配项，框内会继续显示旧值或变空白——就是“选了不更新”。
        /// </summary>
        private void ApplyPorts(IList<string> ports)
        {
            var target = new List<string>(ports);
            if (!string.IsNullOrWhiteSpace(Port1) && !target.Contains(Port1)) target.Add(Port1);
            if (!string.IsNullOrWhiteSpace(Port2) && !target.Contains(Port2)) target.Add(Port2);

            for (int i = Ports.Count - 1; i >= 0; i--)
            {
                if (!target.Contains(Ports[i])) Ports.RemoveAt(i);
            }
            for (int i = 0; i < target.Count; i++)
            {
                if (i < Ports.Count && Ports[i] == target[i]) continue;
                int existing = Ports.IndexOf(target[i]);
                if (existing >= 0) Ports.Move(existing, i);
                else Ports.Insert(i, target[i]);
            }
        }

        private void UpdateDetectedText(IList<string> ports, bool stamp)
        {
            string text = ports.Count == 0
                ? "本机端口：未检测到串口"
                : "本机端口：" + string.Join("、", ports);

            var missing = new List<string>();
            if (!string.IsNullOrWhiteSpace(Port1) && !ports.Contains(Port1)) missing.Add(Port1 + "（串口1）");
            if (!string.IsNullOrWhiteSpace(Port2) && !ports.Contains(Port2)) missing.Add(Port2 + "（串口2）");
            if (missing.Count > 0)
            {
                text += "　｜　当前配置的 " + string.Join("、", missing) + " 本机未检测到，请重新选择";
            }
            if (stamp) text += "　（扫描于 " + DateTime.Now.ToString("HH:mm:ss") + "）";
            DetectedPortsText = text;
        }

        /// <summary>“扫描端口”按钮：重扫本机串口，并给出扫描时间与数量的可见回执 + 日志。</summary>
        public void ScanPorts()
        {
            RefreshPortsCore(true);

            if (Ports.Count == 0)
            {
                PortPickText = "已扫描 " + DateTime.Now.ToString("HH:mm:ss") + "：本机未检测到任何串口，请检查 USB 转串口线与驱动";
                TraceBus.Error("参数", "扫描串口：本机未检测到任何串口");
                return;
            }

            string joined = string.Join("、", Ports);
            PortPickText = string.Format("已扫描 {0:HH:mm:ss}：本机在位 {1} 个串口（{2}）", DateTime.Now, Ports.Count, joined);
            TraceBus.Info("参数", string.Format("扫描串口：本机在位 {0} 个（{1}），当前配置 串口1={2}、串口2={3}",
                Ports.Count, joined, Port1 ?? "空", Port2 ?? "空"));
        }

        /// <summary>下拉每次选中都留回执：界面上一行即时文字 + 一条日志，避免“选了像没反应”。</summary>
        private void OnPortPicked(int index, string oldValue, string newValue)
        {
            if (_loading) return;
            bool present = Ports.Contains(newValue);
            PortPickText = string.Format("串口{0} 已选 {1}{2}　·　{3:HH:mm:ss}",
                index, newValue,
                present ? "（本机在位）" : "（本机未检测到，保存后按该端口重连）",
                DateTime.Now);
            TraceBus.Info("参数", string.Format("设置页：串口{0} 串口号 {1} → {2}{3}",
                index,
                string.IsNullOrEmpty(oldValue) ? "空" : oldValue,
                newValue,
                present ? string.Empty : "（本机未检测到）"));
        }

        /// <summary>把界面值拼成配置对象；输入不合法返回 null 并给 ErrorText。</summary>
        private ThicknessConfig BuildConfig()
        {
            var config = _owner.Config.Clone();

            int slave1, slave2, poll, sync, brokenAfter;
            double gap, offset, rangeMin, rangeMax, jump, upper, lower;

            if (!int.TryParse(Slave1, out slave1) || !int.TryParse(Slave2, out slave2))
            {
                ErrorText = "设备 ID 必须是整数";
                return null;
            }
            if (!int.TryParse(PollInterval, out poll) || poll < 20)
            {
                ErrorText = "轮询周期必须是 ≥ 20 的整数（ms）";
                return null;
            }
            if (!int.TryParse(SyncWindow, out sync) || sync < 1 || sync > 500)
            {
                ErrorText = "同步时间窗必须是 1 ~ 500 的整数（ms）";
                return null;
            }
            if (!int.TryParse(BrokenAfterFailures, out brokenAfter) || brokenAfter < 1 || brokenAfter > 100)
            {
                ErrorText = "断开判定必须是 1 ~ 100 的整数（连续几轮读取都没应答才判断开）";
                return null;
            }
            if (!TryDouble(BaseGap, out gap))
            {
                ErrorText = "基准间距 L 必须是数字（mm）";
                return null;
            }
            if (!TryDouble(Offset, out offset))
            {
                ErrorText = "修正偏差必须是数字（mm，可为负）";
                return null;
            }
            if (!TryDouble(RangeMin, out rangeMin) || !TryDouble(RangeMax, out rangeMax) || rangeMin >= rangeMax)
            {
                ErrorText = "量程下限必须小于量程上限";
                return null;
            }
            if (!TryDouble(MaxJump, out jump) || jump <= 0 || jump > 100)
            {
                ErrorText = "跳变阈值必须在 0 ~ 100（量程百分比）之间";
                return null;
            }
            if (!TryDouble(UpperLimit, out upper) || !TryDouble(LowerLimit, out lower))
            {
                ErrorText = "判断上下限必须是数字（mm）";
                return null;
            }

            config.LinkMode = CurrentLinkMode;

            config.Sensor1.Port = (Port1 ?? string.Empty).Trim();
            config.Sensor1.BaudRate = Baud1;
            config.Sensor1.SlaveId = slave1;
            config.Sensor1.Enabled = Enabled1;

            config.Sensor2.Port = (Port2 ?? string.Empty).Trim();
            config.Sensor2.BaudRate = Baud2;
            config.Sensor2.SlaveId = slave2;
            config.Sensor2.Enabled = Enabled2;

            // 一个串口两个 ID：两路必须落在同一个口、同一波特率上，以串口 1 为准
            if (config.LinkMode == SensorLinkMode.OnePortShared)
            {
                config.Sensor2.Port = config.Sensor1.Port;
                config.Sensor2.BaudRate = config.Sensor1.BaudRate;
            }

            config.Measure.BaseGapMm = gap;
            config.Measure.OffsetMm = offset;
            config.Measure.OffsetInJudge = OffsetInJudge;
            config.Measure.PollIntervalMs = poll;
            config.Measure.SyncWindowMs = sync;
            config.Comm.BrokenAfterFailures = brokenAfter;
            config.Measure.RangeMinMm = rangeMin;
            config.Measure.RangeMaxMm = rangeMax;
            config.Measure.MaxJumpPercent = jump;

            config.Judge.UpperLimitMm = upper;
            config.Judge.LowerLimitMm = lower;

            config.Files.ReportDir = (ReportDir ?? string.Empty).Trim();
            config.Files.LogDir = (LogDir ?? string.Empty).Trim();
            config.Files.SnPrefix = (SnPrefix ?? string.Empty).Trim();

            string error = config.Validate();
            if (error != null)
            {
                ErrorText = error;
                return null;
            }

            ErrorText = string.Empty;
            return config;
        }

        private void Save()
        {
            var config = BuildConfig();
            if (config == null) return;

            var window = Application.Current == null ? null : Application.Current.MainWindow;
            if (!Dialogs.Confirm(window, "保存参数", "是否保存当前参数？")) return;

            string error;
            if (!ConfigBinStore.Save(config, ConfigPaths.ConfigFile, out error))
            {
                ErrorText = error;
                TraceBus.Error("参数", error);
                MessageBox.Show(error, "保存失败", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            ConfigBinStore.MirrorToSource(config);

            var changes = Diff(_owner.Config, config);
            if (changes.Count == 0)
            {
                ChangeLog = DateTime.Now.ToString("HH:mm:ss") + "　参数已保存（无改动）";
                TraceBus.Info("参数", "参数已保存（无改动）");
            }
            else
            {
                var sb = new StringBuilder();
                sb.Append(DateTime.Now.ToString("HH:mm:ss")).Append("　已保存，改动 ").Append(changes.Count).Append(" 项：");
                foreach (var change in changes)
                {
                    sb.Append(Environment.NewLine).Append("　• ").Append(change);
                    TraceBus.Info("参数", change);
                }
                ChangeLog = sb.ToString();
            }

            _owner.ApplyConfig(config);
            LoadFromConfig(config);   // 回填规范化后的值（地址、小数位等）
            ErrorText = string.Empty;
        }

        private void RestoreDefaults()
        {
            var window = Application.Current == null ? null : Application.Current.MainWindow;
            if (!Dialogs.Confirm(window, "恢复默认", "将全部参数恢复为默认值（不自动保存）。是否继续？")) return;

            var defaults = ConfigBinStore.CreateDefault();
            // 保留当前串口号与连接方式，避免恢复默认后要重新找端口、重新接线
            defaults.LinkMode = CurrentLinkMode;
            defaults.Sensor1.Port = Port1;
            defaults.Sensor2.Port = Port2;

            LoadFromConfig(defaults);
            ChangeLog = DateTime.Now.ToString("HH:mm:ss") + "　已恢复默认值，核对后点保存生效。";
            TraceBus.Info("参数", "恢复默认参数（未保存）");
        }

        private void Export()
        {
            var config = BuildConfig();
            if (config == null) return;

            var dialog = new SaveFileDialog
            {
                Title = "导出参数配置",
                Filter = "测厚参数文件 (*.bin)|*.bin|所有文件 (*.*)|*.*",
                FileName = "thickness_" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".bin"
            };
            if (dialog.ShowDialog() != true) return;

            string error;
            if (ConfigBinStore.Save(config, dialog.FileName, out error))
            {
                ChangeLog = DateTime.Now.ToString("HH:mm:ss") + "　已导出配置：" + dialog.FileName;
                TraceBus.Info("参数", "导出配置：" + dialog.FileName);
            }
            else
            {
                ErrorText = error;
            }
        }

        private void Import()
        {
            var dialog = new OpenFileDialog
            {
                Title = "导入参数配置",
                Filter = "测厚参数文件 (*.bin)|*.bin|所有文件 (*.*)|*.*"
            };
            if (dialog.ShowDialog() != true) return;

            var result = ConfigBinStore.Load(dialog.FileName);
            if (!result.Ok || result.Config == null)
            {
                ErrorText = result.Error;
                MessageBox.Show(result.Error, "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            LoadFromConfig(result.Config);
            ChangeLog = DateTime.Now.ToString("HH:mm:ss") + "　已载入备份配置：" + dialog.FileName + "，核对后点保存生效。";
            TraceBus.Info("参数", "导入备份配置（未保存）：" + dialog.FileName);
        }

        // ===================== 差异清单 =====================

        private static List<string> Diff(ThicknessConfig oldConfig, ThicknessConfig newConfig)
        {
            var list = new List<string>();
            Compare(list, "连接方式",
                oldConfig.LinkMode == SensorLinkMode.OnePortShared ? "一个串口（两个 ID）" : "两个串口",
                newConfig.LinkMode == SensorLinkMode.OnePortShared ? "一个串口（两个 ID）" : "两个串口");
            Compare(list, "串口1 串口号", oldConfig.Sensor1.Port, newConfig.Sensor1.Port);
            Compare(list, "串口1 波特率", oldConfig.Sensor1.BaudRate.ToString(), newConfig.Sensor1.BaudRate.ToString());
            Compare(list, "串口1 设备 ID", oldConfig.Sensor1.SlaveId.ToString(), newConfig.Sensor1.SlaveId.ToString());
            Compare(list, "串口1 启用", oldConfig.Sensor1.Enabled ? "是" : "否", newConfig.Sensor1.Enabled ? "是" : "否");

            Compare(list, "串口2 串口号", oldConfig.Sensor2.Port, newConfig.Sensor2.Port);
            Compare(list, "串口2 波特率", oldConfig.Sensor2.BaudRate.ToString(), newConfig.Sensor2.BaudRate.ToString());
            Compare(list, "串口2 设备 ID", oldConfig.Sensor2.SlaveId.ToString(), newConfig.Sensor2.SlaveId.ToString());
            Compare(list, "串口2 启用", oldConfig.Sensor2.Enabled ? "是" : "否", newConfig.Sensor2.Enabled ? "是" : "否");

            Compare(list, "基准间距 L（mm）",
                oldConfig.Measure.BaseGapMm.ToString("0.0000"), newConfig.Measure.BaseGapMm.ToString("0.0000"));
            Compare(list, "修正偏差（mm）",
                oldConfig.Measure.OffsetMm.ToString("0.0000"), newConfig.Measure.OffsetMm.ToString("0.0000"));
            Compare(list, "修正后参与判定", oldConfig.Measure.OffsetInJudge ? "是" : "否", newConfig.Measure.OffsetInJudge ? "是" : "否");
            Compare(list, "轮询周期（ms）", oldConfig.Measure.PollIntervalMs.ToString(), newConfig.Measure.PollIntervalMs.ToString());
            Compare(list, "同步时间窗（ms）", oldConfig.Measure.SyncWindowMs.ToString(), newConfig.Measure.SyncWindowMs.ToString());
            Compare(list, "断开判定（连续失败轮数）", oldConfig.Comm.BrokenAfterFailures.ToString(), newConfig.Comm.BrokenAfterFailures.ToString());
            Compare(list, "量程下限（mm）", oldConfig.Measure.RangeMinMm.ToString("0.####"), newConfig.Measure.RangeMinMm.ToString("0.####"));
            Compare(list, "量程上限（mm）", oldConfig.Measure.RangeMaxMm.ToString("0.####"), newConfig.Measure.RangeMaxMm.ToString("0.####"));
            Compare(list, "跳变阈值（%）", oldConfig.Measure.MaxJumpPercent.ToString("0.#"), newConfig.Measure.MaxJumpPercent.ToString("0.#"));

            Compare(list, "判断上限（mm）", oldConfig.Judge.UpperLimitMm.ToString("0.0000"), newConfig.Judge.UpperLimitMm.ToString("0.0000"));
            Compare(list, "判断下限（mm）", oldConfig.Judge.LowerLimitMm.ToString("0.0000"), newConfig.Judge.LowerLimitMm.ToString("0.0000"));

            Compare(list, "报表目录", oldConfig.Files.ReportDir, newConfig.Files.ReportDir);
            Compare(list, "日志目录", oldConfig.Files.LogDir, newConfig.Files.LogDir);
            Compare(list, "工件号前缀", oldConfig.Files.SnPrefix, newConfig.Files.SnPrefix);

            return list;
        }

        private static void Compare(List<string> list, string name, string before, string after)
        {
            if (string.Equals(before ?? string.Empty, after ?? string.Empty, StringComparison.Ordinal)) return;
            list.Add(string.Format("{0}：{1} → {2}", name,
                string.IsNullOrEmpty(before) ? "(空)" : before,
                string.IsNullOrEmpty(after) ? "(空)" : after));
        }

        private static bool TryDouble(string text, out double value)
        {
            return double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value);
        }
    }

    public sealed class SettingsCommands
    {
        public RelayCommand Save { get; set; }
        public RelayCommand Restore { get; set; }
        public RelayCommand Export { get; set; }
        public RelayCommand Import { get; set; }
        public RelayCommand RefreshPorts { get; set; }
        public RelayCommand ScanPorts { get; set; }
    }
}
