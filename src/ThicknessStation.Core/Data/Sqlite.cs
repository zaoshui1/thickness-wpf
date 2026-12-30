using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace ThicknessStation.Core.Data
{
    /// <summary>
    /// Windows 自带的 winsqlite3.dll（Windows 10/11 系统组件）最小封装，
    /// 不额外引入第三方 DLL，部署时拷目录即可运行。
    /// 只用 UTF-8 接口，字符串读写按 UTF-8 处理。
    /// </summary>
    internal static class NativeSqlite
    {
        private const string Dll = "winsqlite3.dll";

        // 注意：winsqlite3.dll 是 Windows 自带的 SQLite 构建，导出函数一律 __stdcall
        // （与 sqlite.org 官方 dll 的 __cdecl 不同）。32 位进程若写成 Cdecl，
        // 每次调用都会让栈指针偏移，VS 里会弹 PInvokeStackImbalance，
        // 运行久了还可能随机卡死/崩溃。所有导出统一用 StdCall。

        public const int SQLITE_OK = 0;
        public const int SQLITE_ROW = 100;
        public const int SQLITE_DONE = 101;

        public const int SQLITE_INTEGER = 1;
        public const int SQLITE_FLOAT = 2;
        public const int SQLITE_TEXT = 3;
        public const int SQLITE_NULL = 5;

        public static readonly IntPtr SQLITE_TRANSIENT = new IntPtr(-1);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_open(byte[] filename, out IntPtr db);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_close(IntPtr db);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, out IntPtr errmsg);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern IntPtr sqlite3_errmsg(IntPtr db);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int numBytes, out IntPtr stmt, IntPtr tail);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_step(IntPtr stmt);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_finalize(IntPtr stmt);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_reset(IntPtr stmt);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_column_count(IntPtr stmt);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_column_type(IntPtr stmt, int index);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern long sqlite3_column_int64(IntPtr stmt, int index);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern double sqlite3_column_double(IntPtr stmt, int index);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern IntPtr sqlite3_column_text(IntPtr stmt, int index);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_column_bytes(IntPtr stmt, int index);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern IntPtr sqlite3_column_name(IntPtr stmt, int index);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_bind_text(IntPtr stmt, int index, byte[] text, int numBytes, IntPtr destructor);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_bind_double(IntPtr stmt, int index, double value);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_bind_null(IntPtr stmt, int index);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int sqlite3_changes(IntPtr db);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern long sqlite3_last_insert_rowid(IntPtr db);

        public static byte[] Utf8Z(string text)
        {
            byte[] body = Encoding.UTF8.GetBytes(text ?? string.Empty);
            var buffer = new byte[body.Length + 1];
            Buffer.BlockCopy(body, 0, buffer, 0, body.Length);
            return buffer;
        }

        public static string ReadText(IntPtr stmt, int index)
        {
            IntPtr ptr = sqlite3_column_text(stmt, index);
            int length = sqlite3_column_bytes(stmt, index);
            if (ptr == IntPtr.Zero || length <= 0) return string.Empty;
            var buffer = new byte[length];
            Marshal.Copy(ptr, buffer, 0, length);
            return Encoding.UTF8.GetString(buffer);
        }

        public static string ReadError(IntPtr db)
        {
            try
            {
                IntPtr ptr = sqlite3_errmsg(db);
                return ptr == IntPtr.Zero ? "未知错误" : Marshal.PtrToStringAnsi(ptr);
            }
            catch
            {
                return "未知错误";
            }
        }
    }

    /// <summary>SQLite 连接封装：单连接 + lock，够检测工位用。</summary>
    public sealed class SqliteConnection : IDisposable
    {
        private readonly object _sync = new object();
        private IntPtr _db;

        public string Path { get; private set; }

        public bool IsOpen
        {
            get { lock (_sync) return _db != IntPtr.Zero; }
        }

        public void Open(string path)
        {
            lock (_sync)
            {
                CloseLocked();
                Path = path;

                var dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);

                IntPtr db;
                int rc = NativeSqlite.sqlite3_open(NativeSqlite.Utf8Z(path), out db);
                if (rc != NativeSqlite.SQLITE_OK)
                {
                    string message = NativeSqlite.ReadError(db);
                    NativeSqlite.sqlite3_close(db);
                    throw new InvalidOperationException("打开数据库失败：" + message);
                }

                _db = db;
                NativeSqlite.sqlite3_busy_timeout(_db, 3000);
                ExecuteLocked("PRAGMA journal_mode=WAL;");
                ExecuteLocked("PRAGMA synchronous=FULL;");
            }
        }

        /// <summary>执行不返回结果集的语句（建表、删除等）。</summary>
        public void Execute(string sql)
        {
            lock (_sync)
            {
                EnsureOpen();
                ExecuteLocked(sql);
            }
        }

        private void ExecuteLocked(string sql)
        {
            IntPtr errmsg;
            int rc = NativeSqlite.sqlite3_exec(_db, NativeSqlite.Utf8Z(sql), IntPtr.Zero, IntPtr.Zero, out errmsg);
            if (rc != NativeSqlite.SQLITE_OK)
            {
                string message = errmsg == IntPtr.Zero ? NativeSqlite.ReadError(_db) : Marshal.PtrToStringAnsi(errmsg);
                throw new InvalidOperationException("SQL 执行失败：" + message + "（" + sql + "）");
            }
        }

        public SqliteStatement Prepare(string sql)
        {
            lock (_sync)
            {
                EnsureOpen();
                IntPtr stmt;
                int rc = NativeSqlite.sqlite3_prepare_v2(_db, NativeSqlite.Utf8Z(sql), -1, out stmt, IntPtr.Zero);
                if (rc != NativeSqlite.SQLITE_OK)
                {
                    throw new InvalidOperationException("SQL 解析失败：" + NativeSqlite.ReadError(_db) + "（" + sql + "）");
                }
                return new SqliteStatement(this, stmt);
            }
        }

        public int Changes
        {
            get { lock (_sync) return _db == IntPtr.Zero ? 0 : NativeSqlite.sqlite3_changes(_db); }
        }

        public long LastInsertRowId
        {
            get { lock (_sync) return _db == IntPtr.Zero ? 0 : NativeSqlite.sqlite3_last_insert_rowid(_db); }
        }

        /// <summary>查询单个整数（count 之类）。</summary>
        public long QueryInt64(string sql)
        {
            using (var stmt = Prepare(sql))
            {
                if (stmt.Step()) return stmt.GetInt64(0);
            }
            return 0;
        }

        private void EnsureOpen()
        {
            if (_db == IntPtr.Zero) throw new InvalidOperationException("数据库未打开");
        }

        private void CloseLocked()
        {
            if (_db == IntPtr.Zero) return;
            try { NativeSqlite.sqlite3_close(_db); } catch { }
            _db = IntPtr.Zero;
        }

        public void Dispose()
        {
            lock (_sync) CloseLocked();
        }
    }

    /// <summary>预编译语句：列名/类型/取值 + 参数绑定。</summary>
    public sealed class SqliteStatement : IDisposable
    {
        private readonly SqliteConnection _owner;
        private IntPtr _stmt;

        internal SqliteStatement(SqliteConnection owner, IntPtr stmt)
        {
            _owner = owner;
            _stmt = stmt;
        }

        public void BindText(int index, string value)
        {
            NativeSqlite.sqlite3_bind_text(_stmt, index, NativeSqlite.Utf8Z(value), -1, NativeSqlite.SQLITE_TRANSIENT);
        }

        public void BindDouble(int index, double value)
        {
            NativeSqlite.sqlite3_bind_double(_stmt, index, value);
        }

        public void BindInt64(int index, long value)
        {
            NativeSqlite.sqlite3_bind_int64(_stmt, index, value);
        }

        public void BindNull(int index)
        {
            NativeSqlite.sqlite3_bind_null(_stmt, index);
        }

        /// <summary>前进一行；返回 true = 有数据，false = 结束。</summary>
        public bool Step()
        {
            int rc = NativeSqlite.sqlite3_step(_stmt);
            if (rc == NativeSqlite.SQLITE_ROW) return true;
            if (rc == NativeSqlite.SQLITE_DONE) return false;
            throw new InvalidOperationException("SQL 执行失败（step=" + rc + "）");
        }

        public int ColumnCount
        {
            get { return NativeSqlite.sqlite3_column_count(_stmt); }
        }

        public string ColumnName(int index)
        {
            IntPtr ptr = NativeSqlite.sqlite3_column_name(_stmt, index);
            return ptr == IntPtr.Zero ? string.Empty : Marshal.PtrToStringAnsi(ptr);
        }

        public int ColumnType(int index)
        {
            return NativeSqlite.sqlite3_column_type(_stmt, index);
        }

        public string GetText(int index)
        {
            return NativeSqlite.ReadText(_stmt, index);
        }

        public double GetDouble(int index)
        {
            return NativeSqlite.sqlite3_column_double(_stmt, index);
        }

        public long GetInt64(int index)
        {
            return NativeSqlite.sqlite3_column_int64(_stmt, index);
        }

        public string GetValueText(int index)
        {
            switch (ColumnType(index))
            {
                case NativeSqlite.SQLITE_NULL: return string.Empty;
                case NativeSqlite.SQLITE_INTEGER: return GetInt64(index).ToString();
                case NativeSqlite.SQLITE_FLOAT: return GetDouble(index).ToString("0.######");
                default: return GetText(index);
            }
        }

        public void Reset()
        {
            NativeSqlite.sqlite3_reset(_stmt);
        }

        public void Dispose()
        {
            if (_stmt == IntPtr.Zero) return;
            try { NativeSqlite.sqlite3_finalize(_stmt); } catch { }
            _stmt = IntPtr.Zero;
        }
    }
}
