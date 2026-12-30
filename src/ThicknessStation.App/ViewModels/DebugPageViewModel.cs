using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using ThicknessStation.App.Controls;
using ThicknessStation.Core.Config;
using ThicknessStation.Core.Data;
using ThicknessStation.Core.Logging;
using ThicknessStation.Core.Report;
using ThicknessStation.Core.Serial;

namespace ThicknessStation.App.ViewModels
{
    /// <summary>
    /// 调试页（需求 2.8）：IF-01 / IF-02 各一套独立串口调试，IF-03 SQLite 只读预览，IF-04 报表与 bin 文件。
    /// 调试页的串口/地址改动只对当前连接生效，退出即失效，不写回配置文件。
    /// </summary>
    public sealed class DebugPageViewModel : Observable, IDisposable
    {
        public DebugPageViewModel(MainViewModel owner)
        {
            Sensor1 = new SensorDebugViewModel(owner, 1);
            Sensor2 = new SensorDebugViewModel(owner, 2);
            _owner = owner;

            Commands.Query = new RelayCommand(QuerySqlite);
            Commands.ExecuteSql = new RelayCommand(ExecuteSql);
            Commands.RefreshInfo = new RelayCommand(RefreshSqliteInfo);
            Commands.GenerateSample = new RelayCommand(GenerateSample);
            Commands.OpenReportDir = new RelayCommand(OpenReportDir);
            Commands.LoadBin = new RelayCommand(LoadBin);

            SqlText = "SELECT rowid, Time, SN, Value1, Value2, Thickness, Result FROM Product ORDER BY rowid DESC LIMIT 20;";
            SamplePath = Path.Combine(owner.Config.ResolveReportDir(), "样板报表.xlsx");
            BinPath = ConfigPaths.ConfigFile;

            RefreshSqliteInfo();
            RefreshBinInfo();
        }

        private readonly MainViewModel _owner;

        public SensorDebugViewModel Sensor1 { get; private set; }
        public SensorDebugViewModel Sensor2 { get; private set; }

        public DebugCommands Commands { get; private set; } = new DebugCommands();

        // ===================== IF-03 SQLite =====================

        private string _sqlText;
        public string SqlText { get { return _sqlText; } set { Set(ref _sqlText, value); } }

        private string _previewText = "（尚未执行查询）";
        public string PreviewText { get { return _previewText; } private set { Set(ref _previewText, value); } }

        private string _recordCountText = "--";
        public string RecordCountText { get { return _recordCountText; } private set { Set(ref _recordCountText, value); } }

        private string _lastRecordText = "--";
        public string LastRecordText { get { return _lastRecordText; } private set { Set(ref _lastRecordText, value); } }

        private void RefreshSqliteInfo()
        {
            try
            {
                long count = _owner.Store.CountAll();
                RecordCountText = count + " 条";

                var last = _owner.Store.GetLast();
                LastRecordText = last == null
                    ? "（暂无记录）"
                    : string.Format("{0}　SN {1}　厚度 {2} mm　{3}", last.TimeText, last.Sn, last.ThicknessText, last.Result);
            }
            catch (Exception ex)
            {
                RecordCountText = "读取失败";
                LastRecordText = ex.Message;
            }
        }

        private void QuerySqlite()
        {
            var preview = _owner.Store.Preview(SqlText, 50);
            if (!preview.Ok)
            {
                PreviewText = "查询失败：" + preview.Error;
                return;
            }

            var sb = new StringBuilder();
            if (preview.Rows.Count == 0)
            {
                sb.Append("（查询无结果）");
            }
            else
            {
                sb.AppendLine(string.Join(" | ", preview.Columns));
                sb.AppendLine(new string('-', Math.Min(120, Math.Max(20, preview.Columns.Length * 12))));
                foreach (var row in preview.Rows)
                {
                    sb.AppendLine(string.Join(" | ", row));
                }
                if (preview.Rows.Count >= 50) sb.AppendLine("…… 仅显示前 50 行");
            }
            PreviewText = sb.ToString();
            TraceBus.Info("调试", "SQLite 预览：" + SqlText);
        }

        /// <summary>
        /// IF-03 执行语句：查询类（SELECT / PRAGMA 只读）直接预览；
        /// 写类语句（INSERT / UPDATE / DELETE / DROP 等）先弹确认，再执行并把影响行数与语句写日志。
        /// </summary>
        private void ExecuteSql()
        {
            string sql = (SqlText ?? string.Empty).Trim().TrimEnd(';').Trim();
            if (sql.Length == 0)
            {
                PreviewText = "请输入要执行的语句";
                return;
            }

            string keyword = FirstKeyword(sql).ToUpperInvariant();
            if (!IsWriteStatement(keyword))
            {
                QuerySqlite();
                return;
            }

            var window = Application.Current == null ? null : Application.Current.MainWindow;
            if (!Dialogs.Confirm(window, "执行写语句",
                string.Format("该语句会修改数据库（{0} 语句），执行后不可撤销。是否继续？", keyword))) return;

            try
            {
                int affected = _owner.Store.Execute(sql);
                PreviewText = string.Format("[执行成功] {0} 语句，影响 {1} 行。{2}{3}",
                    keyword, affected, Environment.NewLine, sql);
                TraceBus.Info("调试", string.Format("SQLite 写语句：{0}，影响 {1} 行，语句：{2}", keyword, affected, sql));
                RefreshSqliteInfo();
            }
            catch (Exception ex)
            {
                PreviewText = string.Format("[执行失败] {0}{1}{2}", ex.Message, Environment.NewLine, sql);
                TraceBus.Error("调试", "SQLite 写语句失败：" + sql + "，原因：" + ex.Message);
            }
        }

        private static string FirstKeyword(string sql)
        {
            int i = 0;
            while (i < sql.Length && char.IsWhiteSpace(sql[i])) i++;
            int start = i;
            while (i < sql.Length && (char.IsLetter(sql[i]) || sql[i] == '_')) i++;
            return start == i ? string.Empty : sql.Substring(start, i - start);
        }

        private static bool IsWriteStatement(string keyword)
        {
            switch (keyword)
            {
                case "INSERT":
                case "UPDATE":
                case "DELETE":
                case "REPLACE":
                case "DROP":
                case "ALTER":
                case "CREATE":
                case "VACUUM":
                case "ATTACH":
                case "DETACH":
                    return true;
                default:
                    return false;
            }
        }

        // ===================== IF-04 报表与文件 =====================

        private string _samplePath;
        public string SamplePath { get { return _samplePath; } set { Set(ref _samplePath, value); } }

        private string _binPath;
        public string BinPath { get { return _binPath; } set { Set(ref _binPath, value); } }

        private string _binInfo = "（尚未读取）";
        public string BinInfo { get { return _binInfo; } private set { Set(ref _binInfo, value); } }

        private void GenerateSample()
        {
            var dialog = new SaveFileDialog
            {
                Title = "生成样板报表",
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                FileName = string.IsNullOrWhiteSpace(SamplePath) ? "样板报表.xlsx" : Path.GetFileName(SamplePath),
                InitialDirectory = _owner.Config.ResolveReportDir()
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                string path = ReportService.WriteSample(_owner.Config, dialog.FileName);
                SamplePath = path;
                TraceBus.Info("调试", "已生成样板报表：" + path);
                MessageBox.Show("样板报表已生成：" + path, "报表", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                TraceBus.Error("调试", "生成样板报表失败：" + ex.Message);
                MessageBox.Show("生成失败：" + ex.Message, "报表", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenReportDir()
        {
            try
            {
                string dir = _owner.Config.ResolveReportDir();
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception ex)
            {
                TraceBus.Error("调试", "打开报表目录失败：" + ex.Message);
            }
        }

        private void LoadBin()
        {
            var dialog = new OpenFileDialog
            {
                Title = "读取参数 bin 文件",
                Filter = "测厚参数文件 (*.bin)|*.bin|所有文件 (*.*)|*.*",
                FileName = Path.GetFileName(BinPath)
            };
            if (dialog.ShowDialog() != true) return;

            BinPath = dialog.FileName;
            RefreshBinInfo();
        }

        private void RefreshBinInfo()
        {
            var result = ConfigBinStore.Load(BinPath);
            if (!result.Ok || result.Config == null)
            {
                BinInfo = result.Missing ? "文件不存在：" + BinPath : result.Error;
                return;
            }

            var c = result.Config;
            var sb = new StringBuilder();
            sb.AppendLine("文件：" + BinPath);
            sb.AppendLine("版本：V" + result.Config.Version + "（校验通过）");
            sb.AppendLine(string.Format("串口1：{0}　{1} bps　ID {2}　{3}", c.Sensor1.Port, c.Sensor1.BaudRate, c.Sensor1.SlaveId, c.Sensor1.Enabled ? "启用" : "停用"));
            sb.AppendLine(string.Format("串口2：{0}　{1} bps　ID {2}　{3}", c.Sensor2.Port, c.Sensor2.BaudRate, c.Sensor2.SlaveId, c.Sensor2.Enabled ? "启用" : "停用"));
            sb.AppendLine(string.Format("测量：L = {0} mm，修正 {1} mm，轮询 {2} ms，同步窗 {3} ms", c.Measure.BaseGapMm, c.Measure.OffsetMm, c.Measure.PollIntervalMs, c.Measure.SyncWindowMs));
            sb.AppendLine(string.Format("量程：{0} ~ {1} mm，跳变阈值 {2}%", c.Measure.RangeMinMm, c.Measure.RangeMaxMm, c.Measure.MaxJumpPercent));
            sb.AppendLine(string.Format("判定：{0} ~ {1} mm", c.Judge.LowerLimitMm, c.Judge.UpperLimitMm));
            sb.AppendLine(string.Format("文件：报表 {0}，日志 {1}，工件号前缀 {2}", c.Files.ReportDir, c.Files.LogDir, c.Files.SnPrefix));
            BinInfo = sb.ToString();
        }

        public void OnConfigChanged()
        {
            RefreshSqliteInfo();
            RefreshBinInfo();
        }

        public void Dispose()
        {
            try { Sensor1.Dispose(); } catch { }
            try { Sensor2.Dispose(); } catch { }
        }
    }

    public sealed class DebugCommands
    {
        public RelayCommand Query { get; set; }
        public RelayCommand ExecuteSql { get; set; }
        public RelayCommand RefreshInfo { get; set; }
        public RelayCommand GenerateSample { get; set; }
        public RelayCommand OpenReportDir { get; set; }
        public RelayCommand LoadBin { get; set; }
    }

    /// <summary>单路 STM2 调试：独立串口、独立 ID，单次/连续读，收发帧 + 帧校验 + 解析值。</summary>
    public sealed class SensorDebugViewModel : Observable, IDisposable, Behaviors.IPortListRefresh
    {
        private readonly Stm2Client _client;
        private readonly string _channel;
        private readonly StringBuilder _log = new StringBuilder();
        private readonly object _logLock = new object();
        private readonly MainViewModel _owner;

        private Thread _thread;
        private volatile bool _alive = true;
        private volatile bool _continuous;
        private bool _traceAttached;

        /// <summary>载入配置期间不回执：那时串口列表还没枚举，判“在位”会误报未检测到。</summary>
        private bool _loading;

        public SensorDebugViewModel(MainViewModel owner, int index)
        {
            _owner = owner;
            Index = index;
            _channel = "STM2-" + index;

            var sensor = index == 1 ? owner.Config.Sensor1.Clone() : owner.Config.Sensor2.Clone();
            _client = new Stm2Client(sensor, owner.Config.Measure, owner.Config.Comm);
            _client.UseIdPrefix = owner.Config.LinkMode == SensorLinkMode.OnePortShared;

            Ports = new ObservableCollection<string>();
            BaudRates = new ObservableCollection<int> { 9600, 19200, 38400, 115200, 460800 };

            _loading = true;
            Port = sensor.Port;
            Baud = sensor.BaudRate;
            WriteBaud = sensor.BaudRate;
            SlaveText = sensor.SlaveId.ToString();
            _loading = false;

            CurrentAddressText = "当前 ID：" + sensor.SlaveId;
            CurrentBaudText = "当前波特率：" + sensor.BaudRate;

            Commands.Open = new RelayCommand(Open);
            Commands.Close = new RelayCommand(Close);
            Commands.ReadOnce = new RelayCommand(ReadOnce);
            Commands.Start = new RelayCommand(StartContinuous);
            Commands.Stop = new RelayCommand(StopContinuous);
            Commands.SetAddress = new RelayCommand(SetAddress);
            Commands.SetBaud = new RelayCommand(SetBaud);
            Commands.SetFast = new RelayCommand(() => SetSampleMode(true));
            Commands.SetStandard = new RelayCommand(() => SetSampleMode(false));
            Commands.WriteThresholds = new RelayCommand(WriteThresholds);
            Commands.ReadThresholds = new RelayCommand(ReadThresholds);
            Commands.Clear = new RelayCommand(ClearLog);
            Commands.RefreshPorts = new RelayCommand(RefreshPorts);
            Commands.ScanPorts = new RelayCommand(ScanPorts);

            RefreshPorts();
            _thread = new Thread(Loop) { IsBackground = true, Name = "debug-stm2-" + index };
            _thread.Start();
        }

        public int Index { get; private set; }
        public string Title { get { return "STM2-" + Index + "（" + (Index == 1 ? "上传感器" : "下传感器") + "）"; } }

        public SensorDebugCommands Commands { get; private set; } = new SensorDebugCommands();

        public ObservableCollection<string> Ports { get; private set; }
        public ObservableCollection<int> BaudRates { get; private set; }

        private string _port;
        public string Port
        {
            get { return _port; }
            set
            {
                if (value == null) return;
                if (_port == value) return;
                string old = _port;
                Set(ref _port, value);
                if (_loading) return;
                bool present = Ports.Contains(value);
                PortPickText = string.Format("已选串口 {0}{1}　·　{2:HH:mm:ss}", value,
                    present ? "（本机在位）" : "（本机未检测到）", DateTime.Now);
                TraceBus.Info("调试", string.Format("{0}：串口号 {1} → {2}{3}", Title,
                    string.IsNullOrEmpty(old) ? "空" : old, value,
                    present ? string.Empty : "（本机未检测到）"));
            }
        }

        /// <summary>最近一次选串口/扫描的即时回执。</summary>
        private string _portPickText = string.Empty;
        public string PortPickText { get { return _portPickText; } private set { Set(ref _portPickText, value); } }

        /// <summary>本机在位串口清单，扫描后带时间戳。</summary>
        private string _detectedPortsText = string.Empty;
        public string DetectedPortsText { get { return _detectedPortsText; } private set { Set(ref _detectedPortsText, value); } }

        private int _baud;
        public int Baud { get { return _baud; } set { Set(ref _baud, value); } }

        private string _slaveText;
        public string SlaveText { get { return _slaveText; } set { Set(ref _slaveText, value); } }

        private string _stateText = "未连接";
        public string StateText { get { return _stateText; } private set { Set(ref _stateText, value); } }

        private string _currentAddressText = "当前 ID：--";
        /// <summary>「设设备 ID」按钮旁显示当前生效的 ID：打开串口按本次配置回填，写入成功后按写入值更新。</summary>
        public string CurrentAddressText { get { return _currentAddressText; } private set { Set(ref _currentAddressText, value); } }

        private string _currentBaudText = "当前波特率：--";
        public string CurrentBaudText { get { return _currentBaudText; } private set { Set(ref _currentBaudText, value); } }

        private int _writeBaud;
        /// <summary>「设波特率」要写入的档位（与打开串口用的 Baud 分开，换档后需断电重启确认）。</summary>
        public int WriteBaud { get { return _writeBaud; } set { Set(ref _writeBaud, value); } }

        private string _currentModeText = "当前模式：未知";
        public string CurrentModeText { get { return _currentModeText; } private set { Set(ref _currentModeText, value); } }

        private string _currentThresholdText = "当前阈值：--";
        /// <summary>「写阈值」按钮旁显示设备当前的低/高阈值（ASCII VALUE 回读）。</summary>
        public string CurrentThresholdText { get { return _currentThresholdText; } private set { Set(ref _currentThresholdText, value); } }

        private string _lowThreshold = string.Empty;
        /// <summary>阈值写入用的低阈值（mm），打开串口后按设备回读值回填。</summary>
        public string LowThreshold
        {
            get { return _lowThreshold; }
            set { Set(ref _lowThreshold, value); }
        }

        private string _highThreshold = string.Empty;
        public string HighThreshold
        {
            get { return _highThreshold; }
            set { Set(ref _highThreshold, value); }
        }

        private bool _isOpen;
        /// <summary>串口是否已打开。界面上的按钮组按它互斥：已连接就只能关闭/读取，未连接就只能打开。</summary>
        public bool IsOpen
        {
            get { return _isOpen; }
            private set
            {
                if (!Set(ref _isOpen, value)) return;
                Raise("CanOpen");
                Raise("CanClose");
            }
        }

        private bool _busy;
        /// <summary>正在连续读取时为 true，用来禁掉会打断连续读的按钮。</summary>
        public bool Busy
        {
            get { return _busy; }
            private set
            {
                if (!Set(ref _busy, value)) return;
                Raise("CanOpen");
                Raise("CanClose");
            }
        }

        /// <summary>「打开串口」可用：未连接且不在连续读。</summary>
        public bool CanOpen { get { return !_isOpen && !_busy; } }

        /// <summary>「关闭」「单次读取」「停止」及各类写入按钮可用：已连接。</summary>
        public bool CanClose { get { return _isOpen; } }

        private string _valueText = "--.----";
        public string ValueText { get { return _valueText; } private set { Set(ref _valueText, value); } }

        private bool _valueValid;
        /// <summary>最近一次读取是否拿到有效值，界面据此决定大字还是灰色占位。</summary>
        public bool ValueValid { get { return _valueValid; } private set { Set(ref _valueValid, value); } }

        private string _rawText = "--";
        public string RawText { get { return _rawText; } private set { Set(ref _rawText, value); } }

        private string _crcText = "--";
        public string CrcText { get { return _crcText; } private set { Set(ref _crcText, value); } }

        private string _txRxText = "（尚未收发）";
        public string TxRxText { get { return _txRxText; } private set { Set(ref _txRxText, value); } }

        private string _logText = "（打开串口后在此显示本路收发帧：毫秒级时间 · 十六进制原文 · 解析值）";
        public string LogText { get { return _logText; } private set { Set(ref _logText, value); } }

        // ===================== 连接 =====================

        /// <summary>重新枚举当前在位串口（与设备管理器一致）；增量同步，避免整表清空把已选项变成 null。</summary>
        public void RefreshPorts()
        {
            var list = new List<string>();
            try { list.AddRange(Stm2Client.GetPortNames()); } catch { }
            ApplyPorts(list);
            UpdateDetectedText(list);
        }

        /// <summary>周期扫描回调：增量同步外部枚举好的在位端口，只在列表真变了才更新提示与写日志。</summary>
        public void SyncPorts(IList<string> ports)
        {
            if (ports == null) return;

            string before = string.Join(",", Ports);
            ApplyPorts(ports);
            if (string.Join(",", Ports) == before) return;

            UpdateDetectedText(ports);
            TraceBus.Info("调试", Title + " 串口列表变化：本机在位 " + Ports.Count + " 个（" +
                (Ports.Count == 0 ? "无" : string.Join("、", Ports)) + "），当前选择 " + (Port ?? "空"));
        }

        /// <summary>增量同步：在位端口按顺序排前面，当前配置值不在位时保留在最后，避免下拉找不到匹配项而不显示。</summary>
        private void ApplyPorts(IList<string> ports)
        {
            var target = new List<string>(ports);
            if (!string.IsNullOrWhiteSpace(Port) && !target.Contains(Port)) target.Add(Port);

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

        private void UpdateDetectedText(IList<string> ports)
        {
            DetectedPortsText = ports.Count == 0
                ? "本机未检测到串口"
                : "本机端口 " + ports.Count + " 个：" + string.Join("、", ports);
        }

        /// <summary>“扫描”按钮：重扫本机串口，给出数量、清单与时间回执，并写日志。</summary>
        public void ScanPorts()
        {
            RefreshPorts();
            string stamp = DateTime.Now.ToString("HH:mm:ss");

            if (Ports.Count == 0)
            {
                DetectedPortsText = "本机未检测到串口（扫描于 " + stamp + "）";
                PortPickText = "已扫描 " + stamp + "：本机未检测到任何串口，请检查 USB 转串口线与驱动";
                TraceBus.Error("调试", Title + " 扫描串口：本机未检测到任何串口");
                return;
            }

            string joined = string.Join("、", Ports);
            DetectedPortsText = "本机端口 " + Ports.Count + " 个：" + joined + "（扫描于 " + stamp + "）";
            PortPickText = string.Format("已扫描 {0}：本机在位 {1} 个串口", stamp, Ports.Count);
            TraceBus.Info("调试", Title + " 扫描串口：本机在位 " + Ports.Count + " 个（" + joined + "），当前选择 " + (Port ?? "空"));
        }

        private void Open()
        {
            // 一个串口两个 ID 时，ID 上限是 99（手册 6.3.2 注 *1）
            bool shared = _owner.Config.LinkMode == SensorLinkMode.OnePortShared;
            int maxId = shared ? 99 : 254;

            int slave;
            if (!int.TryParse(SlaveText, out slave) || slave < 1 || slave > maxId)
            {
                WriteLog(shared ? "设备 ID 必须是 1 ~ 99 的整数（一个串口两个 ID）" : "设备 ID 必须是 1 ~ 254 的整数");
                return;
            }

            var sensor = new SensorConfig
            {
                Index = Index,
                Port = (Port ?? string.Empty).Trim(),
                BaudRate = Baud,
                DataBits = 8,
                Parity = "None",
                StopBits = "One",
                SlaveId = slave,
                Enabled = true
            };

            _client.Configure(sensor, _owner.Config.Measure, _owner.Config.Comm);
            // 单串口模式：读位移按 ID 寻址（01_MEASURE / 02_MEASURE）；两个串口时用裸 MEASURE
            _client.UseIdPrefix = shared;

            // 与主测量共用同一串口会互相抢帧，先提示
            var mainPort = Index == 1 ? _owner.Config.Sensor1.Port : _owner.Config.Sensor2.Port;
            if (_owner.Data != null && string.Equals(mainPort, sensor.Port, StringComparison.OrdinalIgnoreCase))
            {
                WriteLog("提示：" + sensor.Port + " 同时被主测量流程占用，调试前请先停止连续测量，或改用另一路串口");
            }

            bool ok = _client.Open();
            IsOpen = _client.IsOpen;
            StateText = ok ? "已连接" : "打开失败";
            if (ok)
            {
                AttachTrace();
                CurrentAddressText = "当前 ID：" + slave + "（本次连接）";
                CurrentBaudText = "当前波特率：" + sensor.BaudRate + "（本次连接）";
                CurrentModeText = "当前模式：" + ModeText(_client.ReadModeText()) + "（本次连接）";

                double low, high;
                if (_client.ReadThresholds(out low, out high))
                {
                    LowThreshold = low.ToString("0.000", CultureInfo.InvariantCulture);
                    HighThreshold = high.ToString("0.000", CultureInfo.InvariantCulture);
                    CurrentThresholdText = string.Format("当前阈值：{0:0.000} / {1:0.000} mm（本次连接）", low, high);
                }
                else
                {
                    CurrentThresholdText = "当前阈值：读不出（应答异常或未回应，原始帧见日志）";
                }
            }
        }

        private void Close()
        {
            _continuous = false;
            Busy = false;
            _client.Close();
            IsOpen = false;
            StateText = "未连接";
            DetachTrace();
        }

        /// <summary>只在本调试连接打开期间抓这一路的收发帧，避免把主测量流程的日志混进来。</summary>
        private void AttachTrace()
        {
            if (_traceAttached) return;
            _traceAttached = true;
            TraceBus.Published += OnTrace;
        }

        private void DetachTrace()
        {
            if (!_traceAttached) return;
            _traceAttached = false;
            TraceBus.Published -= OnTrace;
        }

        // ===================== 读写 =====================

        private void ReadOnce()
        {
            if (!_client.IsOpen)
            {
                Open();
                if (!_client.IsOpen) return;
            }

            var reading = _client.Read();
            Apply(reading);
        }

        private void Apply(Stm2Reading reading)
        {
            if (reading == null) return;

            TxRxText = string.Format("TX  {0}{1}RX  {2}",
                string.IsNullOrEmpty(reading.TxHex) ? "--" : reading.TxHex,
                Environment.NewLine,
                string.IsNullOrEmpty(reading.RxHex) ? "--（无应答）" : reading.RxHex);

            if (reading.Ok)
            {
                ValueText = reading.ValueMm.ToString("0.0000");
                RawText = string.Format("{0}（0x{0:X8}）", reading.RawValue);
                CrcText = "通过（STX…ETX 完整、字符集合法）";
                ValueValid = true;
                StateText = "已连接";
                IsOpen = _client.IsOpen;
            }
            else
            {
                ValueText = "--.----";
                RawText = "--";
                ValueValid = false;
                CrcText = "未通过：" + reading.Error;
                if (!_client.IsOpen)
                {
                    IsOpen = false;
                    StateText = "断开";
                }
            }
        }

        private void Loop()
        {
            while (_alive)
            {
                if (_continuous && _client.IsOpen)
                {
                    try
                    {
                        var reading = _client.Read();
                        Post(() => Apply(reading));
                    }
                    catch (Exception ex)
                    {
                        WriteLog("连续读取异常：" + ex.Message);
                    }
                    try { Thread.Sleep(200); } catch { }
                }
                else
                {
                    try { Thread.Sleep(100); } catch { }
                }
            }
        }

        private void StartContinuous()
        {
            if (!_client.IsOpen) Open();
            if (!_client.IsOpen) return;
            _continuous = true;
            Busy = true;
            StateText = "连续读取中";
            WriteLog("开始连续读取（200 ms 间隔）");
        }

        private void StopContinuous()
        {
            _continuous = false;
            Busy = false;
            StateText = _client.IsOpen ? "已连接" : "未连接";
            WriteLog("停止连续读取");
        }

        // ===================== 写参数（全部走 ASCII 指令） =====================

        private void SetAddress()
        {
            if (!EnsureOpen()) return;
            int value;
            if (!int.TryParse(SlaveText, out value) || value < 1 || value > 254)
            {
                WriteLog("设备 ID 必须是 1 ~ 254 的整数");
                return;
            }

            // 设备回 > 就是写成功；新协议里 ID 只决定读取指令按哪个 ID 寻址，不再做任何试探
            string error;
            if (_client.WriteSlaveId((byte)value, out error))
            {
                CurrentAddressText = "当前 ID：" + value + "（本次写入，设备回 >）";
                WriteLog("设备 ID 已写为 " + value + "（设备回 >，写入成功；主程序请在设置页同步该 ID）");
            }
            else
            {
                CurrentAddressText = "当前 ID：" + value + "（写入未成功，见日志）";
                WriteLog("设置设备 ID 失败：" + error);
            }
        }

        private void SetBaud()
        {
            if (!EnsureOpen()) return;

            string notice;
            if (_client.WriteBaudRate(WriteBaud, out notice))
            {
                IsOpen = _client.IsOpen;
                StateText = IsOpen ? "已连接" : "断开";
                if (string.IsNullOrEmpty(notice))
                {
                    CurrentBaudText = "当前波特率：已设为 " + WriteBaud + "（请给传感器重新上电后确认）";
                    WriteLog("波特率已设为 " + WriteBaud + "：请给传感器重新上电，再按 " + WriteBaud + " 打开串口确认");
                }
                else
                {
                    CurrentBaudText = "当前波特率：已设为 " + WriteBaud + "（重新上电后生效）";
                    WriteLog("波特率已设为 " + WriteBaud + "：" + notice);
                    MessageBox.Show(notice, "波特率已写入", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            else
            {
                CurrentBaudText = "当前波特率：" + Baud + "（写入未确认，见日志）";
                WriteLog("设置波特率失败：" + notice);
            }
        }

        private void SetSampleMode(bool fast)
        {
            if (!EnsureOpen()) return;
            string error;
            if (_client.WriteSampleMode(fast, out error))
            {
                CurrentModeText = "当前模式：" + ModeText(_client.ReadModeText()) + "（本次写入）";
                WriteLog("采样模式已写为 " + (fast ? "快速模式" : "标准模式") + "，已按 ASCII AVG 回读核对");
            }
            else
            {
                WriteLog("设置采样模式失败：" + error);
            }
        }

        /// <summary>读设备当前低/高阈值并回填输入框与当前值标签。</summary>
        private void ReadThresholds()
        {
            if (!EnsureOpen()) return;
            double low, high;
            if (!_client.ReadThresholds(out low, out high))
            {
                CurrentThresholdText = "当前阈值：读不出（应答异常或未回应，原始帧见日志）";
                return;
            }
            ApplyThresholds(low, high, "本次回读");
        }

        /// <summary>把低/高阈值写成设备参数：写→ASCII VALUE 回读核对，不一致如实报失败。</summary>
        private void WriteThresholds()
        {
            if (!EnsureOpen()) return;

            double low, high;
            if (!double.TryParse((LowThreshold ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out low) ||
                !double.TryParse((HighThreshold ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out high))
            {
                WriteLog("阈值请填数字（mm），如 低 25.000 / 高 35.000");
                return;
            }

            string error;
            if (_client.WriteThresholds(low, high, out error))
            {
                ApplyThresholds(low, high, "本次写入并已回读核对");
                WriteLog(string.Format("阈值已写入：低 {0:0.000} / 高 {1:0.000} mm（回读一致）", low, high));
            }
            else
            {
                WriteLog("写阈值失败：" + error);
            }
        }

        private void ApplyThresholds(double low, double high, string note)
        {
            LowThreshold = low.ToString("0.000", CultureInfo.InvariantCulture);
            HighThreshold = high.ToString("0.000", CultureInfo.InvariantCulture);
            CurrentThresholdText = string.Format("当前阈值：{0:0.000} / {1:0.000} mm（{2}）", low, high, note);
            TraceBus.Info(_channel, string.Format("设备当前阈值 低 {0:0.000} / 高 {1:0.000} mm（{2}）", low, high, note));
        }

        private bool EnsureOpen()
        {
            if (_client.IsOpen) return true;
            Open();
            return _client.IsOpen;
        }

        /// <summary>把 ASCII AVG 读回的模式翻成界面用语：FAST=快速模式、MEDIUM=标准模式。</summary>
        private static string ModeText(string mode)
        {
            if (string.IsNullOrEmpty(mode)) return "未知（设备未回应 AVG）";
            if (string.Equals(mode, "FAST", StringComparison.OrdinalIgnoreCase)) return "快速模式";
            if (string.Equals(mode, "MEDIUM", StringComparison.OrdinalIgnoreCase)) return "标准模式";
            return mode;
        }

        // ===================== 日志 =====================

        private void OnTrace(TraceRecord record)
        {
            if (record == null || record.Channel != _channel) return;
            WriteLog(TraceLine(record));
        }

        /// <summary>
        /// 收发日志一行一句人话：时间 · 发/收 · 【这条帧是干什么/读到了什么】 · 帧原文。
        /// 直接在框里读含义，帧留着对账用，不用先看懂 01 03 04 00 00 00 00 才知道发生了什么。
        /// </summary>
        private static string TraceLine(TraceRecord record)
        {
            string time = record.Time.ToString("HH:mm:ss.fff");

            if (record.Direction == TraceDirection.Info)
            {
                return time + "  ·  " + record.ShowText(true);
            }
            if (record.Direction == TraceDirection.Error)
            {
                return time + "  错  " + record.ShowText(true);
            }

            string dir = record.Direction == TraceDirection.Tx ? "发" : "收";
            string frame = record.Raw != null && record.Raw.Length > 0 ? HexText.Hex(record.Raw) : string.Empty;
            string meaning = record.Note;

            if (string.IsNullOrEmpty(meaning)) return time + "  " + dir + "  " + frame;
            return time + "  " + dir + "  【" + meaning + "】  " + frame;
        }

        private void WriteLog(string line)
        {
            lock (_logLock)
            {
                _log.AppendLine(line);
                if (_log.Length > 20000) _log.Remove(0, _log.Length - 15000);
                string text = _log.ToString();
                Post(() => LogText = text);
            }
        }

        private void ClearLog()
        {
            lock (_logLock)
            {
                _log.Clear();
            }
            LogText = string.Empty;
            TxRxText = "（尚未收发）";
            ValueText = "--.----";
            RawText = "--";
            CrcText = "--";
            ValueValid = false;
        }

        private void Post(Action action)
        {
            var app = Application.Current;
            if (app == null) return;
            var dispatcher = app.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) action();
            else dispatcher.BeginInvoke(DispatcherPriority.Background, action);
        }

        public void Dispose()
        {
            _alive = false;
            _continuous = false;
            DetachTrace();
            try { if (_thread.IsAlive) _thread.Join(500); } catch { }
            try { _client.Dispose(); } catch { }
        }
    }

    public sealed class SensorDebugCommands
    {
        public RelayCommand Open { get; set; }
        public RelayCommand Close { get; set; }
        public RelayCommand ReadOnce { get; set; }
        public RelayCommand Start { get; set; }
        public RelayCommand Stop { get; set; }
        public RelayCommand SetAddress { get; set; }
        public RelayCommand SetBaud { get; set; }
        public RelayCommand SetFast { get; set; }
        public RelayCommand SetStandard { get; set; }
        public RelayCommand WriteThresholds { get; set; }
        public RelayCommand ReadThresholds { get; set; }
        public RelayCommand Clear { get; set; }
        public RelayCommand RefreshPorts { get; set; }
        public RelayCommand ScanPorts { get; set; }
    }
}
