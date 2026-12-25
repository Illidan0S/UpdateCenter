using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UpdateCenter.Services;

// All paths are derived from a fixed machine root, a GUID and the actual
// directory enumeration. No string deserialized from the manifest is opened.
internal sealed class DriverBackupFiles(SecurityIdentifier owner) : IDisposable
{
    internal sealed record Member(string Name, long Bytes, string Sha256);
    internal sealed record Manifest(DriverBackupInfo Info, Member[] Members);
    private const int ManifestLimit = 64 * 1024;
    private const AccessControlSections Sections = AccessControlSections.Owner | AccessControlSections.Access;
    private readonly StorageDirectoryPins directories = new();
    private readonly List<FileStream> streams = [];
    private readonly SecurityIdentifier system = new(WellKnownSidType.LocalSystemSid, null);

    internal static InvalidDataException Invalid() => new(LocalizationService.Text(
        "Backup del driver incompleto o non verificabile. Operazione interrotta.",
        "The driver backup is incomplete or cannot be verified. Operation stopped."));

    private FileSystemSecurity Policy(bool directory, bool immutable = false)
    {
        FileSystemSecurity acl = directory ? new DirectorySecurity() : new FileSecurity();
        acl.SetOwner(owner);
        acl.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { owner, system }.Distinct())
            acl.AddAccessRule(new FileSystemAccessRule(sid,
                immutable ? FileSystemRights.ReadAndExecute : FileSystemRights.FullControl,
                directory ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None,
                PropagationFlags.None, AccessControlType.Allow));
        return acl;
    }

    private static void Check(FileSystemSecurity actual, FileSystemSecurity expected)
    {
        // SetAccessControl can retain the historical AUTO_INHERITED flag (AI).
        // The ACL must still be protected (P), with the exact owner and ACEs.
        if (actual.GetSecurityDescriptorSddlForm(Sections).Replace("D:PAI(", "D:P(", StringComparison.Ordinal) !=
            expected.GetSecurityDescriptorSddlForm(Sections))
            throw new UnauthorizedAccessException(LocalizationService.Text(
                "Autorizzazioni della cartella di backup non sicure.", "Unsafe backup folder permissions."));
    }

    internal void PinRoot(string root, bool create)
    {
        if (!Path.IsPathFullyQualified(root) || Path.GetDirectoryName(root) is not { } parent) throw Invalid();
        directories.Pin(parent, false);
        PinDirectory(root, create, fresh: false);
    }

    internal void PinDirectory(string path, bool create, bool fresh = true)
    {
        var dir = new DirectoryInfo(path);
        var acl = (DirectorySecurity)Policy(true);
        if (create)
        {
            if (fresh && dir.Exists) throw Invalid();
            dir.Create(acl);
        }
        directories.Pin(path, false);
        Check(dir.GetAccessControl(Sections), acl);
        if (create && fresh && dir.EnumerateFileSystemInfos().Any()) throw Invalid();
    }

    private FileStream LockFile(string path, bool capture, bool manifest = false)
    {
        var file = new FileInfo(path);
        if ((file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw Invalid();
        var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        streams.Add(stream);
        if (!GetFileInformationByHandle(stream.SafeFileHandle, out var info) || info.Links != 1 ||
            !SingleStream(stream.SafeFileHandle) ||
            (File.GetAttributes(stream.SafeFileHandle) & FileAttributes.ReparsePoint) != 0) throw Invalid();
        var acl = (FileSecurity)Policy(false, manifest);
        // Only normalize new output from the protected export directory, never
        // repair an existing backup or set permissions through a hard link.
        if (capture) file.SetAccessControl(acl);
        Check(file.GetAccessControl(Sections), acl);
        return stream;
    }

    internal (FileStream[] Streams, Member[] Members) ReadPayload(string folder, bool capture, CancellationToken token)
    {
        var package = new DirectoryInfo(folder);
        var entries = package.EnumerateFileSystemInfos().Take(129).ToArray();
        // PnPUtil may export either into the destination or a single package
        // subfolder. Intel D8 requires a flat file set, with no sibling payloads.
        if (entries is [DirectoryInfo sub])
        {
            if (!Simple(sub.Name)) throw Invalid();
            directories.Pin(sub.FullName, false);
            var acl = (DirectorySecurity)Policy(true);
            if (capture) sub.SetAccessControl(acl);
            Check(sub.GetAccessControl(Sections), acl);
            entries = sub.EnumerateFileSystemInfos().Take(129).ToArray();
        }
        if (entries.Length is < 3 or > 128) throw Invalid();
        long bytes = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var handles = new List<FileStream>();
        var members = new List<Member>();
        foreach (var item in entries.OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (item is not FileInfo || !Simple(item.Name) || !names.Add(item.Name) ||
                item.Extension.ToLowerInvariant() is not (".inf" or ".cat" or ".sys" or ".dll" or ".dat"))
                throw Invalid();
            var stream = LockFile(item.FullName, capture);
            if (stream.Length is <= 0 or > 128L * 1024 * 1024 || (bytes += stream.Length) > 512L * 1024 * 1024)
                throw Invalid();
            handles.Add(stream);
            members.Add(new(Path.GetRelativePath(folder, item.FullName), stream.Length,
                Convert.ToHexString(SHA256.HashData(stream))));
            stream.Position = 0;
        }
        return ([.. handles], [.. members]);
    }

    private static bool Simple(string name) =>
        Regex.IsMatch(name, @"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,150}[A-Za-z0-9_]\z", RegexOptions.CultureInvariant) &&
        !Regex.IsMatch(name, @"\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|\z)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string ManifestName(byte[] bytes) => "manifest-" + Convert.ToHexString(SHA256.HashData(bytes)) + ".json";

    internal void Publish(string folder, Manifest manifest, CancellationToken token)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(manifest);
        if (data.Length > ManifestLimit) throw Invalid();
        string temp = Path.Combine(folder, ".pending");
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(data);
            stream.Flush(flushToDisk: true);
        }
        var file = new FileInfo(temp);
        var acl = (FileSecurity)Policy(false, immutable: true);
        file.SetAccessControl(acl);
        Check(file.GetAccessControl(Sections), acl);
        token.ThrowIfCancellationRequested();
        // An interrupted export has no final manifest, so can never be opened.
        File.Move(temp, Path.Combine(folder, ManifestName(data)), overwrite: false);
    }

    internal Manifest ReadManifest(string folder)
    {
        var entries = new DirectoryInfo(folder).EnumerateFileSystemInfos().Take(3).ToArray();
        if (entries.Length != 2 || !entries.Any(x => x is DirectoryInfo { Name: "payload" }) ||
            entries.OfType<FileInfo>().ToArray() is not [var file]) throw Invalid();
        var stream = LockFile(file.FullName, capture: false, manifest: true);
        if (stream.Length is <= 0 or > ManifestLimit) throw Invalid();
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        if (file.Name != ManifestName(data)) throw Invalid();
        var result = JsonSerializer.Deserialize<Manifest>(data);
        if (result is not { Info: not null, Members.Length: >= 3 and <= 128 } ||
            !data.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(result))) throw Invalid();
        return result;
    }

    // Only the fresh GUID directory owned by this capture is eligible.
    // Avoid deletion by recursive traversal of a malformed export or a link.
    internal static void Discard(string folder)
    {
        try { Clear(new DirectoryInfo(folder), 0); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Preserve the original failure. A busy/unsafe residue stays private
            // and cannot be opened, because it has no published manifest.
        }

        static void Clear(DirectoryInfo dir, int depth)
        {
            using (var pins = new StorageDirectoryPins())
            {
                pins.Pin(dir.FullName, false);
                var entries = dir.EnumerateFileSystemInfos().Take(129).ToArray();
                if (entries.Length > 128 || depth == 0 && entries.Any(x => x.Name is not ("payload" or ".pending"))) return;
                foreach (var entry in entries)
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (entry is FileInfo file) file.Delete();
                    else if (entry is DirectoryInfo sub && depth < 2) Clear(sub, depth + 1);
                }
            }
            // The child pin is now closed. Its verified parent remains pinned by
            // Clear's caller (the machine root for the top-level GUID).
            dir.Delete(recursive: false);
        }
    }

    public void Dispose()
    {
        foreach (var stream in streams) stream.Dispose();
        directories.Dispose();
    }

    // FILE_STREAM_INFO. A regular NTFS file must have exactly the unnamed
    // data stream. Additional streams are outside the CAT and manifest hashes.
    private static bool SingleStream(SafeFileHandle file)
    {
        var buffer = new byte[512];
        return GetFileInformationByHandleEx(file, 7, buffer, (uint)buffer.Length) &&
            BitConverter.ToUInt32(buffer, 0) == 0 && BitConverter.ToUInt32(buffer, 4) == 14 &&
            System.Text.Encoding.Unicode.GetString(buffer, 24, 14) == "::$DATA";
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, [Out] byte[] data, uint length);

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct HandleInfo { [FieldOffset(40)] internal uint Links; }

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out HandleInfo info);
}
