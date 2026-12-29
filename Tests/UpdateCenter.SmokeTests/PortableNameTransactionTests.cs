using System.Security.Cryptography;
using UpdateCenter.Services;

internal static class PortableNameTransactionTests
{
    internal static void Run()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot())
            throw new InvalidOperationException("An isolated test root is required.");

        const string oldName = "UpdateCenter-v2.1.3-Portable.exe";
        const string newName = "UpdateCenter-v2.1.4-Portable.exe";
        const string version = "2.1.4";
        var root = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, "Portable with spaces " + Guid.NewGuid().ToString("N")));
        var original = "previous"u8.ToArray();
        var incoming = "new release"u8.ToArray();
        var previousHash = SHA256.HashData(original);
        var nextHash = SHA256.HashData(incoming);
        var download = Path.Combine(AppPaths.UpdatesDirectory, newName);
        var source = Path.Combine(root.FullName, oldName);
        var destination = Path.Combine(root.FullName, newName);
        var backup = destination + ".update-backup";
        var callbacks = 0;
        try
        {
            File.WriteAllBytes(source, original);
            void Apply(Action acknowledge, byte[]? expected = null)
            {
                using var input = new MemoryStream(incoming, writable: false);
                AppUpdateService.ReplacePortable(source, download, input, expected ?? previousHash, version,
                    (installed, saved, staged, selected) =>
                    {
                        callbacks++;
                        Check(installed == destination && saved == backup && staged == download && selected == version &&
                            Matches(installed, nextHash) && Matches(saved, previousHash) && !Path.Exists(source),
                            "Unexpected versioned startup files.");
                        acknowledge();
                    });
            }
            void Restored(int expected) => Check(callbacks == expected && Matches(source, previousHash) &&
                !Path.Exists(destination) && !Path.Exists(backup) && root.GetFiles().Length == 1, "Incomplete rollback.");

            foreach (var name in new[] { destination, backup, source + ".update-backup" })
            {
                File.WriteAllText(name, "existing");
                Reject<IOException>(() => Apply(() => { }));
                Check(File.ReadAllText(name) == "existing", "Overwrote a collision.");
                File.Delete(name);
                Restored(0);
            }
            Reject<IOException>(() => Apply(() => { }, nextHash));
            Restored(0);
            Reject<InvalidOperationException>(() => Apply(() => throw new InvalidOperationException("launch failed")));
            Restored(1);
            Reject<TimeoutException>(() => Apply(() => throw new TimeoutException()));
            Restored(2);

            Reject<UpdateProcessStillRunningException>(() =>
                Apply(() => throw new UpdateProcessStillRunningException(new TimeoutException())));
            Check(callbacks == 3 && !Path.Exists(source) && Matches(destination, nextHash) &&
                Matches(backup, previousHash), "Lost the recovery copy of a running child.");
            File.Delete(destination);
            File.Move(backup, source);

            // A foreign file taking over the *new* name must neither be removed
            // nor prevent recovery of the original path.
            var stagedPath = Path.Combine(root.FullName, "staged.exe");
            File.WriteAllBytes(stagedPath, incoming);
            Reject<IOException>(() => PortableUpdateTransaction.Apply(source, stagedPath, backup, previousHash, nextHash,
                () =>
                {
                    File.WriteAllText(destination, "foreign update");
                    throw new TimeoutException();
                }, destination));
            Check(Matches(source, previousHash) && File.ReadAllText(destination) == "foreign update" &&
                !File.Exists(backup), "A failed update lost the previous copy or removed an unrelated file.");
            File.Delete(destination);

            Reject<IOException>(() => Apply(() =>
            {
                File.WriteAllText(source, "unrelated");
                throw new TimeoutException();
            }));
            Check(callbacks == 4 && File.ReadAllText(source) == "unrelated" && Matches(backup, previousHash),
                "Rollback overwrote another file or discarded the backup.");
            File.Delete(source);
            File.Delete(destination);
            File.Move(backup, source);

            Apply(() => { });
            Check(callbacks == 5 && Matches(destination, nextHash) && !Path.Exists(source) && !Path.Exists(backup) &&
                root.GetFiles().Length == 1, "The confirmed update did not leave exactly one new Portable.");
            Console.WriteLine("PASS PortableVersionedNameCommitRollbackAndCollisions");
        }
        finally
        {
            foreach (var file in root.GetFiles()) file.Delete();
            root.Delete();
        }
    }

    private static bool Matches(string path, byte[] hash) =>
        SHA256.HashData(File.ReadAllBytes(path)).AsSpan().SequenceEqual(hash);

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
