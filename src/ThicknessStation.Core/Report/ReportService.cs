using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ThicknessStation.Core.Config;
using ThicknessStation.Core.Data;

namespace ThicknessStation.Core.Report
{
    /// <summary>
    /// 报表输出（需求 2.5）：单件与批次都用同一套列定义，
    /// 列序 时间 / 工件号 / 传感器1读数 / 传感器2读数 / 厚度 / 结果，结果列 Pass 绿底 Fail 红底。
    /// 文件统一放在程序目录下的 report 子目录（可在设置页改）。
    /// </summary>
    public static class ReportService
    {
        public const string Channel = "报表";

        public static readonly string[] Headers =
        {
            "时间", "工件号", "传感器1读数（mm）", "传感器2读数（mm）", "厚度（mm）", "结果"
        };

        private static readonly double[] Widths = { 20, 22, 18, 18, 14, 10 };

        /// <summary>单件报表：文件名“工件号_yyyyMMddHHmmss.xlsx”。</summary>
        public static string WriteSingle(ThicknessConfig config, ProductRecord record)
        {
            if (record == null) throw new ArgumentNullException("record");

            string dir = config == null ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "report") : config.ResolveReportDir();
            string sn = string.IsNullOrWhiteSpace(record.Sn) ? "NO-SN" : record.Sn.Trim();
            string name = SanitizeFileName(sn) + "_" + record.Time.ToString("yyyyMMddHHmmss") + ".xlsx";
            string path = EnsureUniquePath(Path.Combine(dir, name));

            var sheet = new XlsxSheet { Name = "检验记录" };
            sheet.Headers.AddRange(Headers);
            sheet.ColumnWidths.AddRange(Widths);
            sheet.Rows.Add(Row(record));

            XlsxWriter.Write(path, sheet);
            return path;
        }

        /// <summary>批次报表：按查询的起止时间汇总同一模板，统计交给 Excel。</summary>
        public static string WriteBatch(ThicknessConfig config, IList<ProductRecord> records, DateTime? from, DateTime? to)
        {
            if (records == null) records = new List<ProductRecord>();

            string dir = config == null ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "report") : config.ResolveReportDir();
            string name = "批次_" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".xlsx";
            string path = EnsureUniquePath(Path.Combine(dir, name));

            var sheet = new XlsxSheet { Name = "批次汇总" };
            sheet.ColumnWidths.AddRange(Widths);
            sheet.Headers.AddRange(Headers);

            string range = string.Format("统计范围 {0} 至 {1}，共 {2} 件",
                from.HasValue ? from.Value.ToString("yyyy-MM-dd HH:mm:ss") : "最早",
                to.HasValue ? to.Value.ToString("yyyy-MM-dd HH:mm:ss") : "最新",
                records.Count);
            sheet.Title = "测厚检验批次报表　" + range;

            foreach (var record in records) sheet.Rows.Add(Row(record));

            XlsxWriter.Write(path, sheet);
            return path;
        }

        /// <summary>调试页用的样板报表（内容为示例行，不影响数据库）。</summary>
        public static string WriteSample(ThicknessConfig config, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                string dir = config == null ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "report") : config.ResolveReportDir();
                path = Path.Combine(dir, "样板报表_" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".xlsx");
            }

            var sample = new ProductRecord
            {
                Time = DateTime.Now,
                Sn = "SAMPLE-0001",
                Value1 = 12.3456,
                Value2 = 10.1234,
                Thickness = 2.2222,
                Result = "Pass"
            };
            var fail = new ProductRecord
            {
                Time = DateTime.Now.AddSeconds(1),
                Sn = "SAMPLE-0002",
                Value1 = 12.3456,
                Value2 = 11.1234,
                Thickness = 1.2222,
                Result = "Fail"
            };

            var sheet = new XlsxSheet { Name = "样板" };
            sheet.Headers.AddRange(Headers);
            sheet.ColumnWidths.AddRange(Widths);
            sheet.Rows.Add(Row(sample));
            sheet.Rows.Add(Row(fail));

            XlsxWriter.Write(path, sheet);
            return path;
        }

        private static object[] Row(ProductRecord record)
        {
            return new object[]
            {
                record.Time.ToString("yyyy-MM-dd HH:mm:ss"),
                record.Sn ?? string.Empty,
                record.Value1,
                record.Value2,
                record.Thickness,
                record.Result ?? string.Empty
            };
        }

        /// <summary>工件号里不能进文件名的字符换成下划线。</summary>
        public static string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "NO-SN";
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            }
            string text = sb.ToString().Trim();
            if (text.Length > 60) text = text.Substring(0, 60);
            return string.IsNullOrEmpty(text) ? "NO-SN" : text;
        }

        private static string EnsureUniquePath(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 2; i < 1000; i++)
            {
                string candidate = Path.Combine(dir, name + "_" + i + ext);
                if (!File.Exists(candidate)) return candidate;
            }
            return path;
        }
    }
}
