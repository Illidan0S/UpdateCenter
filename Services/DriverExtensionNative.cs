using System.Runtime.InteropServices;
using System.Text;

namespace UpdateCenter.Services;

// Read-only enumeration of published third-party INFs on the current system.
// Never parse localized console output or open a caller-provided INF path.
internal static class DriverExtensionNative
{
    private static string DirectoryPath
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var path = Path.Combine(root, "INF");
            if (!Path.IsPathFullyQualified(root) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException();
            return path;
        }
    }

    internal static IEnumerable<string> Published() =>
        Directory.EnumerateFiles(DirectoryPath, "oem*.inf").Select(path => Path.GetFileName(path));

    internal static bool HasChild(string deviceId)
    {
        const uint NoSuchDevnode = 0x0D;
        if (CM_Locate_DevNodeW(out var node, deviceId, 0) != 0) throw new InvalidDataException();
        var result = CM_Get_Child(out _, node, 0);
        if (result == 0) return true;
        // A disappearing parent must not be interpreted as a leaf.
        if (result != NoSuchDevnode || CM_Locate_DevNodeW(out var current, deviceId, 0) != 0 ||
            current != node) throw new InvalidDataException();
        return false;
    }

    internal static DriverExtensionGuard.Inf Read(string name, CancellationToken token)
    {
        if (name != Path.GetFileName(name)) throw new InvalidDataException();
        var path = Path.Combine(DirectoryPath, name);
        using var pin = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var cls = new StringBuilder(128);
        if (File.GetAttributes(pin).HasFlag(FileAttributes.ReparsePoint) ||
            !SetupDiGetINFClassW(path, out var guid, cls, cls.Capacity, out _)) throw new InvalidDataException();
        if (guid != DriverExtensionGuard.Extension) return new(cls.ToString(), guid, []);

        const uint Win4 = 2;
        var inf = SetupOpenInfFileW(path, 0, Win4, out _);
        if (inf == -1) throw new InvalidDataException();
        try { return new(cls.ToString(), guid, DriverExtensionGuard.Models(Lines)); }
        finally { SetupCloseInfFile(inf); }

        IReadOnlyList<string[]> Lines(string section)
        {
            token.ThrowIfCancellationRequested();
            int count = SetupGetLineCountW(inf, section);
            if (count is <= 0 or > 65536) throw new InvalidDataException();
            var result = new List<string[]>(count);
            var buffer = new StringBuilder(4097);
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (!SetupGetLineByIndexW(inf, section, i, out var context)) throw new InvalidDataException();
                uint n = SetupGetFieldCount(ref context);
                if (n is 0 or > 128) throw new InvalidDataException();
                var fields = new string[n];
                for (uint j = 0; j < n; j++)
                {
                    buffer.Clear();
                    if (!SetupGetStringFieldW(ref context, j + 1, buffer, buffer.Capacity, out int used) ||
                        used != buffer.Length + 1) throw new InvalidDataException();
                    fields[j] = buffer.ToString();
                }
                result.Add(fields);
            }
            return result;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InfContext
    {
        internal nint Inf, CurrentInf;
        internal uint Section, Line;
    }

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_Child(out uint child, uint node, uint flags);

    [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupDiGetINFClassW(string path, out Guid guid, StringBuilder name, int count, out int used);

    [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SetupOpenInfFileW(string path, nint cls, uint style, out uint errorLine);

    [DllImport("setupapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void SetupCloseInfFile(nint handle);

    [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SetupGetLineCountW(nint inf, string section);

    [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupGetLineByIndexW(nint inf, string section, int index, out InfContext context);

    [DllImport("setupapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint SetupGetFieldCount(ref InfContext context);

    [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetupGetStringFieldW(ref InfContext context, uint field, StringBuilder text, int count, out int used);
}
