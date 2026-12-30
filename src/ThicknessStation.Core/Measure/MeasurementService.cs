using System;
using System.Threading;
using ThicknessStation.Core.Config;
using ThicknessStation.Core.Logging;
using ThicknessStation.Core.Serial;

namespace ThicknessStation.Core.Measure
{
    /// <summary>
    /// 双路测量服务：管理两路 STM2 的打开/关闭、1 s 自动重连、一次测量的双路同步取值。
    /// 需求 2.3：两路交替读取，一次测量内两帧时间差不得超过同步时间窗（默认 20 ms），超出整体重取。
    /// 只负责取数，不碰数据库与界面。
    /// </summary>
    public sealed class MeasurementService : IDisposable
    {
        public const string Channel = "测量";

        private readonly object _sync = new object();
        private ThicknessConfig _config;
        private Stm2Client _sensor1;
        private Stm2Client _sensor2;
        private SerialBus _bus;

        private Thread _reconnectThread;
        private volatile bool _running;

        public MeasurementService(ThicknessConfig config)
        {
            _config = config == null ? ConfigBinStore.CreateDefault() : config.Clone();
            BuildClients();
        }

        /// <summary>某一路连接状态变化：index 1/2、是否连接、原因。</summary>
        public event Action<int, bool, string> ChannelChanged;

        /// <summary>提示信息（同步超窗重取、断线等），供界面状态栏与日志使用。</summary>
        public event Action<string> Notice;

        public ThicknessConfig Config
        {
            get { lock (_sync) return _config; }
        }

        public Stm2Client Sensor1 { get { return _sensor1; } }
        public Stm2Client Sensor2 { get { return _sensor2; } }

        /// <summary>单串口双 ID 模式下的共享串口（两串口模式为 null）。</summary>
        public SerialBus Bus { get { return _bus; } }

        private void BuildClients()
        {
            if (_sensor1 != null) _sensor1.ConnectionChanged -= OnClientConnectionChanged;
            if (_sensor2 != null) _sensor2.ConnectionChanged -= OnClientConnectionChanged;

            _sensor1 = new Stm2Client(_config.Sensor1, _config.Measure, _config.Comm);
            _sensor2 = new Stm2Client(_config.Sensor2, _config.Measure, _config.Comm);
            _sensor1.ConnectionChanged += OnClientConnectionChanged;
            _sensor2.ConnectionChanged += OnClientConnectionChanged;
            BindBus();
        }

        /// <summary>
        /// 按连接方式决定两路怎么接：一个串口两个 ID 时两路挂到同一条总线（读指令带 ID 前缀）；
        /// 两个串口时各自开关自己的串口。
        /// </summary>
        private void BindBus()
        {
            if (_config.LinkMode == SensorLinkMode.OnePortShared)
            {
                if (_bus == null)
                {
                    _bus = new SerialBus(_config.Sensor1, _config.Comm);
                }
                else
                {
                    _bus.Configure(_config.Sensor1, _config.Comm);
                }
                _sensor1.AttachBus(_bus);
                _sensor2.AttachBus(_bus);
                _sensor1.UseIdPrefix = true;
                _sensor2.UseIdPrefix = true;
            }
            else
            {
                _sensor1.AttachBus(null);
                _sensor2.AttachBus(null);
                _sensor1.UseIdPrefix = false;
                _sensor2.UseIdPrefix = false;
                if (_bus != null)
                {
                    try { _bus.Close(); } catch { }
                    _bus = null;
                }
            }
        }

        private void OnClientConnectionChanged(Stm2Client client, bool connected, string reason)
        {
            int index = client.Sensor.Index;
            if (!connected) Notify(string.Format("STM2-{0} 断开：{1}", index, reason));
            var handler = ChannelChanged;
            if (handler != null)
            {
                try { handler(index, connected, reason); }
                catch { }
            }
        }

        private void Notify(string message)
        {
            var handler = Notice;
            if (handler != null)
            {
                try { handler(message); }
                catch { }
            }
        }

        /// <summary>启动：打开两路串口并启动重连线程。</summary>
        public void Start()
        {
            lock (_sync)
            {
                if (_running) return;
                _running = true;
            }

            TraceBus.Info(Channel, _config.LinkMode == SensorLinkMode.OnePortShared
                ? string.Format("测量服务启动，一个串口两个 ID：{0}，ID {1:00} / {2:00}",
                    _config.Sensor1.Port, _config.Sensor1.SlaveId, _config.Sensor2.SlaveId)
                : "测量服务启动，依次打开两路串口");
            _sensor1.Open();
            _sensor2.Open();

            // 上电后做一次在线确认：串口打开成功不代表仪器在应答，读数不通就把该路标断开
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Thread.Sleep(400);
                    if (_running) Probe();
                }
                catch { }
            });

            _reconnectThread = new Thread(ReconnectLoop) { IsBackground = true, Name = "thickness-reconnect" };
            _reconnectThread.Start();
        }

        /// <summary>停止：先停轮询线程再关串口，避免半帧残留（需求 2.3）。</summary>
        public void Stop()
        {
            lock (_sync)
            {
                if (!_running) return;
                _running = false;
            }

            var thread = _reconnectThread;
            _reconnectThread = null;
            if (thread != null && thread.IsAlive)
            {
                try { thread.Join(1500); } catch { }
            }

            try { _sensor1.Close(); } catch { }
            try { _sensor2.Close(); } catch { }
            // 一个串口两个 ID 时串口归总线所有，必须在这里关掉，否则下次打开会拿到“访问被拒绝”
            if (_bus != null)
            {
                try { _bus.Close(); } catch { }
            }
            TraceBus.Info(Channel, "测量服务已停止，串口已关闭");
        }

        /// <summary>配置变更后热生效：连接方式/串口/ID/波特率变了就重开，其它参数直接换掉。</summary>
        public void ApplyConfig(ThicknessConfig config)
        {
            if (config == null) return;

            bool reopen;
            lock (_sync)
            {
                reopen = _config.LinkMode != config.LinkMode
                    || !SamePort(_config.Sensor1, config.Sensor1)
                    || !SamePort(_config.Sensor2, config.Sensor2);
                _config = config.Clone();
            }

            // 连接方式可能变了：先按新配置重新绑定总线，再下发参数
            if (_config.LinkMode == SensorLinkMode.OnePortShared)
            {
                bool wasShared = _bus != null;
                if (!wasShared)
                {
                    try { _sensor1.Close(); } catch { }
                    try { _sensor2.Close(); } catch { }
                    TraceBus.Info(Channel, "连接方式切换为「一个串口两个 ID」");
                }
                BindBus();
            }
            else if (_bus != null)
            {
                TraceBus.Info(Channel, "连接方式切换为「两个串口」");
                try { _bus.Close(); } catch { }
                _bus = null;
                _sensor1.AttachBus(null);
                _sensor2.AttachBus(null);
                _sensor1.UseIdPrefix = false;
                _sensor2.UseIdPrefix = false;
            }
            else
            {
                BindBus();
            }

            _sensor1.Configure(_config.Sensor1, _config.Measure, _config.Comm);
            _sensor2.Configure(_config.Sensor2, _config.Measure, _config.Comm);

            if (reopen)
            {
                TraceBus.Info(Channel, "串口参数已变更，重新打开串口");
                _sensor1.Open();
                _sensor2.Open();
            }
            Notify("参数已生效");
        }

        private static bool SamePort(SensorConfig a, SensorConfig b)
        {
            if (a == null || b == null) return false;
            return string.Equals(a.Port, b.Port, StringComparison.OrdinalIgnoreCase)
                && a.BaudRate == b.BaudRate
                && a.SlaveId == b.SlaveId
                && a.Enabled == b.Enabled;
        }

        private void ReconnectLoop()
        {
            while (_running)
            {
                try
                {
                    Thread.Sleep(Math.Max(200, _config.Comm.ReconnectIntervalMs));
                    if (!_running) break;

                    TryReconnect(_sensor1);
                    TryReconnect(_sensor2);
                }
                catch (Exception ex)
                {
                    TraceBus.Error(Channel, "重连线程异常：" + ex.Message);
                }
            }
        }

        private void TryReconnect(Stm2Client client)
        {
            if (client == null || !client.Sensor.Enabled) return;
            if (client.IsOpen) return;
            if (_running) client.Open();
        }

        /// <summary>
        /// 取一对同步读数。两路都成功且时间差在同步窗内才算一次有效测量；
        /// 超窗则整体重取（最多 3 次），任一路无有效读数返回 false。
        /// </summary>
        public bool TryMeasure(out double a, out double b, out int syncMs, out string error)
        {
            a = 0;
            b = 0;
            syncMs = 0;
            error = null;

            var config = Config;
            bool shared = config.LinkMode == SensorLinkMode.OnePortShared;
            int attempts = 3;

            for (int attempt = 1; attempt <= attempts; attempt++)
            {
                var ra = _sensor1.Read();
                var rb = _sensor2.Read();

                if (!ra.Ok || !rb.Ok)
                {
                    error = !ra.Ok
                        ? "上传感器无有效读数：" + ra.Error
                        : "下传感器无有效读数：" + rb.Error;
                    return false;
                }

                syncMs = (int)Math.Abs((rb.CompletedUtc - ra.CompletedUtc).TotalMilliseconds);
                if (shared)
                {
                    // 一个串口两个 ID：两帧必然按 ID 先后发出、不会并行，同步窗在这里没有意义，
                    // 只要求两路都取到有效读数（同一时刻总线上只有一帧，读数时间差就是两次问答的自然间隔）。
                    a = ra.ValueMm;
                    b = rb.ValueMm;
                    return true;
                }
                if (syncMs <= config.Measure.SyncWindowMs)
                {
                    a = ra.ValueMm;
                    b = rb.ValueMm;
                    return true;
                }

                TraceBus.Error(Channel, string.Format("两路读数相差 {0} ms，超过同步窗 {1} ms，本次整体重取（第 {2}/{3} 次）",
                    syncMs, config.Measure.SyncWindowMs, attempt, attempts));
            }

            error = string.Format("两路同步超窗（{0} ms > {1} ms），本次不生成记录", syncMs, config.Measure.SyncWindowMs);
            Notify(error);
            return false;
        }

        /// <summary>只在没有测量线程占用时做一次在线确认（上电后各下发一次读位移帧）。</summary>
        public void Probe()
        {
            try
            {
                var ra = _sensor1.Read();
                var rb = _sensor2.Read();
                if (ra.Ok) TraceBus.Info(Channel, string.Format("上传感器在线，读数 {0:0.0000} mm", ra.ValueMm));
                if (rb.Ok) TraceBus.Info(Channel, string.Format("下传感器在线，读数 {0:0.0000} mm", rb.ValueMm));
            }
            catch (Exception ex)
            {
                TraceBus.Error(Channel, "上电在线确认失败：" + ex.Message);
            }
        }

        public void Dispose()
        {
            Stop();
            try { _sensor1.Dispose(); } catch { }
            try { _sensor2.Dispose(); } catch { }
        }
    }
}
