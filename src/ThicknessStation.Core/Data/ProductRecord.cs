using System;
using System.Collections.Generic;

namespace ThicknessStation.Core.Data
{
    /// <summary>Product 表一行（需求表 6）：一次测量对应一条记录。</summary>
    public sealed class ProductRecord
    {
        /// <summary>SQLite 内部 rowid，仅用于界面勾选删除，不进报表。</summary>
        public long RowId { get; set; }

        public DateTime Time { get; set; }
        public string Sn { get; set; }
        public double Value1 { get; set; }
        public double Value2 { get; set; }
        public double Thickness { get; set; }
        public string Result { get; set; }
        public string RunLogPath { get; set; }
        public string ReportPath { get; set; }

        public string TimeText
        {
            get { return Time.ToString("yyyy-MM-dd HH:mm:ss"); }
        }

        public string Value1Text
        {
            get { return Value1.ToString("0.0000"); }
        }

        public string Value2Text
        {
            get { return Value2.ToString("0.0000"); }
        }

        public string ThicknessText
        {
            get { return Thickness.ToString("0.0000"); }
        }

        public bool Pass
        {
            get { return string.Equals(Result, "Pass", StringComparison.OrdinalIgnoreCase); }
        }
    }

    /// <summary>界面计数区用的统计（全部按数据库统计，不用内存自增）。</summary>
    public sealed class RecordStats
    {
        public long Total { get; set; }
        public long Today { get; set; }
        public long Pass { get; set; }
        public long Fail { get; set; }

        public string YieldText
        {
            get
            {
                if (Total <= 0) return "--";
                return (Pass * 100.0 / Total).ToString("0.0") + " %";
            }
        }
    }

    /// <summary>调试页 SQL 预览结果。</summary>
    public sealed class PreviewResult
    {
        public string[] Columns = new string[0];
        public List<string[]> Rows = new List<string[]>();
        public string Error;
        public bool Ok { get { return string.IsNullOrEmpty(Error); } }
    }
}
