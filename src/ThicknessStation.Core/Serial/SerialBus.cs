using System;
using System.IO.Ports;
using ThicknessStation.Core.Config;
using ThicknessStation.Core.Logging;

namespace ThicknessStation.Core.Serial
{
    /// <summary>
    /// 「一个串口两个 ID」模式下的共享串口：两台 STM2 挂在同一条总线上，共用一个 SerialPort。
    /// 总线上同一时刻只能有一帧，收发统一走 <see cref="Sync"/> 这把锁（两路 STM2Client 共用它）。
    /// 串口的开关属于总线，不属于某一路；某一路断开不影响总线。
    /// </summary>
    public sealed class SerialBus : IDisposable
    {
        private readonly object _sync = new object();
        private SerialPort _port;
        private SensorConfig _config;
        private CommConfig _comm;

        public SerialBus(SensorConfig sensor, CommConfig comm)
        {
            _config = sensor == null ? new SensorConfig() : sensor.Clone();
            _comm = comm == null ? new CommConfig() : comm.Clone();
        }

        /// <summary>日志通道名。</summary>
        public const string ChannelName = "总线";

        /// <summary>两路 STM2Client 共用的收发锁。</summary>
        public object Sync { get { return _sync; } }

        public SerialPort Port
        {
            get { lock (_sync) return _port; }
        }

        public bool IsOpen
        {
            get { lock (_sync) return _port != null && _port.IsOpen; }
        }

        /// <summary>上一次打开失败的原因（界面与日志用）。</summary>
        public string LastError { get; private set; }

        public SensorConfig Config
        {
            get { lock (_sync) return _config; }
        }

        public void Configure(SensorConfig sensor, CommConfig comm)
        {
            lock (_sync)
            {
                _config = sensor == null ? new SensorConfig() : sensor.Clone();
                _comm = comm == null ? new CommConfig() : comm.Clone();
            }
        }

        /// <summary>打开共享串口（已经在开就直接返回成功，不重复开）。</summary>
        public bool Open()
        {
            lock (_sync)
            {
                if (_port != null && _port.IsOpen) return true;
                CloseInternal(false);

                if (!_config.Enabled)
                {
                    LastError = "该路未启用";
                    TraceBus.Info(ChannelName, "共享串口未启用，跳过打开");
                    return false;
                }

                try
                {
                    var port = new SerialPort(_config.Port, _config.BaudRate, ParseParity(_config.Parity), _config.DataBits, ParseStopBits(_config.StopBits));
                    port.Handshake = Handshake.None;
                    port.ReadTimeout = _comm.TimeoutMs;
                    port.WriteTimeout = _comm.TimeoutMs;
                    port.DtrEnable = false;
                    port.RtsEnable = false;
                    port.Open();
                    port.DiscardInBuffer();
                    port.DiscardOutBuffer();

                    _port = port;
                    LastError = null;
                    TraceBus.Info(ChannelName, string.Format("共享串口 {0} 已打开：{1} bps，8/N/1（两路传感器同挂此口，按 ID 寻址）",
                        _config.Port, _config.BaudRate));
                    return true;
                }
                catch (Exception ex)
                {
                    _port = null;
                    string reason = ex.Message;
                    if (!SerialPortEnumerator.IsAllocated(_config.Port))
                    {
                        reason = string.Format("{0} 当前未被系统分配端口号（设备可能不在位，或 USB 转串口驱动未正常装载）；请重插设备、换 USB 口或重装驱动后再选", _config.Port);
                    }
                    LastError = reason;
                    TraceBus.Error(ChannelName, string.Format("共享串口 {0} 打开失败：{1}", _config.Port, reason));
                    return false;
                }
            }
        }

        public void Close()
        {
            lock (_sync) CloseInternal(true);
        }

        private void CloseInternal(bool log)
        {
            var port = _port;
            _port = null;
            if (port == null) return;

            string problem = null;
            try
            {
                if (port.IsOpen) port.Close();
            }
            catch (Exception ex)
            {
                problem = "关闭端口异常：" + ex.Message;
            }

            try
            {
                port.Dispose();
            }
            catch (Exception ex)
            {
                problem = (problem == null ? string.Empty : problem + "；") + "释放句柄异常：" + ex.Message;
            }

            if (problem != null) TraceBus.Error(ChannelName, "共享串口释放不干净：" + problem);
            if (log) TraceBus.Info(ChannelName, problem == null ? "共享串口已关闭，句柄已释放" : "共享串口已关闭（释放时有异常，见上一条）");
        }

        public void Dispose()
        {
            Close();
        }

        internal static Parity ParseParity(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Parity.None;
            switch (text.Trim().ToUpperInvariant())
            {
                case "ODD": return Parity.Odd;
                case "EVEN": return Parity.Even;
                case "MARK": return Parity.Mark;
                case "SPACE": return Parity.Space;
                default: return Parity.None;
            }
        }

        internal static StopBits ParseStopBits(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return StopBits.One;
            switch (text.Trim().ToUpperInvariant())
            {
                case "TWO": return StopBits.Two;
                case "ONEPOINTFIVE": return StopBits.OnePointFive;
                default: return StopBits.One;
            }
        }
    }
}
