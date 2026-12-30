using System;
using System.Collections.Generic;
using System.Globalization;
using ThicknessStation.Core.Logging;

namespace ThicknessStation.Core.Data
{
    /// <summary>
    /// Product 表读写（需求 2.7）。记录只增、只删，改判单独走 <see cref="UpdateResult"/>
    /// 并由调用方写入原因与时间到日志；不开放直接改库。
    /// </summary>
    public sealed class RecordStore : IDisposable
    {
        public const string Channel = "数据库";

        private readonly object _sync = new object();
        private SqliteConnection _db;
        private string _path;

        public string Path
        {
            get { return _path; }
        }

        /// <summary>建库建表；已存在则直接使用（覆盖升级保留历史数据）。</summary>
        public void Open(string path)
        {
            lock (_sync)
            {
                if (_db != null) { _db.Dispose(); _db = null; }

                var db = new SqliteConnection();
                db.Open(path);
                db.Execute(
                    "CREATE TABLE IF NOT EXISTS Product (" +
                    "  Time TEXT NOT NULL," +
                    "  SN TEXT," +
                    "  Value1 REAL," +
                    "  Value2 REAL," +
                    "  Thickness REAL," +
                    "  Result TEXT," +
                    "  RunLogPath TEXT," +
                    "  ReportPath TEXT" +
                    ");");
                db.Execute("CREATE INDEX IF NOT EXISTS IX_Product_Time ON Product(Time);");
                db.Execute("CREATE INDEX IF NOT EXISTS IX_Product_SN ON Product(SN);");

                _db = db;
                _path = path;
                TraceBus.Info(Channel, "数据库已打开：" + path);
            }
        }

        public void EnsureOpen()
        {
            lock (_sync)
            {
                if (_db == null) throw new InvalidOperationException("数据库未打开（请检查程序目录下的 thickness.db）");
            }
        }

        /// <summary>写入一条记录，返回 rowid。两路读数、厚度、结论一起存，不允许只存结论。</summary>
        public long Insert(ProductRecord record)
        {
            if (record == null) throw new ArgumentNullException("record");

            lock (_sync)
            {
                EnsureOpenLocked();
                using (var stmt = _db.Prepare(
                    "INSERT INTO Product (Time, SN, Value1, Value2, Thickness, Result, RunLogPath, ReportPath) " +
                    "VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8);"))
                {
                    stmt.BindText(1, record.Time.ToString("yyyy-MM-dd HH:mm:ss"));
                    stmt.BindText(2, record.Sn ?? string.Empty);
                    stmt.BindDouble(3, record.Value1);
                    stmt.BindDouble(4, record.Value2);
                    stmt.BindDouble(5, record.Thickness);
                    stmt.BindText(6, record.Result ?? string.Empty);
                    stmt.BindText(7, record.RunLogPath ?? string.Empty);
                    stmt.BindText(8, record.ReportPath ?? string.Empty);
                    stmt.Step();
                }

                long id = _db.LastInsertRowId;
                record.RowId = id;
                return id;
            }
        }

        /// <summary>按 SN（包含匹配，空则不限）与时间范围（可空）查询，按时间倒序。</summary>
        public List<ProductRecord> Query(string snKeyword, DateTime? from, DateTime? to, int limit = 20000)
        {
            lock (_sync)
            {
                EnsureOpenLocked();
                var list = new List<ProductRecord>();

                var sql = new System.Text.StringBuilder(
                    "SELECT rowid, Time, SN, Value1, Value2, Thickness, Result, RunLogPath, ReportPath FROM Product WHERE 1=1");
                if (!string.IsNullOrWhiteSpace(snKeyword)) sql.Append(" AND SN LIKE ?1");
                if (from.HasValue) sql.Append(" AND Time >= ?2");
                if (to.HasValue) sql.Append(" AND Time <= ?3");
                sql.Append(" ORDER BY Time DESC, rowid DESC LIMIT ").Append(Math.Max(1, limit)).Append(';');

                using (var stmt = _db.Prepare(sql.ToString()))
                {
                    if (!string.IsNullOrWhiteSpace(snKeyword)) stmt.BindText(1, "%" + snKeyword.Trim() + "%");
                    if (from.HasValue) stmt.BindText(2, from.Value.ToString("yyyy-MM-dd HH:mm:ss"));
                    if (to.HasValue) stmt.BindText(3, to.Value.ToString("yyyy-MM-dd HH:mm:ss"));

                    while (stmt.Step())
                    {
                        list.Add(ReadRecord(stmt));
                    }
                }
                return list;
            }
        }

        /// <summary>
        /// 取某天已用的最大流水号：SN 形如“前缀 + yyyyMMdd-0001”，没有记录时返回 0。
        /// 序号从库里反推，不依赖内存计数，删记录或重启后也不会重号。
        /// </summary>
        public int GetMaxDailySequence(string prefix, DateTime day)
        {
            string head = (prefix ?? string.Empty) + day.ToString("yyyyMMdd") + "-";
            lock (_sync)
            {
                EnsureOpenLocked();
                int max = 0;
                using (var stmt = _db.Prepare("SELECT SN FROM Product WHERE SN LIKE ?1;"))
                {
                    stmt.BindText(1, head + "%");
                    while (stmt.Step())
                    {
                        string sn = stmt.GetText(0);
                        if (string.IsNullOrEmpty(sn) || !sn.StartsWith(head, StringComparison.Ordinal)) continue;
                        int seq;
                        if (int.TryParse(sn.Substring(head.Length), out seq) && seq > max) max = seq;
                    }
                }
                return max;
            }
        }

        public ProductRecord GetLast()
        {
            lock (_sync)
            {
                EnsureOpenLocked();
                using (var stmt = _db.Prepare(
                    "SELECT rowid, Time, SN, Value1, Value2, Thickness, Result, RunLogPath, ReportPath FROM Product ORDER BY rowid DESC LIMIT 1;"))
                {
                    if (stmt.Step()) return ReadRecord(stmt);
                }
                return null;
            }
        }

        private static ProductRecord ReadRecord(SqliteStatement stmt)
        {
            var record = new ProductRecord
            {
                RowId = stmt.GetInt64(0),
                Sn = stmt.GetText(2),
                Value1 = stmt.GetDouble(3),
                Value2 = stmt.GetDouble(4),
                Thickness = stmt.GetDouble(5),
                Result = stmt.GetText(6),
                RunLogPath = stmt.GetText(7),
                ReportPath = stmt.GetText(8)
            };

            DateTime time;
            if (DateTime.TryParseExact(stmt.GetText(1), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
            {
                record.Time = time;
            }
            else
            {
                record.Time = DateTime.Now;
            }
            return record;
        }

        public RecordStats GetStats()
        {
            lock (_sync)
            {
                EnsureOpenLocked();
                string today = DateTime.Now.ToString("yyyy-MM-dd") + "%";
                return new RecordStats
                {
                    Total = _db.QueryInt64("SELECT COUNT(1) FROM Product;"),
                    Today = _db.QueryInt64("SELECT COUNT(1) FROM Product WHERE Time LIKE '" + today + "';"),
                    Pass = _db.QueryInt64("SELECT COUNT(1) FROM Product WHERE Result = 'Pass';"),
                    Fail = _db.QueryInt64("SELECT COUNT(1) FROM Product WHERE Result <> 'Pass';")
                };
            }
        }

        public long CountAll()
        {
            lock (_sync)
            {
                EnsureOpenLocked();
                return _db.QueryInt64("SELECT COUNT(1) FROM Product;");
            }
        }

        /// <summary>勾选删除（按 rowid）。只删记录本身，不删报表与日志。</summary>
        public int DeleteByIds(IList<long> ids)
        {
            if (ids == null || ids.Count == 0) return 0;
            lock (_sync)
            {
                EnsureOpenLocked();
                int removed = 0;
                foreach (long id in ids)
                {
                    using (var stmt = _db.Prepare("DELETE FROM Product WHERE rowid = ?1;"))
                    {
                        stmt.BindInt64(1, id);
                        stmt.Step();
                    }
                    removed += _db.Changes;
                }
                return removed;
            }
        }

        /// <summary>按 SN 精确删除。</summary>
        public int DeleteBySn(string sn)
        {
            if (string.IsNullOrWhiteSpace(sn)) return 0;
            lock (_sync)
            {
                EnsureOpenLocked();
                using (var stmt = _db.Prepare("DELETE FROM Product WHERE SN = ?1;"))
                {
                    stmt.BindText(1, sn.Trim());
                    stmt.Step();
                }
                return _db.Changes;
            }
        }

        /// <summary>清空全表。</summary>
        public int DeleteAll()
        {
            lock (_sync)
            {
                EnsureOpenLocked();
                long before = _db.QueryInt64("SELECT COUNT(1) FROM Product;");
                _db.Execute("DELETE FROM Product;");
                return (int)before;
            }
        }

        /// <summary>
        /// 指定删除：按 SN（包含匹配）、时间范围、结果三个条件组合删除，留空即不限。
        /// 条件全部为空时拒绝执行，避免误清全表（清空请走 DeleteAll）。
        /// </summary>
        public int DeleteByCondition(string snKeyword, DateTime? from, DateTime? to, string result)
        {
            bool hasSn = !string.IsNullOrWhiteSpace(snKeyword);
            bool hasFrom = from.HasValue;
            bool hasTo = to.HasValue;
            bool hasResult = !string.IsNullOrWhiteSpace(result);
            if (!hasSn && !hasFrom && !hasTo && !hasResult)
                throw new InvalidOperationException("删除条件为空，请至少填写工件号、时间或结果之一");

            lock (_sync)
            {
                EnsureOpenLocked();
                var sql = new System.Text.StringBuilder("DELETE FROM Product WHERE 1=1");
                if (hasSn) sql.Append(" AND SN LIKE ?1");
                if (hasFrom) sql.Append(" AND Time >= ?2");
                if (hasTo) sql.Append(" AND Time <= ?3");
                if (hasResult) sql.Append(" AND Result = ?4");

                using (var stmt = _db.Prepare(sql.Append(';').ToString()))
                {
                    if (hasSn) stmt.BindText(1, "%" + snKeyword.Trim() + "%");
                    if (hasFrom) stmt.BindText(2, from.Value.ToString("yyyy-MM-dd HH:mm:ss"));
                    if (hasTo) stmt.BindText(3, to.Value.ToString("yyyy-MM-dd HH:mm:ss"));
                    if (hasResult) stmt.BindText(4, result.Trim());
                    stmt.Step();
                }
                return _db.Changes;
            }
        }

        /// <summary>执行任意语句（调试页用）：返回影响行数，失败抛异常。</summary>
        public int Execute(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) return 0;
            lock (_sync)
            {
                EnsureOpenLocked();
                _db.Execute(sql);
                return _db.Changes;
            }
        }

        /// <summary>改判：只改 Result 字段，时间与原因由调用方写日志（记录不允许直接修改其它字段）。</summary>
        public bool UpdateResult(long rowId, string newResult)
        {
            lock (_sync)
            {
                EnsureOpenLocked();
                using (var stmt = _db.Prepare("UPDATE Product SET Result = ?1 WHERE rowid = ?2;"))
                {
                    stmt.BindText(1, newResult);
                    stmt.BindInt64(2, rowId);
                    stmt.Step();
                }
                return _db.Changes > 0;
            }
        }

        /// <summary>调试页只读预览：最多返回 maxRows 行。</summary>
        public PreviewResult Preview(string sql, int maxRows)
        {
            var result = new PreviewResult();
            lock (_sync)
            {
                try
                {
                    EnsureOpenLocked();
                    using (var stmt = _db.Prepare(sql))
                    {
                        int columns = stmt.ColumnCount;
                        var names = new string[columns];
                        for (int i = 0; i < columns; i++) names[i] = stmt.ColumnName(i);
                        result.Columns = names;

                        int count = 0;
                        while (stmt.Step() && count < maxRows)
                        {
                            var row = new string[columns];
                            for (int i = 0; i < columns; i++) row[i] = stmt.GetValueText(i);
                            result.Rows.Add(row);
                            count++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    result.Error = ex.Message;
                }
            }
            return result;
        }

        private void EnsureOpenLocked()
        {
            if (_db == null) throw new InvalidOperationException("数据库未打开");
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_db != null)
                {
                    try { _db.Dispose(); } catch { }
                    _db = null;
                }
            }
        }
    }
}
