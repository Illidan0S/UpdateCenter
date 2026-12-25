using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace UpdateCenter.Services;

// Informational, unsigned release metadata only. Never return or follow links from the feed.
internal static class NvidiaGameReadySource
{
    private const string Endpoint = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php" +
        "?func=DriverManualLookup&psid=127&pfid=1001&osID=135&languageCode=1033&beta=0&isWHQL=1&dltype=-1&sort1=0&numberOfResults=6&dch=1";

    internal static Task<string> LatestAsync(CancellationToken token) =>
        LatestAsync(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false }, token);

    internal static async Task<string> LatestAsync(HttpMessageHandler handler, CancellationToken token)
    {
        using var client = new HttpClient(handler);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        budget.Token.ThrowIfCancellationRequested();
        using var reply = await client.GetAsync(Endpoint, HttpCompletionOption.ResponseHeadersRead, budget.Token).ConfigureAwait(false);
        if (reply.StatusCode != HttpStatusCode.OK || reply.RequestMessage?.RequestUri?.OriginalString != Endpoint ||
            reply.Content.Headers.ContentEncoding.Count != 0)
            throw new InvalidDataException();

        await reply.Content.LoadIntoBufferAsync(256 * 1024, budget.Token).ConfigureAwait(false);
        byte[] bytes = await reply.Content.ReadAsByteArrayAsync(budget.Token).ConfigureAwait(false);
        budget.Token.ThrowIfCancellationRequested();
        try
        {
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 12, AllowDuplicateProperties = false });
            CheckKeys(json.RootElement);
            return Latest(json.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException(null, ex);
        }
    }

    private static JsonElement Field(JsonElement obj, string name, JsonValueKind kind)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value) || value.ValueKind != kind)
            throw new InvalidDataException();
        return value;
    }

    private static string Text(JsonElement obj, string name) => Field(obj, name, JsonValueKind.String).GetString()!;
    private static JsonElement Rows(JsonElement obj, string name) => Field(obj, name, JsonValueKind.Array);

    private static void CheckKeys(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Array)
            foreach (var child in node.EnumerateArray()) CheckKeys(child);
        if (node.ValueKind != JsonValueKind.Object) return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in node.EnumerateObject())
        {
            if (!seen.Add(property.Name)) throw new InvalidDataException();
            CheckKeys(property.Value);
        }
    }

    private static void Require(JsonElement obj, params (string Key, string Expected)[] fields)
    {
        foreach (var (key, expected) in fields)
            if (Text(obj, key) != expected)
                throw new InvalidDataException();
    }

    private static string Latest(JsonElement root)
    {
        var request = Rows(root, "Request");
        var rows = Rows(root, "IDS");
        if (request.GetArrayLength() != 1 || request[0].ValueKind != JsonValueKind.Object ||
            rows.GetArrayLength() is < 1 or > 6)
            throw new InvalidDataException();
        Require(root, ("Success", rows.GetArrayLength().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Require(request[0], ("pfid", "1001"), ("psid", "127"), ("osID", "135"), ("languageCode", "1033"),
            ("dltype", "-1"), ("isWHQL", "1"), ("beta", "0"), ("numberOfResults", "6"), ("theSystemIsDc", "1"));

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var versions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.EnumerateArray())
        {
            var info = Field(row, "downloadInfo", JsonValueKind.Object);
            string id = Text(info, "ID"), version = Text(info, "Version");
            if (id.Length is < 1 or > 10 || id[0] == '0' || !id.All(char.IsAsciiDigit) || !ids.Add(id) ||
                version.Length != 6 || version[0] == '0' || version[3] != '.' ||
                !version[..3].All(char.IsAsciiDigit) || !version[4..].All(char.IsAsciiDigit) || !versions.Add(version))
                throw new InvalidDataException();

            Require(info, ("Success", "1"), ("DownloadTypeID", "1"), ("DownloadStatusID", "3"),
                ("Name", "GeForce%20Game%20Ready%20Driver"), ("IsBeta", "0"), ("IsWHQL", "1"),
                ("IsFeaturePreview", "0"), ("IsDC", "1"), ("IsCRD", "0"), ("HasNetInst", "0"),
                ("IsArchive", "0"), ("IsActive", "1"), ("IsEmailRequired", "0"),
                ("OSName", "Windows%2011"), ("OsCode", "10.0"), ("Is64Bit", "1"),
                ("DetailsURL", $"https://www.nvidia.com/en-us/drivers/details/{id}/"),
                ("DownloadURL", $"https://us.download.nvidia.com/Windows/{version}/{version}-desktop-win10-win11-64bit-international-dch-whql.exe"));

            var desktop = Rows(info, "series").EnumerateArray()
                .Where(series => Text(series, "seriesname") == "GeForce%20RTX%2040%20Series").ToArray();
            if (Rows(info, "OSList").EnumerateArray().Count(os =>
                    Text(os, "OSName") == "Windows%2011" && Text(os, "OsCode") == "10.0") != 1 ||
                desktop.Length != 1 || Rows(desktop[0], "products").EnumerateArray().Count(product =>
                    Text(product, "productName") == "NVIDIA%20GeForce%20RTX%204070%20Ti") != 1)
                throw new InvalidDataException();
        }
        // Fixed-width ASCII versions sort numerically with ordinal comparison.
        return versions.Max(StringComparer.Ordinal)!;
    }
}
