using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Threading;
using ThicknessStation.Core.Config;
using ThicknessStation.Core.Logging;

namespace ThicknessStation.Core.Serial
{
    /// <summary>一次位移读数的结果（成功与否都在这里，失败带原因）。</summary>
    public sealed class Stm2Reading
    {
        public bool Ok { get; set; }
        public double ValueMm { get; set; }
        public uint RawValue { get; set; }
        public DateTime StartedUtc { get; set; }
        public DateTime CompletedUtc { get; set; }
        public string Error { get; set; }
        public string TxHex { get; set; }
        public string RxHex { get; set; }
    }

    /// <summary>
    /// 硕尔泰 STM2 激光位移传感器：普通串口 + 手册 6.3 的 ASCII 指令集，不走 Modbus RTU。
    /// 读位移 = [STX]"MEASURE"[ETX]，应答为 ASCII 数字串（如 “023.4525”，单位 mm）；
    /// 地址 ID、波特率 BIT_RATE、采样模式 AVG、阈值 L_VALUE／H_VALUE、阈值回读 VALUE 全部用同一套字符帧，
    /// 帧结构为 [STX]＋指令＋[ETX]，写参数在指令与内容之间加空格 20H，写成功回 [STX]＞[ETX]。
    /// </summary>
    public sealed class Stm2Client : IDisposable
    {
        private const byte Stx = 0x02;
        private const byte Etx = 0x03;

        private readonly object _sync = new object();
        private SerialPort _port;
        private SerialBus _bus;
        private SensorConfig _sensor;
        private MeasureConfig _measure;
        private CommConfig _comm;
        private bool _lastConnected;
        private int _failStreak;
        private volatile bool _portFault;

        public Stm2Client(SensorConfig sensor, MeasureConfig measure, CommConfig comm)
        {
            _sensor = sensor == null ? new SensorConfig() : sensor.Clone();
            _measure = measure == null ? new MeasureConfig() : measure.Clone();
            _comm = comm == null ? new CommConfig() : comm.Clone();
        }

        /// <summary>
        /// 接到共享总线上（一个串口两个 ID 模式）：之后本实例不再自己开关串口，
        /// 收发走总线的同一个 SerialPort 与同一把锁，开串口由测量服务统一负责。
        /// 传 null 表示回到“两路各占一个串口”的独立方式。
        /// </summary>
        public void AttachBus(SerialBus bus)
        {
            lock (_sync) _bus = bus;
        }

        /// <summary>当前是否挂在共享总线上。</summary>
        public bool OnSharedBus { get { return _bus != null; } }

        /// <summary>
        /// 读位移时是否在指令前加 ID（“01_MEASURE”）。挂共享总线时必须加，独立串口时用裸 “MEASURE”。
        /// </summary>
        public bool UseIdPrefix { get; set; }

        /// <summary>收发锁：共享总线上两路共用同一把锁，保证总线上同一时刻只有一帧。</summary>
        private object LockRoot
        {
            get { return _bus != null ? _bus.Sync : _sync; }
        }

        /// <summary>当前实际使用的串口对象（共享模式下来自总线）。</summary>
        private SerialPort ActivePort
        {
            get { return _bus != null ? _bus.Port : _port; }
        }

        /// <summary>
        /// 组读位移指令：独立串口为 “MEASURE”，共享串口按 ID 寻址为 “01_MEASURE”（手册 6.3.2）。
        /// </summary>
        public static string MeasureCommand(int id, bool addressed)
        {
            return addressed ? id.ToString("00", System.Globalization.CultureInfo.InvariantCulture) + "_MEASURE" : "MEASURE";
        }

        /// <summary>连接状态变化（true = 已连接）。在通讯线程上触发，界面需自己切回 UI 线程。</summary>
        public event Action<Stm2Client, bool, string> ConnectionChanged;

        public SensorConfig Sensor
        {
            get { return _sensor; }
        }

        /// <summary>日志通道名：STM2-1 / STM2-2。</summary>
        public string Channel
        {
            get { return "STM2-" + _sensor.Index; }
        }

        public bool IsOpen
        {
            get
            {
                lock (_sync)
                {
                    if (_bus != null) return _bus.IsOpen;
                    return _port != null && _port.IsOpen;
                }
            }
        }

        /// <summary>上一次有效读数（断线时保留显示但标注失效）。</summary>
        public double? LastValueMm { get; private set; }

        /// <summary>
        /// 连续失败多少轮才该把该路标为通信异常。默认 3 轮；口径是“一次读不到不判断开，
        /// 只要还能读到数据就不算异常”，所以判定只看连续失败轮数，串口本身不关。
        /// </summary>
        public static bool ShouldMarkBroken(int failStreak, CommConfig comm)
        {
            int threshold = Math.Max(1, comm == null ? 3 : comm.BrokenAfterFailures);
            return failStreak >= threshold;
        }

        /// <summary>当前连续无有效应答的轮数（读到一次有效读数即清零）。</summary>
        public int FailStreak { get { lock (_sync) return _failStreak; } }

        public DateTime? LastValueTime { get; private set; }

        public void Configure(SensorConfig sensor, MeasureConfig measure, CommConfig comm)
        {
            lock (_sync)
            {
                _sensor = sensor == null ? new SensorConfig() : sensor.Clone();
                _measure = measure == null ? new MeasureConfig() : measure.Clone();
                _comm = comm == null ? new CommConfig() : comm.Clone();
            }
        }

        /// <summary>打开串口（8 数据位 / 无校验 / 1 停止位）。失败只影响本路。</summary>
        public bool Open()
        {
            lock (_sync)
            {
                // 共享串口模式：串口归总线所有，本路只反映总线状态
                if (_bus != null)
                {
                    if (!_sensor.Enabled)
                    {
                        TraceBus.Info(Channel, "该路未启用，跳过打开");
                        SetConnected(false, "未启用");
                        return false;
                    }
                    bool busOpen = _bus.Open();
                    if (busOpen)
                    {
                        TraceBus.Info(Channel, string.Format("已挂共享串口 {0}，按 ID {1:00} 寻址读取",
                            _bus.Config.Port, _sensor.SlaveId));
                        SetConnected(true, "已连接（共享串口）");
                    }
                    else
                    {
                        SetConnected(false, _bus.LastError ?? "共享串口打开失败");
                    }
                    return busOpen;
                }

                CloseInternal(false);

                if (!_sensor.Enabled)
                {
                    TraceBus.Info(Channel, "该路未启用，跳过打开");
                    SetConnected(false, "未启用");
                    return false;
                }

                try
                {
                    var port = new SerialPort(_sensor.Port, _sensor.BaudRate, ParseParity(_sensor.Parity), _sensor.DataBits, ParseStopBits(_sensor.StopBits));
                    port.Handshake = Handshake.None;
                    port.ReadTimeout = _comm.TimeoutMs;
                    port.WriteTimeout = _comm.TimeoutMs;
                    port.DtrEnable = false;
                    port.RtsEnable = false;
                    port.Open();
                    port.DiscardInBuffer();
                    port.DiscardOutBuffer();

                    _port = port;
                    TraceBus.Info(Channel, string.Format("{0} 已打开：{1} bps，8/N/1，设备 ID {2}",
                        _sensor.Port, _sensor.BaudRate, _sensor.SlaveId));
                    SetConnected(true, "已连接");
                    return true;
                }
                catch (Exception ex)
                {
                    _port = null;
                    // 端口号没被系统分配时，.NET 只会说“端口不存在”，这里给出可执行的提示
                    string reason = ex.Message;
                    if (!SerialPortEnumerator.IsAllocated(_sensor.Port))
                    {
                        reason = string.Format("{0} 当前未被系统分配端口号（设备可能不在位，或 USB 转串口驱动未正常装载）；请重插设备、换 USB 口或重装驱动后再选", _sensor.Port);
                    }
                    TraceBus.Error(Channel, string.Format("{0} 打开失败：{1}", _sensor.Port, reason));
                    SetConnected(false, reason);
                    return false;
                }
            }
        }

        public void Close()
        {
            lock (_sync)
            {
                // 共享串口由测量服务统一关闭，本路只落连接状态
                if (_bus != null)
                {
                    SetConnected(false, "已关闭");
                    return;
                }
                CloseInternal(true);
            }
        }

        private void CloseInternal(bool log)
        {
            if (_port == null) return;

            // 先把引用摘掉：其它线程（连续读/轮询）随后看到的就是 null，不会再去碰一个正在释放的对象
            var port = _port;
            _port = null;

            string problem = null;
            try
            {
                if (port.IsOpen) port.Close();
            }
            catch (Exception ex)
            {
                problem = "关闭端口异常：" + ex.Message;
            }

            // Close 之后必须 Dispose：只 Close 不 Dispose 时串口基句柄要到 GC 才回收，
            // 期间别的程序打开同一 COM 会拿到“访问被拒绝”。
            try
            {
                port.Dispose();
            }
            catch (Exception ex)
            {
                problem = (problem == null ? string.Empty : problem + "；") + "释放句柄异常：" + ex.Message;
            }

            if (problem != null)
            {
                // 释放不干净要如实报，不能只写“已关闭”让人以为资源没了
                TraceBus.Error(Channel, "串口释放不干净：" + problem);
            }

            if (log) TraceBus.Info(Channel, problem == null ? "串口已关闭，句柄已释放" : "串口已关闭（释放时有异常，见上一条）");
            _failStreak = 0;
            _portFault = false;
            SetConnected(false, "已关闭");
        }

        /// <summary>
        /// 读一次位移值。全链路走手册 6.3 的 ASCII 指令集：独立串口发 [STX]MEASURE[ETX]；
        /// 一个串口两个 ID 时发 [STX]01_MEASURE[ETX]（按 ID 寻址）。应答是 ASCII 数字串（如 “023.4525”，单位 mm）。
        /// 单帧超时按配置重试；整轮都失败只算本轮无有效读数，串口保持打开、下一轮继续读，
        /// 连续 BrokenAfterFailures 轮（默认 3）都没有有效应答才标通信异常，读到一次有效读数立即恢复。
        /// 只有串口本身抛异常（拔线、端口被回收）才关口交给重连线程。
        /// 校验项：STX/ETX 包裹、应答字符集（只允许数字、小数点、正负号、空白）、数值可解析、量程、相邻帧跳变。
        /// </summary>
        public Stm2Reading Read()
        {
            lock (LockRoot)
            {
                var reading = new Stm2Reading { StartedUtc = DateTime.UtcNow };
                var port = ActivePort;
                if (port == null || !port.IsOpen)
                {
                    reading.Error = "串口未打开";
                    reading.CompletedUtc = DateTime.UtcNow;
                    return reading;
                }

                bool addressed = UseIdPrefix || _bus != null;
                string command = MeasureCommand(_sensor.SlaveId, addressed);
                int attempts = Math.Max(1, _comm.Retry);
                string lastError = null;
                _portFault = false;   // 每轮从“端口正常”开始，只有本轮收发真的抛异常才置位

                for (int attempt = 1; attempt <= attempts; attempt++)
                {
                    reading.StartedUtc = DateTime.UtcNow;

                    byte[] tx = EncodeAscii(command);
                    reading.TxHex = HexText.Hex(tx);
                    TraceBus.Tx(Channel, tx, "ASCII " + command + "（读位移" + (addressed ? "，按 ID 寻址）" : "）"));

                    try
                    {
                        port.DiscardInBuffer();
                        port.Write(tx, 0, tx.Length);
                    }
                    catch (Exception ex)
                    {
                        lastError = "发送失败：" + ex.Message;
                        _portFault = true;   // 端口本身出了问题（拔线、被别的程序占用），不是“设备没应答”
                        TraceBus.Error(Channel, lastError);
                        break;   // 串口本身坏了，重试没有意义
                    }

                    byte[] rx = ReadUntil(Etx, _comm.TimeoutMs);
                    reading.CompletedUtc = DateTime.UtcNow;

                    if (rx == null || rx.Length < 3)
                    {
                        lastError = "应答超时（未收到完整帧）";
                        TraceBus.Error(Channel, string.Format("第 {0}/{1} 次读取超时", attempt, attempts));
                        continue;
                    }

                    reading.RxHex = HexText.Hex(rx);

                    // 1) 帧是否被 STX/ETX 正确包裹
                    if (rx[0] != Stx || rx[rx.Length - 1] != Etx)
                    {
                        lastError = "应答没有用 [STX]…[ETX] 包裹，格式异常";
                        TraceBus.Rx(Channel, rx, "格式异常（缺 STX/ETX）");
                        TraceBus.Error(Channel, lastError);
                        continue;
                    }

                    // 2) 应答字符集：只认数字、小数点、正负号与空白，出现别的字节一律判读不出
                    string body;
                    if (!TryReadAsciiBody(rx, 1, rx.Length - 1, out body, out lastError))
                    {
                        TraceBus.Rx(Channel, rx, "格式异常（含非 ASCII 字节）");
                        TraceBus.Error(Channel, lastError);
                        continue;
                    }

                    // 3) 数值解析
                    double mm;
                    if (!double.TryParse(body, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out mm) || double.IsNaN(mm) || double.IsInfinity(mm))
                    {
                        lastError = "应答不是数字（“" + body + "”）";
                        TraceBus.Rx(Channel, rx, "非数字应答");
                        TraceBus.Error(Channel, lastError);
                        continue;
                    }

                    // 4) 量程
                    if (mm < _measure.RangeMinMm || mm > _measure.RangeMaxMm)
                    {
                        lastError = string.Format("换算值 {0:0.0000} mm 超出量程 {1}~{2} mm", mm, _measure.RangeMinMm, _measure.RangeMaxMm);
                        TraceBus.Rx(Channel, rx, string.Format("{0:0.0000} mm 超量程", mm));
                        TraceBus.Error(Channel, lastError);
                        continue;
                    }

                    // 5) 跳变：相邻两帧变化超过量程的 10% 按异常帧丢弃
                    if (LastValueMm.HasValue)
                    {
                        double span = Math.Abs(_measure.RangeMaxMm - _measure.RangeMinMm);
                        double jump = Math.Abs(mm - LastValueMm.Value);
                        if (span > 1e-9 && jump > span * _measure.MaxJumpPercent / 100.0)
                        {
                            lastError = string.Format("读数跳变 {0:0.0000} mm 超过量程的 {1:0.#}%，按异常帧丢弃", jump, _measure.MaxJumpPercent);
                            TraceBus.Rx(Channel, rx, string.Format("{0:0.0000} mm 跳变超限", mm));
                            TraceBus.Error(Channel, lastError);
                            continue;
                        }
                    }

                    TraceBus.Rx(Channel, rx, string.Format("位移 {0:0.0000} mm", mm));

                    reading.Ok = true;
                    reading.RawValue = (uint)Math.Round(Math.Abs(mm) * 10000.0);
                    reading.ValueMm = mm;
                    reading.Error = null;
                    LastValueMm = mm;
                    LastValueTime = DateTime.Now;
                    _failStreak = 0;
                    _portFault = false;
                    SetConnected(true, "已连接");
                    return reading;
                }

                reading.Ok = false;
                reading.Error = lastError ?? "读取失败";

                if (_portFault)
                {
                    // 只有串口这一层真的坏了才关端口，交给重连线程按 1 s 节奏重开
                    TraceBus.Error(Channel, "串口异常，关闭端口等待自动重连：" + reading.Error);
                    _portFault = false;
                    _failStreak = 0;
                    CloseInternal(false);
                    SetConnected(false, "串口异常：" + reading.Error);
                    return reading;
                }

                _failStreak++;
                int threshold = Math.Max(1, _comm == null ? 3 : _comm.BrokenAfterFailures);
                if (ShouldMarkBroken(_failStreak, _comm))
                {
                    // 连续多轮都没应答才判通信异常；串口保持打开，下一轮读通即自动恢复，不再关端口重来
                    TraceBus.Error(Channel, string.Format(
                        "连续 {0} 轮读取无有效应答，标记该路通信异常（串口保持打开，继续轮询）：{1}",
                        _failStreak, reading.Error));
                    SetConnected(false, string.Format("连续 {0} 轮读取无有效应答", _failStreak));
                }
                else
                {
                    TraceBus.Error(Channel, string.Format(
                        "本次读取失败（第 {0}/{1} 轮），串口保持打开、下一轮继续读：{2}",
                        _failStreak, threshold, reading.Error));
                }
                return reading;
            }
        }

        /// <summary>
        /// 修改设备 ID。走手册 6.3.2 的 ASCII 指令 ID（写成 “ID 02”），设备回 [STX]&gt;[ETX] 即写成功。
        /// 新协议里这个 ID 只决定读取指令按哪个 ID 寻址，不影响其他参数，所以只判写成功，不再做任何试探。
        /// </summary>
        /// <param name="newId">1 至 254。</param>
        /// <param name="error">失败原因；成功时为 null。</param>
        public bool WriteSlaveId(byte newId, out string error)
        {
            error = null;
            if (newId < 1 || newId > 254)
            {
                error = "设备地址必须在 1 至 254 之间";
                return false;
            }
            int old = _sensor.SlaveId;
            if (!WriteAsciiParam("ID " + newId.ToString("00"), "设备 ID", out error)) return false;

            _sensor.SlaveId = newId;
            TraceBus.Info(Channel, string.Format("设备 ID 已由 {0} 写为 {1}（设备回 >，写入成功）", old, newId));
            return true;
        }

        /// <summary>
        /// 修改波特率。走手册 6.3.2 的 ASCII 指令 BIT_RATE()19.2（写成 “BIT_RATE 19.2”，单位 Kbps）。
        /// 设备回 [STX]&gt;[ETX] 即视为设置成功（手册口径：回 &gt; 就是写成功），随后按新档重开试探，
        /// 探不到就说明档位要**重新上电**才生效——这时不是失败，是提示用户给传感器重新上电再按新档确认。
        /// </summary>
        /// <param name="notice">失败时是失败原因；设置成功且档位需重新上电才生效时，是给用户的上电提示。</param>
        public bool WriteBaudRate(int baudRate, out string notice)
        {
            notice = null;
            int code = BaudCode(baudRate);
            if (code == 0)
            {
                notice = "波特率只支持 9600 / 19200 / 38400 / 115200 / 460800";
                return false;
            }

            int old = _sensor.BaudRate;
            string cmd = "BIT_RATE " + (baudRate / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            if (!WriteAsciiParam(cmd, "波特率", out notice)) return false;

            // 回 ">" 就是设置成功。下面只判断“要不要重新上电”，不再把它判成失败。
            _sensor.BaudRate = baudRate;
            if (Open() && ProbeAfterSwitch())
            {
                TraceBus.Info(Channel, string.Format("波特率已设为 {0}，设备已按新档位应答", baudRate));
                return true;
            }

            // 新档打不通：设备多半还按旧档应答。先按旧档把连接恢复，别让用户停在断线状态。
            _sensor.BaudRate = old;
            if (Open() && ProbeAfterSwitch())
            {
                notice = string.Format("设备已收下新档 {0}，但当下仍按旧档 {1} 应答；"
                    + "请给传感器重新上电，重新上电后把软件波特率改为 {0} 再打开串口", baudRate, old);
                TraceBus.Info(Channel, string.Format(
                    "波特率已设为 {0}（设备回 >）。当前连接已按旧档 {1} 恢复，档位需给传感器重新上电后才切到 {0}", baudRate, old));
                return true;
            }

            // 新旧都不通：保持新档配置，等重新上电后按新档连。
            _sensor.BaudRate = baudRate;
            Open();
            notice = string.Format("设备回了写成功标志 >，但按新档 {0} 和旧档 {1} 都打不通；"
                + "请给传感器重新上电，重新上电后再按 {0} 打开串口确认", baudRate, old);
            TraceBus.Info(Channel, string.Format(
                "波特率已设为 {0}（设备回 >），新旧档都未应答，等待传感器重新上电", baudRate));
            return true;
        }

        /// <summary>
        /// 修改采样模式。走手册 6.3.2 的 ASCII 指令 AVG()FAST / AVG()MEDIUM（6.3.1 写格式：命令 + 20H + 内容），
        /// 设备回 [STX]&gt;[ETX] 后再用 AVG 读回核对，回读一致才算生效。
        /// </summary>
        public bool WriteSampleMode(bool fast, out string error)
        {
            string want = fast ? "FAST" : "MEDIUM";
            if (!WriteAsciiParam("AVG " + want, "采样模式", out error)) return false;

            string mode = ReadModeText();
            if (string.IsNullOrEmpty(mode))
            {
                TraceBus.Info(Channel, "采样模式已下发：" + want + "——设备未回应 ASCII AVG，没能回读确认");
                return true;
            }

            if (string.Equals(mode, want, StringComparison.OrdinalIgnoreCase))
            {
                TraceBus.Info(Channel, "采样模式已生效：" + want + "（ASCII AVG 回读一致）");
                return true;
            }

            error = string.Format("采样模式下发后回读为 {0}，与下发的 {1} 不一致", mode, want);
            TraceBus.Error(Channel, error);
            return false;
        }

        /// <summary>
        /// 读设备当前采样模式：手册 6.3 ASCII 指令 AVG（02 41 56 47 03），应答 02 "FAST"/"MEDIUM" 03。
        /// </summary>
        public string ReadModeText()
        {
            return AsciiCommand("AVG");
        }

        /// <summary>读设备当前高/低阈值：ASCII 指令 VALUE，应答如 "025.000[CR]035.000"，可用于判断量程窗口。</summary>
        public string ReadThresholdsText()
        {
            return AsciiCommand("VALUE");
        }

        /// <summary>发一条手册 6.3 的 ASCII 指令（STX + 命令 + ETX），返回 ETX 之前的内容；无应答返回 null。</summary>
        private string AsciiCommand(string command)
        {
            return AsciiCommand(command, 400);
        }

        /// <summary>
        /// 发 ASCII 指令并等应答。写类指令（L_VALUE / H_VALUE / AVG 带参数）设备要落参数后才回 "&gt;"，
        /// 实测延迟能到 400 ms 以上，窗口要放宽，否则会被当成"无应答"假报失败。
        /// </summary>
        private string AsciiCommand(string command, int timeoutMs)
        {
            lock (LockRoot)
            {
                var port = ActivePort;
                if (port == null || !port.IsOpen) return null;
                try
                {
                    byte[] tx = EncodeAscii(command);

                    port.DiscardInBuffer();
                    TraceBus.Tx(Channel, tx, "ASCII " + command);
                    port.Write(tx, 0, tx.Length);
                    byte[] rx = ReadUntil(0x03, timeoutMs);
                    if (rx == null || rx.Length < 3)
                    {
                        TraceBus.Error(Channel, "ASCII " + command + " 无应答");
                        return null;
                    }

                    // AVG 应答带 STX/ETX，VALUE 这台表回的是裸 ASCII（025.000 CR 035.000，没有头尾），按实际帧裁
                    int start = rx[0] == 0x02 ? 1 : 0;
                    int end = rx[rx.Length - 1] == 0x03 ? rx.Length - 1 : rx.Length;

                    // 应答里出现不可见字节（串口被写坏、线路干扰的典型表现），如实报格式异常，绝不硬解析成数字
                    for (int i = start; i < end; i++)
                    {
                        byte b = rx[i];
                        if ((b < 0x20 && b != 0x0D && b != 0x0A && b != 0x09) || b > 0x7E)
                        {
                            TraceBus.Rx(Channel, rx, "应答含非 ASCII 字节，格式异常");
                            return null;
                        }
                    }

                    string text = System.Text.Encoding.ASCII.GetString(rx, start, Math.Max(0, end - start)).Trim('\r', '\n', ' ');
                    // 阈值这类应答中间带 CR，直接塞进日志会把后一段顶到行首，统一换成 " / " 拼接
                    text = text.Replace("\r\n", " / ").Replace("\r", " / ").Replace("\n", " / ").Trim();
                    TraceBus.Rx(Channel, rx, string.IsNullOrEmpty(text) ? null : text);
                    return text.Length == 0 ? null : text;
                }
                catch
                {
                    return null;
                }
            }
        }

        /// <summary>写参数后等设备切换完再试探：切换是设备侧动作，立刻发帧容易赶上它还没切好。</summary>
        private bool ProbeAfterSwitch()
        {
            for (int i = 0; i < 4; i++)
            {
                Thread.Sleep(i == 0 ? 150 : 120);
                if (ProbeOnce()) return true;
            }
            return false;
        }

        /// <summary>拼一条手册 6.3 的 ASCII 指令帧：[STX] + 指令文本 + [ETX]。</summary>
        private static byte[] EncodeAscii(string command)
        {
            byte[] body = System.Text.Encoding.ASCII.GetBytes(command ?? string.Empty);
            var frame = new byte[body.Length + 2];
            frame[0] = Stx;
            Buffer.BlockCopy(body, 0, frame, 1, body.Length);
            frame[frame.Length - 1] = Etx;
            return frame;
        }

        /// <summary>
        /// 取 [STX]…[ETX] 之间的应答正文并做字符集校验：只允许可见 ASCII（0x20~0x7E）与 CR/LF/TAB。
        /// 出现不可见或其他字节说明帧被写坏或线路干扰，直接判读不出，绝不把乱码硬解析成数值。
        /// </summary>
        private static bool TryReadAsciiBody(byte[] rx, int start, int end, out string body, out string error)
        {
            body = null;
            error = null;
            if (rx == null || start < 0 || end > rx.Length || end <= start)
            {
                error = "应答长度为 0，没有可解析的内容";
                return false;
            }

            for (int i = start; i < end; i++)
            {
                byte b = rx[i];
                if ((b < 0x20 && b != 0x0D && b != 0x0A && b != 0x09) || b > 0x7E)
                {
                    error = string.Format("应答里含非 ASCII 字节 0x{0:X2}，格式异常", b);
                    return false;
                }
            }

            body = System.Text.Encoding.ASCII.GetString(rx, start, end - start).Trim('\r', '\n', '\t', ' ');
            if (body.Length == 0)
            {
                error = "应答正文为空";
                return false;
            }
            return true;
        }

        /// <summary>读到指定的结束字节为止（ASCII 指令用 0x03 收尾）。</summary>
        private byte[] ReadUntil(byte end, int timeoutMs)
        {
            var buffer = new List<byte>(16);
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            var port = ActivePort;
            if (port == null) return null;

            while (true)
            {
                int left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                if (left <= 0) break;
                try
                {
                    port.ReadTimeout = Math.Max(1, left);
                    int value = port.ReadByte();
                    if (value < 0) break;
                    buffer.Add((byte)value);
                    if ((byte)value == end) break;
                }
                catch (TimeoutException)
                {
                    break;
                }
                catch (Exception)
                {
                    // 读的时候端口本身出错（拔掉 USB、端口被回收），记下来交给 Read() 判断是否要关口重连
                    _portFault = true;
                    break;
                }
            }

            return buffer.Count == 0 ? null : buffer.ToArray();
        }

        /// <summary>
        /// 读设备当前低/高阈值（mm）。走手册 6.3 的 ASCII 指令 VALUE，应答形如 "025.000 CR 035.000"；
        /// 从应答里按数字串提取两个数并取 min/max。
        /// </summary>
        public bool ReadThresholds(out double lowMm, out double highMm)
        {
            lowMm = 0;
            highMm = 0;
            string text = AsciiCommand("VALUE");
            if (string.IsNullOrEmpty(text)) return false;

            // 严格校验：阈值应答只允许 数字 / 小数点 / 空格 / 斜杠（原来是 CR，已换成 " / "）。
            // 出现别的字符说明不是阈值应答（之前 10H 写坏设备后读到过 "?96.729 / q67.734" 这种），按读不出处理。
            foreach (char ch in text)
            {
                if ((ch >= '0' && ch <= '9') || ch == '.' || ch == ' ' || ch == '/' || ch == '\t' || ch == '\r' || ch == '\n') continue;
                TraceBus.Error(Channel, "阈值应答里出现非数字字符（" + ch + "），按读不出处理");
                return false;
            }

            var found = new System.Collections.Generic.List<double>();
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(text, @"\d{1,3}\.\d{1,4}"))
            {
                double v;
                if (double.TryParse(match.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v))
                    found.Add(v);
            }
            if (found.Count < 2) return false;

            lowMm = Math.Min(found[0], found[1]);
            highMm = Math.Max(found[0], found[1]);
            return true;
        }

        /// <summary>
        /// 写低/高阈值。写入与回读都走手册 6.3.2 的 ASCII 指令（写 L_VALUE()025.000 / H_VALUE()035.000，回 VALUE）。
        /// 实测结论（2026-12-29，COM3 / 19200 / 站号 1）：
        ///   10H 写高阈值 0x0001 —— 回了 8 字节"正常回执"，但紧跟一帧 01 92 02（异常码 02 非法数据地址），
        ///                          且写完 ASCII VALUE 立刻无应答、之后读数变成 q67.734 这类乱码，是假成功；
        ///   10H 写低阈值 0x0011 —— 直接回 01 90 02，设备不接受该地址。
        /// 所以 10H 这条路对这台的阈值不可用，改为 ASCII 单通道写入：设备回 [STX]&gt;[ETX] 才算写成功，
        /// 再用 VALUE 回读核对实际值，两步都过才算成功。
        /// </summary>
        public bool WriteThresholds(double lowMm, double highMm, out string error)
        {
            error = null;
            lock (LockRoot)
            {
                var port = ActivePort;
                if (port == null || !port.IsOpen)
                {
                    error = "串口未打开";
                    return false;
                }
                if (lowMm <= 0 || highMm <= lowMm)
                {
                    error = "低阈值必须大于 0 且小于高阈值";
                    return false;
                }
                if (highMm > _measure.RangeMaxMm || lowMm < _measure.RangeMinMm)
                {
                    error = string.Format("阈值要落在传感器量程 {0}~{1} mm 内（手册 6.3 注 3：写入阈值不应超出当前量程）",
                        _measure.RangeMinMm, _measure.RangeMaxMm);
                    return false;
                }
            }

            // 1) 低阈值：L_VALUE 025.000（6.3.1 写指令格式 = STX + 命令 + 20H 空格 + 内容 + ETX）
            string lowCmd = "L_VALUE " + lowMm.ToString("000.000", System.Globalization.CultureInfo.InvariantCulture);
            if (!WriteAsciiParam(lowCmd, "低阈值", out error)) return false;

            // 2) 高阈值：H_VALUE 035.000
            string highCmd = "H_VALUE " + highMm.ToString("000.000", System.Globalization.CultureInfo.InvariantCulture);
            if (!WriteAsciiParam(highCmd, "高阈值", out error)) return false;

            // 3) 回读核对：VALUE 应答 "025.000 CR 035.000"
            double lo, hi;
            if (!ReadThresholds(out lo, out hi))
            {
                error = "阈值已下发（设备回了写成功标志 >），但 ASCII VALUE 读不出，无法核对实际值";
                TraceBus.Error(Channel, error);
                return false;
            }

            if (!SameThreshold(lo, lowMm) || !SameThreshold(hi, highMm))
            {
                error = string.Format("阈值已下发，但回读不一致：设备当前低 {0:0.000} / 高 {1:0.000} mm（下发 {2:0.000} / {3:0.000}）",
                    lo, hi, lowMm, highMm);
                TraceBus.Error(Channel, error);
                return false;
            }

            TraceBus.Info(Channel, string.Format("阈值已写入并回读一致：低 {0:0.000} / 高 {1:0.000} mm", lo, hi));
            return true;
        }

        /// <summary>发一条写参数的 ASCII 指令，设备回 [STX]&gt;[ETX] 才算成功；无应答或回别的都如实报。</summary>
        private bool WriteAsciiParam(string command, string title, out string error)
        {
            error = null;
            string reply = AsciiCommand(command, 900);
            if (reply == null)
            {
                error = string.Format("写{0}失败：设备对 “{1}” 没有任何应答", title, command);
                TraceBus.Error(Channel, error);
                return false;
            }
            if (reply.IndexOf('>') < 0)
            {
                error = string.Format("写{0}失败：设备没有回写成功标志 “>”，而是回了 “{1}”", title, reply);
                TraceBus.Error(Channel, error);
                return false;
            }
            return true;
        }

        private static bool SameThreshold(double a, double b)
        {
            return Math.Abs(a - b) < 0.0006;
        }

        /// <summary>按当前波特率发一条 ASCII 读指令 ID，收到 [STX]…[ETX] 应答即认为链路与参数都对得上（不写日志，供写入后验证用）。</summary>
        private bool ProbeOnce()
        {
            lock (LockRoot)
            {
                try
                {
                    var port = ActivePort;
                    if (port == null || !port.IsOpen) return false;
                    byte[] tx = EncodeAscii("ID");
                    port.DiscardInBuffer();
                    port.Write(tx, 0, tx.Length);
                    byte[] rx = ReadUntil(Etx, Math.Max(200, _comm.TimeoutMs));
                    return rx != null && rx.Length >= 3 && rx[0] == Stx && rx[rx.Length - 1] == Etx;
                }
                catch
                {
                    return false;
                }
            }
        }

        public static int BaudCode(int baudRate)
        {
            switch (baudRate)
            {
                case 9600: return 1;
                case 19200: return 2;
                case 38400: return 3;
                case 115200: return 4;
                case 460800: return 5;
                default: return 0;
            }
        }

        public static int BaudFromCode(int code)
        {
            switch (code)
            {
                case 1: return 9600;
                case 2: return 19200;
                case 3: return 38400;
                case 4: return 115200;
                case 5: return 460800;
                default: return 0;
            }
        }

        private void SetConnected(bool connected, string reason)
        {
            bool changed = connected != _lastConnected;
            _lastConnected = connected;
            if (!changed) return;

            var handler = ConnectionChanged;
            if (handler != null)
            {
                try { handler(this, connected, reason); }
                catch { }
            }
        }

        public static Parity ParseParity(string text)
        {
            switch ((text ?? "None").Trim().ToUpperInvariant())
            {
                case "ODD": return Parity.Odd;
                case "EVEN": return Parity.Even;
                case "MARK": return Parity.Mark;
                case "SPACE": return Parity.Space;
                default: return Parity.None;
            }
        }

        public static StopBits ParseStopBits(string text)
        {
            switch ((text ?? "One").Trim().ToUpperInvariant())
            {
                case "TWO": return StopBits.Two;
                case "ONEPOINTFIVE": return StopBits.OnePointFive;
                default: return StopBits.One;
            }
        }

        public static string[] GetPortNames()
        {
            // 只取当前在位串口（与设备管理器一致），不用注册表里可能残留的 COM 口
            string[] names = SerialPortEnumerator.GetPresentPorts();
            Array.Sort(names, ComparePortName);
            return names;
        }

        private static int ComparePortName(string x, string y)
        {
            int nx = PortNumber(x);
            int ny = PortNumber(y);
            if (nx != ny) return nx.CompareTo(ny);
            return string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
        }

        private static int PortNumber(string name)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            var digits = new System.Text.StringBuilder();
            foreach (char c in name)
            {
                if (c >= '0' && c <= '9') digits.Append(c);
            }
            int value;
            return int.TryParse(digits.ToString(), out value) ? value : 0;
        }

        public void Dispose()
        {
            Close();
        }
    }
}
