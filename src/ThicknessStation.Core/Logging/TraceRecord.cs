using System;
using System.Text;

namespace ThicknessStation.Core.Logging
{
    public enum TraceDirection
    {
        Tx,
        Rx,
        Info,
        Error
    }

    /// <summary>一条报文/事件记录：保留原始字节，ASCII 与 HEX 两种呈现。</summary>
    public sealed class TraceRecord
    {
        public TraceRecord(string channel, TraceDirection direction, byte[] raw, string note)
        {
            Time = DateTime.Now;
            Channel = channel ?? string.Empty;
            Direction = direction;
            Raw = raw ?? new byte[0];
            Note = note;
        }

        public DateTime Time { get; private set; }
        public string Channel { get; private set; }
        public TraceDirection Direction { get; private set; }
        public byte[] Raw { get; private set; }
        public string Note { get; private set; }

        public string TimeText
        {
            get { return Time.ToString("HH:mm:ss.fff"); }
        }

        public string DirectionText
        {
            get
            {
                switch (Direction)
                {
                    case TraceDirection.Tx: return "TX";
                    case TraceDirection.Rx: return "RX";
                    case TraceDirection.Error: return "ERR";
                    default: return "··";
                }
            }
        }

        /// <summary>可打印字符原样，控制字符转义为 \r \n \t，其余不可打印用 . 占位。</summary>
        public string AsciiText
        {
            get
            {
                if (Raw.Length == 0) return string.Empty;
                var sb = new StringBuilder(Raw.Length + 8);
                foreach (byte b in Raw)
                {
                    if (b == 0x0D) sb.Append("\\r");
                    else if (b == 0x0A) sb.Append("\\n");
                    else if (b == 0x09) sb.Append("\\t");
                    else if (b >= 0x20 && b <= 0x7E) sb.Append((char)b);
                    else if (b >= 0x80) sb.Append((char)b);
                    else sb.Append('.');
                }
                return sb.ToString();
            }
        }

        public string HexText
        {
            get
            {
                if (Raw.Length == 0) return string.Empty;
                var sb = new StringBuilder(Raw.Length * 3);
                for (int i = 0; i < Raw.Length; i++)
                {
                    if (i > 0) sb.Append(' ');
                    sb.Append(Raw[i].ToString("X2"));
                }
                return sb.ToString();
            }
        }

        /// <summary>界面显示文本：ASCII/HEX 视图 + 说明（说明与正文重复时只显示一次）。</summary>
        public string ShowText(bool hex)
        {
            string body = hex ? HexText : AsciiText;
            if (Direction == TraceDirection.Info || Direction == TraceDirection.Error)
            {
                return string.IsNullOrEmpty(Note) ? body : Note;
            }
            if (string.IsNullOrEmpty(Note)) return body;
            if (hex) return body + "   " + Note;

            string plain = body.Replace("\\r", string.Empty).Replace("\\n", string.Empty).Trim();
            return string.Equals(plain, Note.Trim(), StringComparison.Ordinal) ? body : body + "   " + Note;
        }

        /// <summary>落盘用文本（毫秒级时间 + 通道 + 方向 + 十六进制原文 + 说明）。</summary>
        public string ToFileLine()
        {
            string body = Raw.Length > 0 ? HexText : string.Empty;
            var sb = new StringBuilder();
            sb.Append(Time.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append('\t');
            sb.Append(Channel).Append('\t');
            sb.Append('[').Append(DirectionText).Append("] ");
            if (Direction == TraceDirection.Info || Direction == TraceDirection.Error)
            {
                sb.Append(string.IsNullOrEmpty(Note) ? body : Note);
            }
            else
            {
                sb.Append(body);
                if (!string.IsNullOrEmpty(Note)) sb.Append("   ").Append(Note);
            }
            return sb.ToString();
        }
    }
}
