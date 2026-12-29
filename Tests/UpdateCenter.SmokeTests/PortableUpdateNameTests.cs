using UpdateCenter.Services;

internal static class PortableUpdateNameTests
{
    internal static void Run()
    {
        const string next = "2.1.4";
        const string oldName = "UpdateCenter-v2.1.1-Portable.exe";
        const string newName = "UpdateCenter-v2.1.4-Portable.exe";
        var folder = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, "Desktop test")).FullName;
        var current = Path.Combine(folder, oldName);
        var destination = Path.Combine(folder, newName);
        Directory.CreateDirectory(AppPaths.UpdatesDirectory);
        var download = Path.Combine(AppPaths.UpdatesDirectory, newName);
        static void Check(bool ok, string error)
        {
            if (!ok) throw new InvalidOperationException(error);
        }
        Check(PortableUpdateName.Destination(current, next) == destination &&
            PortableUpdateName.Destination("UpdateCenter-v2.1.3.exe", next) == "UpdateCenter-v2.1.4.exe", "Wrong Portable name.");
        foreach (var name in new[] { "UpdateCenter.exe", "UpdateCenter-Portable.exe", newName, "UpdateCenter-v2.1.5-Portable.exe",
            "UpdateCenter-Setup-v2.1.3.exe", "UpdateCenter-v2.1.3-Portable.lnk", "MyUpdateCenter-v2.1.3-Portable.exe",
            "UpdateCenter-v02.1.3-Portable.exe", "UpdateCenter-v2.1.3-Portable (1).exe" })
            Check(PortableUpdateName.Destination(name, next) == name, "Modified a custom, newer, or unversioned file.");
        Check(PortableUpdateName.Destination(current, @"2.1.4\other.exe") == current, "Untrusted version in a path.");
        File.WriteAllText(current, "updated");
        File.WriteAllText(download, "other");
        Check(PortableUpdateName.Prepare(current, next, download) is null, "A different download armed a rename.");
        File.WriteAllText(download, "updated");
        Action Capture() => PortableUpdateName.Prepare(current, next, download) ?? throw new InvalidOperationException("Rename was not prepared.");
        var close = Capture();
        Check(File.Exists(current) && !File.Exists(destination), "Changed path before shutdown.");
        File.WriteAllText(current + ".update-backup", "interrupted");
        close();
        Check(File.Exists(current) && !File.Exists(destination), "Interrupted rollback was ignored.");
        File.Delete(current + ".update-backup");
        close = Capture();
        File.WriteAllText(destination, "keep");
        close();
        Check(File.ReadAllText(destination) == "keep" && File.Exists(current), "Another Portable was overwritten.");
        File.Delete(destination);
        close = Capture();
        File.WriteAllText(current, "changed");
        close();
        Check(File.ReadAllText(current) == "changed" && !File.Exists(destination), "Stale file was renamed.");
        File.WriteAllText(current, "updated");
        close = Capture();
        File.Delete(download);
        close();
        Check(!File.Exists(current) && File.ReadAllText(destination) == "updated", "Legacy Portable name not refreshed.");
        Console.WriteLine("PASS Portable name after legacy commit, unchanged bytes, conflict, backup, neutral and custom names.");
    }
}
