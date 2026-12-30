using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using ThicknessStation.Core.Data;
using ThicknessStation.Core.Logging;
using ThicknessStation.Core.Measure;
using ThicknessStation.Core.Report;

namespace ThicknessStation.App.ViewModels
{
    /// <summary>结果区一行：一次测量的两路读数、厚度、结论。</summary>
    public sealed class MeasurementRow
    {
        public string TimeText { get; set; }
        public string Sn { get; set; }
        public string AText { get; set; }
        public string BText { get; set; }
        public string TText { get; set; }
        public string Result { get; set; }
        public bool Pass { get; set; }
    }

    /// <summary>
    /// 数据页：厚度大字与 Pass/Fail 色块、两路实时值、单次/连续测量、结果区与计数区。
    /// 测量在后台线程按轮询周期跑，界面更新一律回到 UI 线程。
    /// </summary>
    public sealed class DataPageViewModel : Observable, IDisposable
    {
        private readonly MainViewModel _owner;
        private readonly Thread _thread;
        private volatile bool _alive = true;
        private volatile bool _continuous;
        private int _singleRequest;

        private readonly object _snLock = new object();
        private string _snInput = string.Empty;

        public DataPageViewModel(MainViewModel owner)
        {
            _owner = owner;
            Commands.Single = new RelayCommand(() => SingleMeasure());
            Commands.StartContinuous = new RelayCommand(() => StartContinuous());
            Commands.StopContinuous = new RelayCommand(() => StopContinuous());
            Commands.ClearSn = new RelayCommand(() => SnInput = string.Empty);

            _thread = new Thread(Loop) { IsBackground = true, Name = "thickness-measure" };
            _thread.Start();

            RefreshStats();
            RefreshHint();
            LoadRecentFromStore();
        }

        /// <summary>启动时把库里最近的记录填进右侧结果区，重启后列表不留空。</summary>
        private void LoadRecentFromStore()
        {
            try
            {
                var list = _owner.Store.Query(null, null, null, 20);
                foreach (var record in list)
                {
                    Recent.Add(new MeasurementRow
                    {
                        TimeText = record.Time.ToString("HH:mm:ss"),
                        Sn = record.Sn,
                        AText = record.Value1Text,
                        BText = record.Value2Text,
                        TText = record.ThicknessText,
                        Result = record.Result,
                        Pass = record.Pass
                    });
                }
            }
            catch (Exception ex)
            {
                TraceBus.Error("数据库", "读取最近记录失败：" + ex.Message);
            }
        }

        public DataPageCommands Commands { get; private set; } = new DataPageCommands();

        /// <summary>每完成一次有效测量触发一次（UI 线程），供曲线控件加点：时间、A、B、厚度。</summary>
        public event Action<DateTime, double, double, double> SampleArrived;

        /// <summary>测量模式变化（单次 / 连续），供顶栏显示。</summary>
        public event Action ModeChanged;

        public ObservableCollection<MeasurementRow> Recent { get; } = new ObservableCollection<MeasurementRow>();

        // ===================== 工件号 =====================

        public string SnInput
        {
            get { lock (_snLock) return _snInput; }
            set
            {
                lock (_snLock) _snInput = value ?? string.Empty;
                Raise("SnInput");
            }
        }

        private string _currentSn = "--";
        public string CurrentSn { get { return _currentSn; } private set { Set(ref _currentSn, value); } }

        // ===================== 厚度与结论 =====================

        private string _thicknessText = "--.----";
        public string ThicknessText { get { return _thicknessText; } private set { Set(ref _thicknessText, value); } }

        private string _result = "--";
        public string Result { get { return _result; } private set { Set(ref _result, value); } }

        private bool _resultPass;
        public bool ResultPass
        {
            get { return _resultPass; }
            private set { Set(ref _resultPass, value); }
        }

        private bool _hasResult;
        /// <summary>还没有测过时色块显示灰色中性态。</summary>
        public bool HasResult { get { return _hasResult; } private set { Set(ref _hasResult, value); } }

        // ===================== 两路位移 =====================

        private string _valueAText = "--.----";
        public string ValueAText { get { return _valueAText; } private set { Set(ref _valueAText, value); } }

        private string _valueBText = "--.----";
        public string ValueBText { get { return _valueBText; } private set { Set(ref _valueBText, value); } }

        private string _valueAState = "失效";
        public string ValueAState { get { return _valueAState; } private set { Set(ref _valueAState, value); } }

        private string _valueBState = "失效";
        public string ValueBState { get { return _valueBState; } private set { Set(ref _valueBState, value); } }

        private bool _valueAValid;
        public bool ValueAValid { get { return _valueAValid; } private set { Set(ref _valueAValid, value); } }

        private bool _valueBValid;
        public bool ValueBValid { get { return _valueBValid; } private set { Set(ref _valueBValid, value); } }

        // ===================== 计数区 =====================

        private string _countTotal = "0";
        public string CountTotal { get { return _countTotal; } private set { Set(ref _countTotal, value); } }

        private string _countToday = "0";
        public string CountToday { get { return _countToday; } private set { Set(ref _countToday, value); } }

        private string _countPass = "0";
        public string CountPass { get { return _countPass; } private set { Set(ref _countPass, value); } }

        private string _yield = "--";
        public string Yield { get { return _yield; } private set { Set(ref _yield, value); } }

        // ===================== 状态 / 提示 =====================

        private string _statusText = "等待测量";
        public string StatusText { get { return _statusText; } private set { Set(ref _statusText, value); } }

        private string _gapText = "基准间距 L = 0.0000 mm（未标定）";
        public string GapText { get { return _gapText; } private set { Set(ref _gapText, value); } }

        private string _judgeText = "判定范围 --";
        public string JudgeText { get { return _judgeText; } private set { Set(ref _judgeText, value); } }

        private string _syncText = "同步窗 -- ms";
        public string SyncText { get { return _syncText; } private set { Set(ref _syncText, value); } }

        /// <summary>当前判定上下限，供曲线画限值线。</summary>
        public double UpperLimit { get; private set; }

        public double LowerLimit { get; private set; }

        // ===================== 模式 =====================

        public bool IsContinuous
        {
            get { return _continuous; }
        }

        public string ModeText
        {
            get { return _continuous ? "连续" : "单次"; }
        }

        // ===================== 命令 =====================

        public void SingleMeasure()
        {
            Interlocked.Exchange(ref _singleRequest, 1);
            StatusText = "单次测量请求已发出";
        }

        public void StartContinuous()
        {
            if (_continuous) return;
            _continuous = true;
            Raise("IsContinuous");
            Raise("ModeText");
            StatusText = "连续测量中";
            TraceBus.Info("测量", "进入连续测量，轮询周期 " + _owner.Config.Measure.PollIntervalMs + " ms");
            RaiseMode();
        }

        public void StopContinuous()
        {
            if (!_continuous) return;
            _continuous = false;
            Raise("IsContinuous");
            Raise("ModeText");
            StatusText = "已停止连续测量";
            TraceBus.Info("测量", "停止连续测量");
            RaiseMode();
        }

        private void RaiseMode()
        {
            var handler = ModeChanged;
            if (handler != null) handler();
        }

        // ===================== 测量循环 =====================

        private void Loop()
        {
            while (_alive)
            {
                bool due = _continuous || Interlocked.Exchange(ref _singleRequest, 0) == 1;
                if (due)
                {
                    try
                    {
                        MeasureOnce();
                    }
                    catch (Exception ex)
                    {
                        TraceBus.Error("测量", "测量线程异常：" + ex.Message);
                        Post(() => StatusText = "测量异常：" + ex.Message);
                    }

                    if (_continuous)
                    {
                        try { Thread.Sleep(Math.Max(20, _owner.Config.Measure.PollIntervalMs)); }
                        catch { }
                    }
                }
                else
                {
                    try { Thread.Sleep(30); } catch { }
                }
            }
        }

        private void MeasureOnce()
        {
            var config = _owner.Config;

            double a, b;
            int syncMs;
            string error;
            if (!_owner.Service.TryMeasure(out a, out b, out syncMs, out error))
            {
                Post(() =>
                {
                    StatusText = error;
                    ValueAState = "失效";
                    ValueBState = "失效";
                    ValueAValid = false;
                    ValueBValid = false;
                });
                TraceBus.Error("测量", error);
                return;
            }

            var result = ThicknessCalculator.Compute(a, b, config);
            var time = DateTime.Now;
            string sn = ResolveSn(time);

            var record = new ProductRecord
            {
                Time = time,
                Sn = sn,
                Value1 = a,
                Value2 = b,
                Thickness = result.Thickness,
                Result = result.Result,
                RunLogPath = TraceBus.CurrentLogFile
            };

            // 先出报表（记录里要带报表路径），报表失败不影响入库
            string reportError = null;
            try
            {
                record.ReportPath = ReportService.WriteSingle(config, record);
            }
            catch (Exception ex)
            {
                reportError = ex.Message;
                TraceBus.Error("报表", "生成单件报表失败：" + ex.Message);
            }

            try
            {
                _owner.Store.Insert(record);
            }
            catch (Exception ex)
            {
                TraceBus.Error("数据库", "记录写入失败：" + ex.Message);
            }

            TraceBus.Info("测量", string.Format(
                "SN {0}　A={1:0.0000}　B={2:0.0000}　L-A-B={3:0.0000}　厚度={4:0.0000}　{5}　同步差 {6} ms",
                sn, a, b, result.ThicknessRaw, result.Thickness, result.Result, syncMs));

            Post(() =>
            {
                ThicknessText = ThicknessCalculator.Format(result.Thickness);
                Result = result.Result;
                ResultPass = result.Pass;
                HasResult = true;
                CurrentSn = sn;
                ValueAText = ThicknessCalculator.Format(a);
                ValueBText = ThicknessCalculator.Format(b);
                ValueAState = "有效";
                ValueBState = "有效";
                ValueAValid = true;
                ValueBValid = true;

                StatusText = string.Format("厚度 {0} mm，{1}（同步差 {2} ms）{3}",
                    ThicknessCalculator.Format(result.Thickness), result.Result, syncMs,
                    reportError == null ? string.Empty : "；报表失败：" + reportError);

                Recent.Insert(0, new MeasurementRow
                {
                    TimeText = time.ToString("HH:mm:ss"),
                    Sn = sn,
                    AText = ThicknessCalculator.Format(a),
                    BText = ThicknessCalculator.Format(b),
                    TText = ThicknessCalculator.Format(result.Thickness),
                    Result = result.Result,
                    Pass = result.Pass
                });
                while (Recent.Count > 200) Recent.RemoveAt(Recent.Count - 1);

                var handler = SampleArrived;
                if (handler != null) handler(time, a, b, result.Thickness);
            });

            _owner.ReportMeasurement(result, sn);
            RefreshStats();
        }

        /// <summary>工件号：手输优先；留空按“前缀 + yyyyMMdd-当日流水号”自动编号，流水号取自数据库，重启或删记录都不重号。</summary>
        private string ResolveSn(DateTime time)
        {
            string manual = SnInput.Trim();
            if (manual.Length > 0) return manual;

            var files = _owner.Config.Files;
            string prefix = files == null || string.IsNullOrWhiteSpace(files.SnPrefix) ? string.Empty : files.SnPrefix.Trim();

            int next = 1;
            try
            {
                next = _owner.Store.GetMaxDailySequence(prefix, time) + 1;
            }
            catch (Exception ex)
            {
                TraceBus.Error("数据库", "读取当日流水号失败，按 1 起编：" + ex.Message);
            }
            return prefix + time.ToString("yyyyMMdd") + "-" + next.ToString("0000");
        }

        /// <summary>两路连接状态变化时由主视图模型转发过来。</summary>
        public void OnChannelState(int index, bool connected, string reason)
        {
            Post(() =>
            {
                if (index == 1)
                {
                    if (!connected)
                    {
                        ValueAState = "失效";
                        ValueAValid = false;
                    }
                }
                else if (index == 2)
                {
                    if (!connected)
                    {
                        ValueBState = "失效";
                        ValueBValid = false;
                    }
                }
            });
        }

        /// <summary>按数据库重新统计（总数 / 当日件数 / 合格数 / 合格率），不使用内存自增。</summary>
        public void RefreshStats()
        {
            try
            {
                var stats = _owner.Store.GetStats();
                Post(() =>
                {
                    CountTotal = stats.Total.ToString();
                    CountToday = stats.Today.ToString();
                    CountPass = stats.Pass.ToString();
                    Yield = stats.YieldText;
                });
            }
            catch (Exception ex)
            {
                TraceBus.Error("数据库", "统计读取失败：" + ex.Message);
            }
        }

        /// <summary>设置页保存后刷新标定与判定提示。</summary>
        public void RefreshHint()
        {
            var config = _owner.Config;
            double l = config.Measure.BaseGapMm;
            double offset = config.Measure.OffsetMm;

            GapText = string.Format("基准间距 L = {0} mm{1}", l.ToString("0.0000"),
                Math.Abs(l) < 1e-9 ? "（未标定）" : (Math.Abs(offset) < 1e-9 ? string.Empty : string.Format("　修正 {0}{1} mm", offset > 0 ? "+" : string.Empty, offset.ToString("0.0000"))));

            JudgeText = string.Format("判定范围 {0} ~ {1} mm{2}",
                config.Judge.LowerLimitMm.ToString("0.0000"),
                config.Judge.UpperLimitMm.ToString("0.0000"),
                config.Measure.OffsetInJudge ? string.Empty : "（按未修正厚度判定）");

            SyncText = string.Format("同步窗 {0} ms　轮询 {1} ms", config.Measure.SyncWindowMs, config.Measure.PollIntervalMs);

            UpperLimit = config.Judge.UpperLimitMm;
            LowerLimit = config.Judge.LowerLimitMm;
            Raise("UpperLimit");
            Raise("LowerLimit");
        }

        private void Post(Action action)
        {
            var app = Application.Current;
            if (app == null) return;
            var dispatcher = app.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) action();
            else dispatcher.BeginInvoke(DispatcherPriority.Normal, action);
        }

        public void Dispose()
        {
            _alive = false;
            try { if (_thread.IsAlive) _thread.Join(800); } catch { }
        }
    }

    public sealed class DataPageCommands
    {
        public RelayCommand Single { get; set; }
        public RelayCommand StartContinuous { get; set; }
        public RelayCommand StopContinuous { get; set; }
        public RelayCommand ClearSn { get; set; }
    }
}
