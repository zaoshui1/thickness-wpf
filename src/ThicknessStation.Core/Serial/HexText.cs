using System.Text;

namespace ThicknessStation.Core.Serial
{
    /// <summary>把字节数组格式化成 "01 03 04 FA 33" 这样的十六进制字符串，日志与调试页共用。</summary>
    public static class HexText
    {
        public static string Hex(byte[] data)
        {
            if (data == null || data.Length == 0) return string.Empty;
            var sb = new StringBuilder(data.Length * 3);
            for (int i = 0; i < data.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(data[i].ToString("X2"));
            }
            return sb.ToString();
        }
    }
}
