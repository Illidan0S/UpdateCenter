using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;

namespace UpdateCenter.Services;

internal static class WinGetCommunitySource
{
    private const string Family = "Microsoft.Winget.Source_8wekyb3d8bbwe";
    private static readonly AsyncLocal<Lazy<Task<bool>>?> Observation = new();
    private static readonly AsyncLocal<(string Id, string Version)?> Historical = new();

    internal static object? ObservationKey => Observation.Value;

    internal static bool IsHistorical(string id, string version) => Historical.Value == (id, version);

    internal static async Task<string?> ReadHistoricalAsync(Func<string, string, CancellationToken, Task<string?>> read,
        string id, string version, CancellationToken token)
    {
        var previous = Historical.Value;
        Historical.Value = (id, version);
        try { return await read(id, version, token).ConfigureAwait(false); }
        finally { Historical.Value = previous; }
    }

    // Concurrent manifest lookups in one scan share the local source export. Each preflight starts a new observation.
    internal static IDisposable Observe(WinGetCommand read, CancellationToken token)
    {
        var previous = Observation.Value;
        Observation.Value = new(() => VerifyAsync(read, token));
        return new Restore(previous);
    }

    private sealed class Restore(Lazy<Task<bool>>? previous) : IDisposable
    {
        public void Dispose() => Observation.Value = previous;
    }

    internal static Task<bool> IsCurrentAsync(CancellationToken token) =>
        (Observation.Value?.Value ?? VerifyAsync(WinGetService.ExecuteAsync, token)).WaitAsync(token);

    internal static async Task<ProcessResult> DispatchAsync(WinGetCommand run, IReadOnlyList<string> argv,
        CancellationToken token, TimeSpan timeout)
    {
        if (!await VerifyAsync(run, token).ConfigureAwait(false))
            return new ProcessResult(1, "", LocalizationService.Text("La sorgente Microsoft di WinGet non è più verificabile. Ripeti la scansione.",
                "The Microsoft WinGet source could not be verified. Scan again.")) { PreflightRejected = true };
        token.ThrowIfCancellationRequested();
        return await run(argv, token, timeout).ConfigureAwait(false);
    }

    // A custom alias can be rebound. Retain only a digest of its configuration,
    // never the endpoint, source data or credentials in the plan or diagnostics.
    internal static async Task<string?> FingerprintAsync(string source, WinGetCommand read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(source) || WinGetScopeGuard.IsOfficialSource(source)) return null;
        return await ReadExportAsync<string?>(source, read, token, null, root =>
        {
            string? Field(string key) => root.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String
                ? field.GetString() : null;
            static bool Missing(string? text) => string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl);
            var type = Field("Type");
            var arg = Field("Arg");
            var identifier = Field("Identifier");
            var data = Field("Data");
            if (!source.Equals(Field("Name"), StringComparison.OrdinalIgnoreCase) ||
                Missing(type) || Missing(arg) || Missing(identifier) ||
                root.TryGetProperty("Data", out _) && (data is null || data.Any(char.IsControl)) ||
                !root.TryGetProperty("TrustLevel", out var trust) || trust.ValueKind != JsonValueKind.Array)
                return null;
            var levels = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var level in trust.EnumerateArray())
            {
                if (level.ValueKind != JsonValueKind.String || level.GetString() is not { } value ||
                    Missing(value) || !levels.Add(value)) return null;
            }
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { name = source.ToUpperInvariant(), type, arg, identifier, data, levels });
            return Convert.ToHexString(SHA256.HashData(bytes));
        }).ConfigureAwait(false);
    }

    internal static Task<bool> VerifyAsync(WinGetCommand read, CancellationToken token) =>
        ReadExportAsync("winget", read, token, false, static root =>
        {
            bool Has(string key, string value) => root.TryGetProperty(key, out var field) &&
                field.ValueKind == JsonValueKind.String && field.GetString() == value;
            return Has("Name", "winget") && Has("Type", "Microsoft.PreIndexed.Package") &&
                Has("Identifier", Family) && Has("Data", Family) && Has("Arg", "https://cdn.winget.microsoft.com/cache") &&
                root.TryGetProperty("TrustLevel", out var trust) && trust.ValueKind == JsonValueKind.Array &&
                trust.EnumerateArray().Any(x => x.ValueEquals("StoreOrigin")) &&
                trust.EnumerateArray().Any(x => x.ValueEquals("Trusted"));
        });

    private static async Task<T> ReadExportAsync<T>(string source, WinGetCommand read, CancellationToken token,
        T invalid, Func<JsonElement, T> inspect)
    {
        try
        {
            var result = await read(["source", "export", "--name", source, "--disable-interactivity", "--nowarn"],
                token, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!result.Success || result.StandardOutput.Length > 16 * 1024) return invalid;
            using var document = JsonDocument.Parse(result.StandardOutput);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                root.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != root.EnumerateObject().Count())
                return invalid;
            return inspect(root);
        }
        catch (Exception ex) when (ex is JsonException or TimeoutException or InvalidOperationException or Win32Exception or IOException)
        {
            token.ThrowIfCancellationRequested();
            return invalid;
        }
    }
}
