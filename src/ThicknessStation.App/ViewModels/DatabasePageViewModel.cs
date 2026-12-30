using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using ThicknessStation.App.Controls;
using ThicknessStation.Core.Data;
using ThicknessStation.Core.Logging;
using ThicknessStation.Core.Report;

namespace ThicknessStation.App.ViewModels
{
    /// <summary>
    /// 数据库页（需求 2.7）：按 SN 与时间范围组合查询、导出 Excel、
    /// 勾选删除 / 按 SN 删除 / 清空全表，以及带原因的改判。每次删除与改判都写日志。
    /// </summary>
    public sealed class DatabasePageViewModel : Observable
    {
        private readonly MainViewModel _owner;
        private List<ProductRecord> _lastQuery = new List<ProductRecord>();

        public DatabasePageViewModel(MainViewModel owner)
        {
            _owner = owner;
            Refresh(true);
        }

        public ObservableCollection<ProductRecord> Records { get; } = new ObservableCollection<ProductRecord>();

        private string _snFilter = string.Empty;
        public string SnFilter { get { return _snFilter; } set { Set(ref _snFilter, value); } }

        private string _fromText = string.Empty;
        public string FromText { get { return _fromText; } set { Set(ref _fromText, value); } }

        private string _toText = string.Empty;
        public string ToText { get { return _toText; } set { Set(ref _toText, value); } }

        /// <summary>结果筛选（全部 / Pass / Fail）。</summary>
        public string[] ResultOptions { get { return new[] { "全部", "Pass", "Fail" }; } }

        private string _resultFilter = "全部";
        public string ResultFilter { get { return _resultFilter; } set { Set(ref _resultFilter, value); } }

        private string _statusText = "就绪";
        public string StatusText { get { return _statusText; } private set { Set(ref _statusText, value); } }

        private string _summaryText = "共 0 条";
        public string SummaryText { get { return _summaryText; } private set { Set(ref _summaryText, value); } }

        // ===================== 查询 =====================

        /// <summary>按当前条件查询；返回是否成功（时间格式错误时给提示）。</summary>
        public bool Query()
        {
            DateTime? from, to;
            if (!TryParseTime(FromText, out from, false))
            {
                StatusText = "起始时间格式不正确，示例：2026-12-27 或 2026-12-27 08:30:00";
                return false;
            }
            if (!TryParseTime(ToText, out to, true))
            {
                StatusText = "结束时间格式不正确，示例：2026-12-27 或 2026-12-27 18:30:00";
                return false;
            }

            try
            {
                _lastQuery = _owner.Store.Query(SnFilter, from, to);
                if (!string.IsNullOrEmpty(ResultFilter) && ResultFilter != "全部")
                {
                    bool wantPass = ResultFilter == "Pass";
                    _lastQuery = _lastQuery.FindAll(r => r.Pass == wantPass);
                }
                Records.Clear();
                foreach (var record in _lastQuery) Records.Add(record);

                SummaryText = string.Format("共 {0} 条（Pass {1} / Fail {2}）",
                    _lastQuery.Count,
                    _lastQuery.FindAll(r => r.Pass).Count,
                    _lastQuery.FindAll(r => !r.Pass).Count);
                StatusText = "查询完成：" + SummaryText;
                TraceBus.Info("数据库", "查询记录：" + DescribeCondition(SnFilter, from, to) + "，结果 " + _lastQuery.Count + " 条");
                return true;
            }
            catch (Exception ex)
            {
                StatusText = "查询失败：" + ex.Message;
                TraceBus.Error("数据库", "查询失败：" + ex.Message);
                return false;
            }
        }

        public void Refresh(bool queryAll)
        {
            if (queryAll)
            {
                SnFilter = string.Empty;
                FromText = string.Empty;
                ToText = string.Empty;
                ResultFilter = "全部";
            }
            Query();
        }

        // ===================== 导出 =====================

        public void ExportQuery()
        {
            if (_lastQuery.Count == 0)
            {
                StatusText = "当前没有可导出的记录";
                return;
            }

            DateTime? from, to;
            TryParseTime(FromText, out from, false);
            TryParseTime(ToText, out to, true);

            try
            {
                string path = ReportService.WriteBatch(_owner.Config, _lastQuery, from, to);
                StatusText = "已导出：" + path;
                TraceBus.Info("数据库", "导出批次报表：" + path);
                MessageBox.Show("已导出：" + path, "导出 Excel", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                StatusText = "导出失败：" + ex.Message;
                TraceBus.Error("数据库", "导出批次报表失败：" + ex.Message);
            }
        }

        // ===================== 插入 =====================

        /// <summary>手工插入一条记录：弹表单填写时间/工件号/两路读数/结果，厚度与结论可自动算。</summary>
        public void Insert()
        {
            var window = Application.Current == null ? null : Application.Current.MainWindow;
            var dialog = new InsertRecordDialog(_owner);
            if (window != null) dialog.Owner = window;
            if (dialog.ShowDialog() != true || dialog.Record == null) return;

            var record = dialog.Record;
            try
            {
                _owner.Store.Insert(record);
                TraceBus.Info("数据库", string.Format(
                    "插入记录：rowid {0}，SN {1}，时间 {2}，读数 {3} / {4} mm，厚度 {5} mm，结果 {6}，操作时间 {7}",
                    record.RowId, record.Sn, record.Time.ToString("yyyy-MM-dd HH:mm:ss"),
                    record.Value1.ToString("0.0000"), record.Value2.ToString("0.0000"),
                    record.Thickness.ToString("0.0000"), record.Result,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
                AfterChange("已插入记录：" + record.Sn);
            }
            catch (Exception ex)
            {
                StatusText = "插入失败：" + ex.Message;
                TraceBus.Error("数据库", "插入记录失败：" + ex.Message);
            }
        }

        // ===================== 删除 =====================

        /// <summary>指定删除：按当前查询条件（工件号 / 时间范围 / 结果）删除，条件全空时拒绝执行。</summary>
        public void DeleteByCondition()
        {
            DateTime? from, to;
            if (!TryParseTime(FromText, out from, false))
            {
                StatusText = "起始时间格式不正确，示例：2026-12-27 或 2026-12-27 08:30:00";
                return;
            }
            if (!TryParseTime(ToText, out to, true))
            {
                StatusText = "结束时间格式不正确，示例：2026-12-27 或 2026-12-27 18:30:00";
                return;
            }

            bool hasSn = !string.IsNullOrWhiteSpace(SnFilter);
            bool hasResult = !string.IsNullOrEmpty(ResultFilter) && ResultFilter != "全部";
            if (!hasSn && !from.HasValue && !to.HasValue && !hasResult)
            {
                StatusText = "请先填写至少一个删除条件（工件号 / 时间 / 结果）；要清空全表请用“清空全表”";
                return;
            }

            string condition = DescribeCondition(SnFilter, from, to) +
                (hasResult ? "，结果 " + ResultFilter : string.Empty);
            var window = Application.Current == null ? null : Application.Current.MainWindow;
            if (!Dialogs.Confirm(window, "按条件删除", string.Format("将删除满足条件的记录（{0}），报表与日志保留。是否继续？", condition))) return;

            try
            {
                int removed = _owner.Store.DeleteByCondition(hasSn ? SnFilter : null, from, to, hasResult ? ResultFilter : null);
                TraceBus.Info("数据库", string.Format("删除记录：按条件 {0}，删除 {1} 条，时间 {2}",
                    condition, removed, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
                AfterChange("已按条件删除 " + removed + " 条");
            }
            catch (Exception ex)
            {
                StatusText = "删除失败：" + ex.Message;
                TraceBus.Error("数据库", "按条件删除失败：" + ex.Message);
            }
        }

        public void DeleteSelected(IList selected)
        {
            var ids = new List<long>();
            if (selected != null)
            {
                foreach (var item in selected)
                {
                    var record = item as ProductRecord;
                    if (record != null) ids.Add(record.RowId);
                }
            }

            if (ids.Count == 0)
            {
                StatusText = "请先在列表里勾选要删除的记录";
                return;
            }

            var window = Application.Current == null ? null : Application.Current.MainWindow;
            if (!Dialogs.Confirm(window, "删除记录", string.Format("将删除勾选的 {0} 条记录（报表与日志保留）。是否继续？", ids.Count))) return;

            try
            {
                int removed = _owner.Store.DeleteByIds(ids);
                TraceBus.Info("数据库", string.Format("删除记录：勾选删除，条件 rowid {0} 项，实际删除 {1} 条，时间 {2}",
                    ids.Count, removed, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
                AfterChange("已删除 " + removed + " 条记录");
            }
            catch (Exception ex)
            {
                StatusText = "删除失败：" + ex.Message;
                TraceBus.Error("数据库", "勾选删除失败：" + ex.Message);
            }
        }

        public void DeleteBySn()
        {
            if (string.IsNullOrWhiteSpace(SnFilter))
            {
                StatusText = "请先在“工件号”里填写要删除的 SN";
                return;
            }

            string sn = SnFilter.Trim();
            var window = Application.Current == null ? null : Application.Current.MainWindow;
            if (!Dialogs.Confirm(window, "按 SN 删除", string.Format("将删除工件号 {0} 的全部记录（报表与日志保留）。是否继续？", sn))) return;

            try
            {
                int removed = _owner.Store.DeleteBySn(sn);
                TraceBus.Info("数据库", string.Format("删除记录：按 SN {0}，删除 {1} 条，时间 {2}", sn, removed, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
                AfterChange("已按 SN 删除 " + removed + " 条");
            }
            catch (Exception ex)
            {
                StatusText = "删除失败：" + ex.Message;
                TraceBus.Error("数据库", "按 SN 删除失败：" + ex.Message);
            }
        }

        public void DeleteAll()
        {
            var window = Application.Current == null ? null : Application.Current.MainWindow;
            if (!Dialogs.Confirm(window, "清空全表", "将清空 Product 表全部记录（报表与日志保留，不可撤销）。是否继续？")) return;

            try
            {
                int removed = _owner.Store.DeleteAll();
                TraceBus.Info("数据库", string.Format("删除记录：清空全表，删除 {0} 条，时间 {1}", removed, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
                AfterChange("已清空全表，共删除 " + removed + " 条");
            }
            catch (Exception ex)
            {
                StatusText = "清空失败：" + ex.Message;
                TraceBus.Error("数据库", "清空全表失败：" + ex.Message);
            }
        }

        private void AfterChange(string message)
        {
            StatusText = message;
            Query();
            _owner.Data.RefreshStats();
        }

        // ===================== 改判 =====================

        /// <summary>改判勾选记录为 Pass / Fail，必须填写原因；时间、旧值、新值、原因写入日志。</summary>
        public void Rejudge(IList selected, bool pass)
        {
            var records = new List<ProductRecord>();
            if (selected != null)
            {
                foreach (var item in selected)
                {
                    var record = item as ProductRecord;
                    if (record != null) records.Add(record);
                }
            }

            if (records.Count == 0)
            {
                StatusText = "请先在列表里勾选要改判的记录";
                return;
            }

            var window = Application.Current == null ? null : Application.Current.MainWindow;
            string reason;
            if (!Dialogs.Prompt(window, "改判记录",
                string.Format("将 {0} 条记录改判为 {1}。记录保存后不可直接修改，改判会连原因一起写入日志。", records.Count, pass ? "Pass" : "Fail"),
                "改判原因（必填）", out reason)) return;

            if (string.IsNullOrWhiteSpace(reason))
            {
                StatusText = "改判原因不能为空，本次未修改";
                return;
            }

            int changed = 0;
            foreach (var record in records)
            {
                string old = record.Result;
                string target = pass ? "Pass" : "Fail";
                if (string.Equals(old, target, StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    if (_owner.Store.UpdateResult(record.RowId, target))
                    {
                        changed++;
                        TraceBus.Info("数据库", string.Format(
                            "改判：rowid {0}，SN {1}，{2} → {3}，原因：{4}，时间 {5}",
                            record.RowId, record.Sn, old, target, reason.Trim(), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
                    }
                }
                catch (Exception ex)
                {
                    TraceBus.Error("数据库", "改判失败（rowid " + record.RowId + "）：" + ex.Message);
                }
            }

            AfterChange("已改判 " + changed + " 条记录");
        }

        // ===================== 工具 =====================

        private static string DescribeCondition(string sn, DateTime? from, DateTime? to)
        {
            return string.Format("SN {0}，时间 {1} ~ {2}",
                string.IsNullOrWhiteSpace(sn) ? "(不限)" : sn,
                from.HasValue ? from.Value.ToString("yyyy-MM-dd HH:mm:ss") : "(不限)",
                to.HasValue ? to.Value.ToString("yyyy-MM-dd HH:mm:ss") : "(不限)");
        }

        /// <summary>时间文本：空 = 不限；支持 yyyy-MM-dd 与 yyyy-MM-dd HH:mm:ss。</summary>
        public static bool TryParseTime(string text, out DateTime? value, bool endOfDay)
        {
            value = null;
            if (string.IsNullOrWhiteSpace(text)) return true;

            string trimmed = text.Trim();
            DateTime parsed;
            if (DateTime.TryParseExact(trimmed, new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
            {
                if (trimmed.Length <= 10 && endOfDay) parsed = parsed.Date.AddDays(1).AddSeconds(-1);
                value = parsed;
                return true;
            }
            return false;
        }
    }
}
