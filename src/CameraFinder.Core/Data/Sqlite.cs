using System.Runtime.InteropServices;
using System.Text;

namespace CameraFinder.Core.Data;

/// <summary>
/// A minimal SQLite binding with no packages to ship: Windows 10/11 include SQLite as winsqlite3.dll, Linux has
/// libsqlite3. Only what the inventory needs: open, execute with parameters, read rows. Thread-safe (one lock per database).
/// </summary>
public sealed unsafe class SqliteDb : IDisposable
{
    private IntPtr _db;
    private readonly object _lock = new();

    private SqliteDb(IntPtr db) => _db = db;

    public static SqliteDb Open(string path)
    {
        Api.Load();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        IntPtr db;
        fixed (byte* p = Utf8(path))
        {
            int rc = Api.open_v2(p, &db, 0x2 | 0x4 | 0x10000 /* READWRITE | CREATE | FULLMUTEX */, IntPtr.Zero);
            if (rc != 0)
            {
                string msg = db != IntPtr.Zero ? Api.Error(db) : $"error {rc}";
                if (db != IntPtr.Zero) Api.close_v2(db);
                throw new SqliteException($"Could not open {path}: {msg}");
            }
        }
        Api.busy_timeout(db, 5000);
        var conn = new SqliteDb(db);
        conn.Execute("PRAGMA foreign_keys = ON");
        conn.Execute("PRAGMA journal_mode = WAL");
        return conn;
    }

    /// <summary>Runs one statement; returns the number of rows changed.</summary>
    public int Execute(string sql, params object?[] args)
    {
        lock (_lock)
        {
            Run(sql, args, null);
            return Api.changes(_db);
        }
    }

    public long LastInsertId { get { lock (_lock) return Api.last_insert_rowid(_db); } }

    /// <summary>Runs a query; each row is column name → string, long, double or null.</summary>
    public List<Dictionary<string, object?>> Query(string sql, params object?[] args)
    {
        var rows = new List<Dictionary<string, object?>>();
        lock (_lock) Run(sql, args, rows);
        return rows;
    }

    public object? Scalar(string sql, params object?[] args) => Query(sql, args).FirstOrDefault()?.Values.FirstOrDefault();

    /// <summary>Runs <paramref name="work"/> in one transaction (all or nothing).</summary>
    public void InTransaction(Action work)
    {
        lock (_lock)
        {
            Run("BEGIN IMMEDIATE", Array.Empty<object?>(), null);
            try { work(); Run("COMMIT", Array.Empty<object?>(), null); }
            catch { try { Run("ROLLBACK", Array.Empty<object?>(), null); } catch { } throw; }
        }
    }

    private void Run(string sql, object?[] args, List<Dictionary<string, object?>>? rows)
    {
        if (_db == IntPtr.Zero) throw new ObjectDisposedException(nameof(SqliteDb));
        IntPtr stmt;
        fixed (byte* s = Utf8(sql))
        {
            if (Api.prepare_v2(_db, s, -1, &stmt, null) != 0) throw new SqliteException(Api.Error(_db) + " in: " + sql);
        }
        try
        {
            for (int i = 0; i < args.Length; i++) Bind(stmt, i + 1, args[i]);
            while (true)
            {
                int rc = Api.step(stmt);
                if (rc == 101) break; // DONE
                if (rc != 100) throw new SqliteException(Api.Error(_db));
                if (rows == null) continue;
                int n = Api.column_count(stmt);
                var row = new Dictionary<string, object?>(n, StringComparer.OrdinalIgnoreCase);
                for (int c = 0; c < n; c++)
                {
                    string name = Marshal.PtrToStringUTF8((IntPtr)Api.column_name(stmt, c)) ?? $"c{c}";
                    row[name] = Api.column_type(stmt, c) switch
                    {
                        1 => Api.column_int64(stmt, c),
                        2 => Api.column_double(stmt, c),
                        5 => null,
                        _ => Marshal.PtrToStringUTF8((IntPtr)Api.column_text(stmt, c), Api.column_bytes(stmt, c)),
                    };
                }
                rows.Add(row);
            }
        }
        finally { Api.finalize(stmt); }
    }

    private static void Bind(IntPtr stmt, int index, object? value)
    {
        int rc;
        switch (value)
        {
            case null: rc = Api.bind_null(stmt, index); break;
            case bool b: rc = Api.bind_int64(stmt, index, b ? 1 : 0); break;
            case int i: rc = Api.bind_int64(stmt, index, i); break;
            case long l: rc = Api.bind_int64(stmt, index, l); break;
            case double d: rc = Api.bind_double(stmt, index, d); break;
            case DateTime dt: Bind(stmt, index, dt.ToUniversalTime().ToString("O")); return;
            default:
                var bytes = Encoding.UTF8.GetBytes(value.ToString() ?? "");
                fixed (byte* p = bytes) rc = Api.bind_text(stmt, index, p, bytes.Length, new IntPtr(-1) /* SQLITE_TRANSIENT: copied */);
                break;
        }
        if (rc != 0) throw new SqliteException($"bind failed ({rc})");
    }

    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s + "\0");

    public void Dispose()
    {
        lock (_lock)
        {
            if (_db != IntPtr.Zero) { Api.close_v2(_db); _db = IntPtr.Zero; }
        }
    }

    /// <summary>The SQLite entry points, looked up once from the system library.</summary>
    private static class Api
    {
        private static bool _loaded;
        private static readonly object Gate = new();

        public static delegate* unmanaged<byte*, IntPtr*, int, IntPtr, int> open_v2;
        public static delegate* unmanaged<IntPtr, int> close_v2;
        public static delegate* unmanaged<IntPtr, byte*> errmsg;
        public static delegate* unmanaged<IntPtr, int, int> busy_timeout;
        public static delegate* unmanaged<IntPtr, byte*, int, IntPtr*, byte**, int> prepare_v2;
        public static delegate* unmanaged<IntPtr, int, byte*, int, IntPtr, int> bind_text;
        public static delegate* unmanaged<IntPtr, int, long, int> bind_int64;
        public static delegate* unmanaged<IntPtr, int, double, int> bind_double;
        public static delegate* unmanaged<IntPtr, int, int> bind_null;
        public static delegate* unmanaged<IntPtr, int> step;
        public static delegate* unmanaged<IntPtr, int> finalize;
        public static delegate* unmanaged<IntPtr, int> column_count;
        public static delegate* unmanaged<IntPtr, int, int> column_type;
        public static delegate* unmanaged<IntPtr, int, byte*> column_name;
        public static delegate* unmanaged<IntPtr, int, byte*> column_text;
        public static delegate* unmanaged<IntPtr, int, int> column_bytes;
        public static delegate* unmanaged<IntPtr, int, long> column_int64;
        public static delegate* unmanaged<IntPtr, int, double> column_double;
        public static delegate* unmanaged<IntPtr, int> changes;
        public static delegate* unmanaged<IntPtr, long> last_insert_rowid;

        public static string Error(IntPtr db) => Marshal.PtrToStringUTF8((IntPtr)errmsg(db)) ?? "unknown SQLite error";

        public static void Load()
        {
            lock (Gate)
            {
                if (_loaded) return;
                IntPtr lib = IntPtr.Zero;
                foreach (var name in OperatingSystem.IsWindows()
                    ? new[] { "winsqlite3.dll", "sqlite3.dll" }
                    : new[] { "libsqlite3.so.0", "libsqlite3.so", "libsqlite3.dylib" })
                    if (NativeLibrary.TryLoad(name, out lib)) break;
                if (lib == IntPtr.Zero) throw new SqliteException("SQLite is not available on this computer (winsqlite3.dll is part of Windows 10 and 11).");
                IntPtr F(string n) => NativeLibrary.GetExport(lib, "sqlite3_" + n);
                open_v2 = (delegate* unmanaged<byte*, IntPtr*, int, IntPtr, int>)F("open_v2");
                close_v2 = (delegate* unmanaged<IntPtr, int>)F("close_v2");
                errmsg = (delegate* unmanaged<IntPtr, byte*>)F("errmsg");
                busy_timeout = (delegate* unmanaged<IntPtr, int, int>)F("busy_timeout");
                prepare_v2 = (delegate* unmanaged<IntPtr, byte*, int, IntPtr*, byte**, int>)F("prepare_v2");
                bind_text = (delegate* unmanaged<IntPtr, int, byte*, int, IntPtr, int>)F("bind_text");
                bind_int64 = (delegate* unmanaged<IntPtr, int, long, int>)F("bind_int64");
                bind_double = (delegate* unmanaged<IntPtr, int, double, int>)F("bind_double");
                bind_null = (delegate* unmanaged<IntPtr, int, int>)F("bind_null");
                step = (delegate* unmanaged<IntPtr, int>)F("step");
                finalize = (delegate* unmanaged<IntPtr, int>)F("finalize");
                column_count = (delegate* unmanaged<IntPtr, int>)F("column_count");
                column_type = (delegate* unmanaged<IntPtr, int, int>)F("column_type");
                column_name = (delegate* unmanaged<IntPtr, int, byte*>)F("column_name");
                column_text = (delegate* unmanaged<IntPtr, int, byte*>)F("column_text");
                column_bytes = (delegate* unmanaged<IntPtr, int, int>)F("column_bytes");
                column_int64 = (delegate* unmanaged<IntPtr, int, long>)F("column_int64");
                column_double = (delegate* unmanaged<IntPtr, int, double>)F("column_double");
                changes = (delegate* unmanaged<IntPtr, int>)F("changes");
                last_insert_rowid = (delegate* unmanaged<IntPtr, long>)F("last_insert_rowid");
                _loaded = true;
            }
        }
    }
}

public sealed class SqliteException(string message) : Exception(message);
