using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using ThicknessStation.Core.Logging;

namespace ThicknessStation.App.Services
{
    /// <summary>
    /// 全局运行日志缓冲：订阅 TraceBus 的所有通道（STM2-1 / STM2-2 / 测量 / 数据库 / 报表 / 参数 / 系统），
    /// 保留最近 N 条并通知界面刷新。面板重建时也能从这里回填历史。
    /// </summary>
    public static class TraceLogBuffer
    {
        public const int Capacity = 500;

        private static readonly List<string> Lines = new List<string>();
        private static readonly object Gate = new object();
        private static bool _attached;

        public static event Action Changed;

        public static void Attach()
        {
            if (_attached) return;
            _attached = true;
            TraceBus.Published += OnPublished;
        }

        private static void OnPublished(TraceRecord record)
        {
            if (record == null) return;

            string line = Format(record);
            lock (Gate)
            {
                Lines.Add(line);
                if (Lines.Count > Capacity) Lines.RemoveRange(0, Lines.Count - Capacity);
            }

            var app = Application.Current;
            if (app == null) return;

            var dispatcher = app.Dispatcher;
            if (dispatcher.CheckAccess()) RaiseChanged();
            else dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RaiseChanged));
        }

        private static void RaiseChanged()
        {
            var handler = Changed;
            if (handler == null) return;
            try { handler(); }
            catch { }
        }

        public static string[] Snapshot()
        {
            lock (Gate) return Lines.ToArray();
        }

        public static string SnapshotText()
        {
            lock (Gate) return string.Join(Environment.NewLine, Lines.ToArray());
        }

        public static int Count
        {
            get { lock (Gate) return Lines.Count; }
        }

        /// <summary>一行：时间  通道  [方向] 正文 / 说明。</summary>
        private static string Format(TraceRecord record)
        {
            var sb = new StringBuilder();
            sb.Append(record.TimeText).Append("  ");
            sb.Append(Pad(record.Channel, 8)).Append(' ');
            sb.Append('[').Append(record.DirectionText).Append("] ");

            string body = record.ShowText(true);
            if (string.IsNullOrEmpty(body)) body = record.Raw == null ? string.Empty : record.HexText;
            sb.Append(body);
            return sb.ToString();
        }

        /// <summary>中文字符按两列宽估算，让通道列在等宽字体下对齐。</summary>
        private static string Pad(string text, int width)
        {
            if (string.IsNullOrEmpty(text)) return new string(' ', width);

            int visual = 0;
            foreach (char c in text) visual += c > 0x7F ? 2 : 1;

            if (visual >= width) return text;
            return text + new string(' ', width - visual);
        }
    }
}
