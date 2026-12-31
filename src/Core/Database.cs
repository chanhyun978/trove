using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Trove
{
    public sealed class DatabaseException : Exception
    {
        public DatabaseException(string message) : base(message) { }
    }

    /// <summary>winsqlite3 연결 하나. 모든 호출은 내부 잠금으로 직렬화된다.</summary>
    public sealed class Database : IDisposable
    {
        readonly object gate = new object();
        IntPtr db;

        public Database(string path)
        {
            int code = Native.sqlite3_open_v2(Utf8(path), out db, Native.OpenReadWrite | Native.OpenCreate, IntPtr.Zero);
            if (code != Native.Ok)
            {
                string message = db == IntPtr.Zero ? "code " + code : LastError();
                Dispose();
                throw new DatabaseException("SQLite: " + path + ": " + message);
            }
            Native.sqlite3_busy_timeout(db, 3000);
            // 지운 항목에는 비밀번호가 있을 수 있으므로 파일에 남기지 않는다.
            Run("PRAGMA secure_delete=ON");
            Query("PRAGMA journal_mode=WAL", r => { });
            Run("PRAGMA synchronous=NORMAL");
            Run("PRAGMA foreign_keys=ON");
            Run("CREATE TABLE IF NOT EXISTS clips(id INTEGER PRIMARY KEY, key TEXT NOT NULL UNIQUE, kind INTEGER NOT NULL, text TEXT NOT NULL, used INTEGER NOT NULL)");
            Run("CREATE TABLE IF NOT EXISTS clip_formats(clip_id INTEGER NOT NULL REFERENCES clips(id) ON DELETE CASCADE, name TEXT NOT NULL, data BLOB NOT NULL, PRIMARY KEY(clip_id, name))");
            Run("CREATE TABLE IF NOT EXISTS folders(path TEXT PRIMARY KEY, rank REAL NOT NULL, visited INTEGER NOT NULL)");
        }

        public void Run(string sql, params object[] args)
        {
            Query(sql, r => { }, args);
        }

        public void Query(string sql, Action<Record> each, params object[] args)
        {
            lock (gate)
            {
                if (db == IntPtr.Zero) throw new ObjectDisposedException("Database");
                IntPtr statement;
                byte[] text = Utf8(sql);
                Check(Native.sqlite3_prepare_v2(db, text, text.Length, out statement, IntPtr.Zero));
                try
                {
                    for (int i = 0; i < args.Length; i++) Bind(statement, i + 1, args[i]);
                    var record = new Record(statement);
                    int code;
                    while ((code = Native.sqlite3_step(statement)) == Native.Row) each(record);
                    if (code != Native.Done) throw new DatabaseException("SQLite: " + LastError());
                }
                finally
                {
                    Native.sqlite3_finalize(statement);
                }
            }
        }

        public void InTransaction(Action body)
        {
            lock (gate)
            {
                Run("BEGIN IMMEDIATE");
                try
                {
                    body();
                    Run("COMMIT");
                }
                catch
                {
                    Native.sqlite3_exec(db, Utf8("ROLLBACK"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    throw;
                }
            }
        }

        public long LastInsertId()
        {
            lock (gate) return Native.sqlite3_last_insert_rowid(db);
        }

        void Bind(IntPtr statement, int index, object value)
        {
            var text = value as string;
            var blob = value as byte[];
            if (text != null) Check(Native.sqlite3_bind_text16(statement, index, text, text.Length * 2, Native.Transient));
            else if (blob != null) Check(blob.Length == 0
                ? Native.sqlite3_bind_zeroblob(statement, index, 0)
                : Native.sqlite3_bind_blob(statement, index, blob, blob.Length, Native.Transient));
            else if (value is double) Check(Native.sqlite3_bind_double(statement, index, (double)value));
            else Check(Native.sqlite3_bind_int64(statement, index, Convert.ToInt64(value)));
        }

        void Check(int code)
        {
            if (code != Native.Ok) throw new DatabaseException("SQLite: " + LastError());
        }

        string LastError()
        {
            return Marshal.PtrToStringUni(Native.sqlite3_errmsg16(db));
        }

        static byte[] Utf8(string text)
        {
            return Encoding.UTF8.GetBytes(text + "\0");
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (db != IntPtr.Zero) Native.sqlite3_close_v2(db);
                db = IntPtr.Zero;
            }
        }

        public sealed class Record
        {
            readonly IntPtr statement;
            internal Record(IntPtr statement) { this.statement = statement; }

            public long Int(int column) { return Native.sqlite3_column_int64(statement, column); }
            public double Real(int column) { return Native.sqlite3_column_double(statement, column); }

            public string Text(int column)
            {
                IntPtr p = Native.sqlite3_column_text16(statement, column);
                return p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(p, Native.sqlite3_column_bytes16(statement, column) / 2);
            }

            public byte[] Blob(int column)
            {
                IntPtr p = Native.sqlite3_column_blob(statement, column);
                var data = new byte[Native.sqlite3_column_bytes(statement, column)];
                if (data.Length > 0) Marshal.Copy(p, data, 0, data.Length);
                return data;
            }
        }

        static class Native
        {
            public const int Ok = 0, Row = 100, Done = 101;
            public const int OpenReadWrite = 2, OpenCreate = 4;
            public static readonly IntPtr Transient = new IntPtr(-1);
            const string Dll = "winsqlite3";

            [DllImport(Dll)] public static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
            [DllImport(Dll)] public static extern int sqlite3_close_v2(IntPtr db);
            [DllImport(Dll)] public static extern int sqlite3_busy_timeout(IntPtr db, int ms);
            [DllImport(Dll)] public static extern IntPtr sqlite3_errmsg16(IntPtr db);
            [DllImport(Dll)] public static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, IntPtr error);
            [DllImport(Dll)] public static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr statement, IntPtr tail);
            [DllImport(Dll)] public static extern int sqlite3_step(IntPtr statement);
            [DllImport(Dll)] public static extern int sqlite3_finalize(IntPtr statement);
            [DllImport(Dll)] public static extern long sqlite3_last_insert_rowid(IntPtr db);
            [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern int sqlite3_bind_text16(IntPtr statement, int index, string value, int bytes, IntPtr destructor);
            [DllImport(Dll)] public static extern int sqlite3_bind_blob(IntPtr statement, int index, byte[] value, int bytes, IntPtr destructor);
            [DllImport(Dll)] public static extern int sqlite3_bind_zeroblob(IntPtr statement, int index, int bytes);
            [DllImport(Dll)] public static extern int sqlite3_bind_int64(IntPtr statement, int index, long value);
            [DllImport(Dll)] public static extern int sqlite3_bind_double(IntPtr statement, int index, double value);
            [DllImport(Dll)] public static extern long sqlite3_column_int64(IntPtr statement, int column);
            [DllImport(Dll)] public static extern double sqlite3_column_double(IntPtr statement, int column);
            [DllImport(Dll)] public static extern IntPtr sqlite3_column_text16(IntPtr statement, int column);
            [DllImport(Dll)] public static extern IntPtr sqlite3_column_blob(IntPtr statement, int column);
            [DllImport(Dll)] public static extern int sqlite3_column_bytes(IntPtr statement, int column);
            [DllImport(Dll)] public static extern int sqlite3_column_bytes16(IntPtr statement, int column);
        }
    }
}
