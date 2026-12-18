using System.Security.Cryptography;
using System.Text.Json;
using UpdateCenter.Contracts;

namespace UpdateCenter.Core;

// Private Agent <-> SessionHelper pipe only. A legacy helper must reject a protected install.
public static class SessionEvidence
{
    public const string ScanCommand = "ScanWithEvidence";
    public const string InstallCommand = "InstallWithEvidence";

    public static bool IsPackage(RemoteUpdateItem item) => item.Kind is "Software" or "Runtime";

    // Match the exact scan projection, including the version, source, risk and client.
    // This digest is a lookup key, never a credential supplied by a controller.
    public static string Key(RemoteUpdateItem item) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(item, JsonSerializerOptions.Web)));
}
