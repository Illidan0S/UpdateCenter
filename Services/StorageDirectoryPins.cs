using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UpdateCenter.Services;

internal sealed class StorageDirectoryPins : IDisposable
{
    private readonly List<SafeFileHandle> _pins = [];

    internal void Pin(string directory, bool create)
    {
        var root = Path.GetPathRoot(directory)!;
        if (root.Length != 3) throw new UnauthorizedAccessException("Archivio locale richiesto.");
        var current = root;
        foreach (var part in directory[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (!Directory.Exists(current))
            {
                if (!create || AppPaths.UpdateStartupPending) throw new DirectoryNotFoundException(current);
                Directory.CreateDirectory(current);
            }
            // BACKUP_SEMANTICS | OPEN_REPARSE_POINT, no share-delete.
            var handle = OpenDirectory(current, 1, FileShare.ReadWrite, IntPtr.Zero,
                FileMode.Open, 0x02000000 | 0x00200000, IntPtr.Zero);
            _pins.Add(handle);
            if (handle.IsInvalid || (File.GetAttributes(handle) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Directory di archivio non verificabile.");
        }
    }

    public void Dispose() { foreach (var pin in _pins) pin.Dispose(); }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle OpenDirectory(string name, uint access, FileShare share,
        IntPtr security, FileMode creation, uint flags, IntPtr template);
}
