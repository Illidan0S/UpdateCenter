using System.Buffers.Binary;
using System.Net;
using System.Net.Http;
using System.Reflection.PortableExecutable;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Xml.Linq;
using Microsoft.Win32;

namespace UpdateCenter.Services;

// The inspected bundle and the registered engine are never execution targets.
internal static class BurnChainPackage
{
    // WinGet can reuse an existing download directory. Keep adjacent files
    // such as unattend.xml out of the bundle's original source directory.
    // Only the child WinGet process receives the private environment.
    internal static async Task<ProcessResult> RunIsolatedAsync(
        Func<string, CancellationToken, Task<ProcessResult>> run, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var caller = WindowsIdentity.GetCurrent();
        var sid = caller.User ?? throw new UnauthorizedAccessException();
        var temp = Path.GetFullPath(Path.GetTempPath());
        var dir = new DirectoryInfo(Path.Combine(temp, "UC-" + Guid.NewGuid().ToString("N")));
        var security = new DirectorySecurity();
        security.SetOwner(sid);
        security.SetAccessRuleProtection(true, false);
        foreach (var principal in new[] { sid, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(principal, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        using var parent = MsiRegistrationReader.PinInspectionFolder(temp);
        if (dir.Exists || dir.FullName.Length > 195) throw new UnauthorizedAccessException();
        dir.Create(security);
        try
        {
            using var locked = MsiRegistrationReader.PinInspectionFolder(dir.FullName);
            const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Access;
            if (dir.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections) !=
                security.GetSecurityDescriptorSddlForm(sections) || dir.EnumerateFileSystemInfos().Any())
                throw new UnauthorizedAccessException();
            token.ThrowIfCancellationRequested();
            return await run(dir.FullName, token).ConfigureAwait(false);
        }
        finally
        {
            // Never recurse into files left by the installer or its logs.
            try { Directory.Delete(dir.FullName, recursive: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private const int Limit = 32 * 1024 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromMinutes(2) };

    internal static async Task<BurnChain?> ReadAsync(WinGetInstallerVariant recipe, string version,
        bool installed, bool download, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (recipe.Type != "burn" || !Guid.TryParseExact(recipe.ProductCode, "B", out var id) || id == Guid.Empty ||
                !Uri.TryCreate(recipe.Url, UriKind.Absolute, out var url) || url is not
                { Scheme: "https", IsDefaultPort: true, HostNameType: UriHostNameType.Dns, IsLoopback: false,
                    UserInfo: "", Query: "", Fragment: "" } || url.AbsoluteUri != recipe.Url || !url.Host.Contains('.') ||
                !url.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;

            string path = Path.ChangeExtension(CompanionTarget.InspectionPath(recipe.Hash), ".bundle");
            using var pins = MsiRegistrationReader.PinInspectionFolder(Path.GetDirectoryName(path)!);
            if (!File.Exists(path))
            {
                if (!download) return null;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength is not long length ||
                    length is <= 0 or > Limit || response.Content.Headers.ContentEncoding.Count != 0) return null;
                await CompanionTarget.WriteVerifiedAsync(response.Content, length, path, recipe.Hash, timeout.Token)
                    .ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            await using var bundle = MsiRegistrationReader.OpenInspectionFile(path);
            if (bundle.Length is <= 0 or > Limit || !Convert.ToHexString(await SHA256.HashDataAsync(bundle, token)
                .ConfigureAwait(false)).Equals(recipe.Hash, StringComparison.OrdinalIgnoreCase)) return null;

            var result = await Task.Run(() =>
            {
                if (Signer(bundle) is not { } signer || !OfficialExeTrust.FullSubject(signer) ||
                    BurnBundleReader.Read(bundle, recipe.ProductCode) is not { } xml ||
                    BurnChain.Parse(xml, recipe, version, signer) is not { } chain) return null;
                token.ThrowIfCancellationRequested();
                return !installed || CacheMatches(bundle, xml, id, signer) ? chain : null;
            }, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or
            UnauthorizedAccessException or System.Security.SecurityException or CryptographicException or
            BadImageFormatException or InvalidOperationException or ArgumentException or NotSupportedException or OverflowException)
        { token.ThrowIfCancellationRequested(); return null; }
    }

    private static string? Signer(FileStream file)
    {
        file.Position = 0;
        OfficialExeTrust.ValidateImage(file);
        file.Position = 0;
        return OfficialExeTrust.VerifiedSubject(file);
    }

    private static bool CacheMatches(FileStream bundle, XElement xml, Guid id, string signer)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(local) || xml.Element(xml.Name.Namespace + "Registration") is not { } registration ||
            (string?)registration.Attribute("ExecutableName") is not { Length: > 4 and <= 200 } file ||
            !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            file != file.Trim() || Path.GetFileName(file) != file) return false;
        string code = id.ToString("B");
        string folder = Path.Combine(local, "Package Cache", code);
        string expected = Path.Combine(folder, file);

        bool Current()
        {
            using var arp = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + code);
            if (arp?.GetValue("BundleCachePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string path ||
                !expected.Equals(path, StringComparison.OrdinalIgnoreCase)) return false;
            // Do not admit adjacent answer files, redirects or other install overrides.
            return Directory.EnumerateFileSystemEntries(folder).All(entry =>
                (expected.Equals(entry, StringComparison.OrdinalIgnoreCase) ||
                 Path.GetFileName(entry).Equals("state.rsm", StringComparison.OrdinalIgnoreCase)) &&
                (File.GetAttributes(entry) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0);
        }

        using var pins = MsiRegistrationReader.PinInspectionFolder(folder);
        if (!Current()) return false;
        using var cache = MsiRegistrationReader.OpenInspectionFile(expected);
        return cache.Length is > 0 and <= Limit && Signer(cache) == signer &&
            XNode.DeepEquals(xml, BurnBundleReader.Read(cache, code)) && SameEngine(bundle, cache) && Current();
    }

    // Burn caches a separately signed engine. The full bundle preserves the original
    // checksum and certificate directory in .wixburn. Compare its original signed
    // bytes in memory, without changing either file or trusting a cached hash.
    private static bool SameEngine(FileStream bundle, FileStream cache)
    {
        bundle.Position = 0;
        cache.Position = 0;
        if (cache.Length == bundle.Length) return SHA256.HashData(cache).AsSpan().SequenceEqual(SHA256.HashData(bundle));
        if (cache.Length > bundle.Length) return false;
        using var pe = new PEReader(bundle, PEStreamOptions.LeaveOpen);
        var headers = pe.PEHeaders;
        int section = headers.SectionHeaders.Single(s => s.Name == ".wixburn").PointerToRawData;
        int checksum = headers.PEHeaderStartOffset + 64;
        int directory = headers.PEHeaderStartOffset + (headers.PEHeader!.Magic == PEMagic.PE32 ? 128 : 144);
        if (section < directory + 8 || section > cache.Length - 52) return false;
        var engine = new byte[(int)cache.Length];
        bundle.Position = 0;
        bundle.ReadExactly(engine);
        var original = engine.AsSpan(section + 28, 12);
        int start = BinaryPrimitives.ReadInt32LittleEndian(original[4..]);
        int size = BinaryPrimitives.ReadInt32LittleEndian(original[8..]);
        if (start < section + 52 || size <= 0 || start != engine.Length - size) return false;
        original[..4].CopyTo(engine.AsSpan(checksum));
        original[4..].CopyTo(engine.AsSpan(directory));
        original.Clear();
        return SHA256.HashData(cache).AsSpan().SequenceEqual(SHA256.HashData(engine));
    }
}
