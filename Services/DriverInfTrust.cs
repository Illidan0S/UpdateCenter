using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32.SafeHandles;

namespace UpdateCenter.Services;

// Verify the actual member under the explicitly selected CAT. A trusted catalog
// on its own says nothing about either the installer INF or the SYS binary.
internal static class DriverInfTrust
{
    // This profile requires SHA-256 catalog member hashes. Never retry with
    // a default, weaker or alternative algorithm if Windows rejects the context.
    internal static string? CatalogMemberTag(ReadOnlySpan<byte> digest, uint reportedSize) =>
        digest.Length == SHA256.HashSizeInBytes && reportedSize == digest.Length
            ? Convert.ToHexString(digest) : null;

    internal static string? VerifiedSubject(string catalog, FileStream member)
    {
        if (!CryptCATAdminAcquireContext2(out var admin, 0, nameof(SHA256), 0, 0) || admin == 0) return null;
        try
        {
            // Use Windows' catalog hash (including its file-type-specific handling),
            // not the plain file digest used to identify the installed INF.
            var hash = new byte[SHA256.HashSizeInBytes];
            var size = (uint)hash.Length;
            member.Position = 0;
            if (!CryptCATAdminCalcHashFromFileHandle2(admin, member.SafeFileHandle, ref size, hash, 0) ||
                CatalogMemberTag(hash, size) is not { } memberTag) return null;
            member.Position = 0;
            var pinned = GCHandle.Alloc(hash, GCHandleType.Pinned);
            try
            {
                var info = new CatalogInfo
                {
                    Size = (uint)Marshal.SizeOf<CatalogInfo>(),
                    CatalogPath = catalog,
                    MemberTag = memberTag,
                    MemberPath = member.Name,
                    MemberFile = member.SafeFileHandle.DangerousGetHandle(),
                    CalculatedHash = pinned.AddrOfPinnedObject(),
                    HashLength = size,
                    Admin = admin // hCatAdmin from the same SHA-256 context used to hash this member.
                };
                return Verify(info, 2); // WTD_CHOICE_CATALOG
            }
            finally
            {
                GC.KeepAlive(member);
                pinned.Free();
            }
        }
        finally { CryptCATAdminReleaseContext(admin, 0); }
    }

    internal static string? Verify<T>(T info, uint choice) where T : struct
    {
        var native = Marshal.AllocHGlobal(Marshal.SizeOf<T>());
        try
        {
            Marshal.StructureToPtr(info, native, false);
            var policy = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            var data = new TrustData
            {
                Size = (uint)Marshal.SizeOf<TrustData>(),
                UiChoice = 2, // WTD_UI_NONE
                Choice = choice,
                Info = native,
                StateAction = 1, // WTD_STATEACTION_VERIFY
                // Check revocation except the root. No prompts or URL retrieval.
                ProviderFlags = 0x80 | 0x1000 | 0x2000
            };
            try
            {
                if (WinVerifyTrust(-1, ref policy, ref data) != 0 || data.State == 0) return null;
                var provider = WTHelperProvDataFromStateData(data.State);
                if (provider == 0) return null;
                var signer = WTHelperGetProvSignerFromChain(provider, 0, false, 0);
                if (signer == 0) return null;
                var certificate = WTHelperGetProvCertFromChain(signer, 0);
                if (certificate == 0) return null;
                var header = Marshal.PtrToStructure<ProviderCertificateHeader>(certificate);
                if (header.Size < Marshal.SizeOf<ProviderCertificateHeader>() || header.Certificate == 0) return null;
                using var leaf = new X509Certificate2(header.Certificate);
                return leaf.Subject;
            }
            finally
            {
                data.StateAction = 2; // WTD_STATEACTION_CLOSE
                _ = WinVerifyTrust(-1, ref policy, ref data);
                Marshal.DestroyStructure<T>(native);
            }
        }
        finally { Marshal.FreeHGlobal(native); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CatalogInfo
    {
        internal uint Size, Version;
        internal string CatalogPath, MemberTag, MemberPath;
        internal nint MemberFile, CalculatedHash;
        internal uint HashLength;
        internal nint CatalogContext, Admin;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        internal uint Size;
        internal nint PolicyData, SipData;
        internal uint UiChoice, RevocationChecks, Choice;
        internal nint Info;
        internal uint StateAction;
        internal nint State, UrlReference;
        internal uint ProviderFlags, UiContext;
        internal nint SignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCertificateHeader
    {
        internal uint Size;
        internal nint Certificate;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CryptCATAdminAcquireContext2(out nint context, nint subsystem, string algorithm,
        nint strongPolicy, uint flags);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(nint context, SafeFileHandle handle, ref uint size,
        [Out] byte[] hash, uint flags);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CryptCATAdminReleaseContext(nint context, uint flags);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(nint window, ref Guid policy, ref TrustData data);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint WTHelperProvDataFromStateData(nint state);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint WTHelperGetProvSignerFromChain(nint provider, uint index, bool counterSigner, uint counterIndex);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint WTHelperGetProvCertFromChain(nint signer, uint index);
}
