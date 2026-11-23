using System.Runtime.InteropServices;

namespace UpdateCenter.Services;

// WinGet reads its index to determine which entries to remove on upgrade. Check those
// entries with Windows' read-only SQLite API; the WinGet client remains the sole writer.
internal static class WinGetPortableIndex
{
    internal static bool Matches(string database, string location, string relative, string link, string hash)
    {
        string target = Path.Combine(location, relative);
        string top = Path.Combine(location, relative.Split('\\')[0]);
        bool payload = false, alias = false;
        var uri = new Uri(database).AbsoluteUri + "?immutable=1&mode=ro";
        nint db = 0;
        try
        {
            if (sqlite3_open_v2(uri, out db, 1 | 0x40, 0) != 0) return false; // READONLY | URI
            const string query = "SELECT filetype, filepath, symlinktarget, sha256 FROM portable LIMIT 3";
            return sqlite3_exec(db, query, CheckRow, 0, 0) == 0 && payload && alias;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { return false; }
        finally { if (db != 0) sqlite3_close(db); }

        int CheckRow(nint _, int columns, nint values, nint names)
        {
            if (columns != 4) return 1;
            string? Cell(int index) => Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(values, index * IntPtr.Size));
            var path = Cell(1)?.Replace('/', '\\');
            var destination = Cell(2)?.Replace('/', '\\');
            switch (Cell(0))
            {
                case "1" when !payload && WinGetPortableRegistration.Equal(path, target) &&
                    WinGetPortableRegistration.Equal(Cell(3), hash):
                case "2" when !payload && relative.Contains('\\') && WinGetPortableRegistration.Equal(path, top):
                    payload = true;
                    return 0;
                case "3" when !alias && WinGetPortableRegistration.Equal(path, link) && WinGetPortableRegistration.Equal(destination, target):
                    alias = true;
                    return 0;
                default:
                    return 1;
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RowCallback(nint state, int columns, nint values, nint names);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string name, out nint db, int flags, nint vfs);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, RowCallback callback, nint state, nint error);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(nint db);
}
