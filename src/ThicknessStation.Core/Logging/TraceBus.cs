using System;
using System.IO;
using System.Text;

namespace ThicknessStation.Core.Logging
{
    /// <summary>
    /// 报文/事件总线：界面订阅事件做显示，同时按日期写本地日志文件。
    /// 日志文件不设自动清理（需求 2.2）；目录由配置里的“日志目录”决定。
    /// </summary>
    public static class TraceBus
    {
        private static readonly object Sync = new object();

        public static event Action<TraceRecord> Published;

        private static string _logDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");

        public static string LogDirectory
        {
            get { return _logDirectory; }
            set
            {
                lock (Sync)
                {
                    _logDirectory = string.IsNullOrWhiteSpace(value)
                        ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs")
                        : value;
                }
            }
        }

        /// <summary>当前日期的日志文件（记录表里的 RunLogPath 就用它）。</summary>
        public static string CurrentLogFile
        {
            get { return Path.Combine(LogDirectory, DateTime.Now.ToString("yyyy-MM-dd") + ".log"); }
        }

        public static void Publish(TraceRecord record)
        {
            if (record == null) return;
            WriteFile(record);
            var handler = Published;
            if (handler != null)
            {
                try { handler(record); }
                catch { /* 界面异常不影响接口 */ }
            }
        }

        public static void Tx(string channel, byte[] data, string note = null)
        {
            Publish(new TraceRecord(channel, TraceDirection.Tx, data, note));
        }

        public static void Rx(string channel, byte[] data, string note = null)
        {
            Publish(new TraceRecord(channel, TraceDirection.Rx, data, note));
        }

        public static void Info(string channel, string message)
        {
            Publish(new TraceRecord(channel, TraceDirection.Info, null, message));
        }

        public static void Error(string channel, string message)
        {
            Publish(new TraceRecord(channel, TraceDirection.Error, null, message));
        }

        private static void WriteFile(TraceRecord record)
        {
            try
            {
                lock (Sync)
                {
                    if (string.IsNullOrEmpty(_logDirectory)) return;
                    if (!Directory.Exists(_logDirectory)) Directory.CreateDirectory(_logDirectory);
                    string path = Path.Combine(_logDirectory, record.Time.ToString("yyyy-MM-dd") + ".log");
                    File.AppendAllText(path, record.ToFileLine() + Environment.NewLine, new UTF8Encoding(false));
                }
            }
            catch
            {
                // 日志写失败不能影响通讯
            }
        }
    }
}
