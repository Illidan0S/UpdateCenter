using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using UpdateCenter.Models;
using static UpdateCenter.Services.DriverInfPackage;
using static UpdateCenter.Services.RealtekEthernetProfile;

namespace UpdateCenter.Services;

// The one Microsoft Update Catalog CAB reviewed for this MSI subsystem.
// A different version, INF layout or member set requires a new profile.
internal static class RealtekCabinet
{
    internal const string Inf = "rt640x64.inf";
    private const string Cat = "rt640x64.cat", Sys = "rt640x64.sys";
    private static readonly (string Name, long Size, string Digest)[] Members =
    [
        (Inf, 3124804, InfHash),
        (Cat, 1624839, "829EA9D281895D49B5A6D793CAEC33257F0D6C4C0AE90708CF23C43B80729258"),
        (Sys, 1395792, "88E8CB59B5AEDAE60EC6B66F9C0AE5C1681A3CDDB6D00D22AA37E66DD86D46CC")
    ];

    // The caller owns a new, empty, ACL-restricted and pinned directory and
    // has already checked the response digest. Verify the file that the system
    // decompressor will actually read and hold it read-only until it exits.
    internal static void Extract(Stream source, string root, List<string> cleanup, List<FileStream> locks,
        CancellationToken token)
    {
        if (source.Length != Size || Directory.EnumerateFileSystemEntries(root).Any()) throw Invalid();
        var cabinet = Path.Combine(root, "network.cab");
        using (var output = new FileStream(cabinet, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            cleanup.Add(cabinet);
            source.CopyTo(output);
            output.Flush(true);
        }
        using (var input = File.OpenRead(cabinet))
        {
            if (input.Length != Size || Convert.ToHexString(SHA256.HashData(input)) != Digest) throw Invalid();
            token.ThrowIfCancellationRequested();
            foreach (var member in Members) cleanup.Add(Path.Combine(root, member.Name));
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "expand.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
                ArgumentList = { "network.cab", "-F:*", "." }
            };
            using var process = Process.Start(start) ?? throw Invalid();
            // The input is fixed and tiny. Cancel only this decompressor, never
            // an installer. Do not release the pinned directory while it runs.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            try { process.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill();
                process.WaitForExit();
                token.ThrowIfCancellationRequested();
                throw Invalid();
            }
            if (process.ExitCode != 0) throw Invalid();
        }
        File.Delete(cabinet);
        if (Directory.EnumerateFileSystemEntries(root).Take(4).Count() != Members.Length) throw Invalid();
        foreach (var member in Members)
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(root, member.Name);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw Invalid();
            var file = File.OpenRead(path);
            locks.Add(file);
            if (file.Length != member.Size) throw Invalid();
        }
    }

    internal static IReadOnlySet<string> Verify(IReadOnlyDictionary<string, FileStream> streams, PlanItem item,
        int build, Func<string, FileStream, string?> verifiedSubject, CancellationToken token)
    {
        if (build < MinimumBuild || !Platform() || !Matches(item) || streams.Count != Members.Length) throw Invalid();
        foreach (var spec in Members)
        {
            token.ThrowIfCancellationRequested();
            if (!streams.TryGetValue(spec.Name, out var file) || file.Length != spec.Size ||
                Convert.ToHexString(SHA256.HashData(file)) != spec.Digest) throw Invalid();
            file.Position = 0;
        }

        // Hash-locked UTF-16LE INF. Enumerate *all* affected AMD64 models,
        // including less specific IDs. Only the exact profile may be offered.
        using var reader = new StreamReader(streams[Inf], new UnicodeEncoding(false, true, true),
            detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var models = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string section = "";
        bool manufacturer = false, exact = false, version = false, provider = false, service = false;
        while (reader.ReadLine() is { } raw)
        {
            token.ThrowIfCancellationRequested();
            string line = raw.Split(';', 2)[0].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('[')) { section = line; continue; }
            if (section == "[Manufacturer]") manufacturer |= line == "%Realtek%=Realtek, NTx86.10.0, NTamd64.10.0";
            if (section == "[version]")
            {
                provider |= line == "Provider    = %Realtek%";
                version |= line == "DriverVer   = 11/28/2024,10.074.1128.2024" && item.AvailableVersion == "10.74.1128.2024";
            }
            if (section == "[RTL8125BGSSTRxOptThrld500.ndi.NT.Services]")
                service |= line == "AddService = rt640x64, 2, rt640SS.Service, common.EventLog";
            if (section != "[Realtek.NTamd64.10.0]") continue;
            var fields = line.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length != 2 || !fields[1].StartsWith(@"PCI\VEN_", StringComparison.OrdinalIgnoreCase) ||
                !models.Add(fields[1])) throw Invalid();
            if (fields[1] == Hardware)
                exact = fields[0] == "%RTL8125AG.DeviceDesc%  = RTL8125BGSSTRxOptThrld500.ndi";
        }
        if (!manufacturer || !exact || !version || !provider || !service || models.Count != 12115) throw Invalid();

        foreach (var name in new[] { Inf, Sys })
        {
            token.ThrowIfCancellationRequested();
            var file = streams[name];
            file.Position = 0;
            if (!OfficialDriverPolicy.Same(verifiedSubject(streams[Cat].Name, file), Signer)) throw Invalid();
        }
        token.ThrowIfCancellationRequested();
        return models;
    }
}
