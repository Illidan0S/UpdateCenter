using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using UpdateCenter.Services;

internal static class NvidiaGameReadySourceTests
{
    private const string Expected = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php" +
        "?func=DriverManualLookup&psid=127&pfid=1001&osID=135&languageCode=1033&beta=0&isWHQL=1&dltype=-1&sort1=0&numberOfResults=6&dch=1";

    private sealed class Endpoint(HttpResponseMessage response) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (++Calls != 1 || request.Method != HttpMethod.Get || request.RequestUri?.OriginalString != Expected ||
                request.Content != null || request.Headers.Any() || !token.CanBeCanceled)
                throw new InvalidOperationException("Unexpected NVIDIA request.");
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }

    private static HttpResponseMessage Reply(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    internal static Task<string> ReplayAsync(string json, CancellationToken token) =>
        NvidiaGameReadySource.LatestAsync(new Endpoint(Reply(json)), token);

    internal static async Task RunAsync(string jsonPath)
    {
        // Original six-result NVIDIA fixture, never a live lookup.
        string json = await File.ReadAllTextAsync(jsonPath);
        async Task Check(HttpResponseMessage response, string name, bool valid = false)
        {
            using var fake = new Endpoint(response);
            string version;
            try { version = await NvidiaGameReadySource.LatestAsync(fake, CancellationToken.None); }
            catch (Exception ex) when (!valid && fake.Calls == 1 && ex is InvalidDataException or HttpRequestException)
            {
                return;
            }
            if (!valid || fake.Calls != 1 || version != "621.47")
                throw new InvalidOperationException($"NVIDIA metadata: {name}, returned {version}.");
        }

        await Check(Reply(json), "six NVIDIA releases", true);
        string Change(Action<JsonNode> edit)
        {
            var data = JsonNode.Parse(json)!;
            edit(data);
            return data.ToJsonString();
        }

        await Check(Reply(Change(data =>
        {
            var rows = data["IDS"]!.AsArray();
            var newest = rows[0];
            rows.RemoveAt(0);
            rows.Add(newest);
        })), "unordered", true);

        // A single incompatible or ambiguous entry invalidates the batch, even in an older row.
        foreach (var (key, value) in new (string, string?)[]
        {
            ("IsWHQL", "0"), ("IsBeta", "1"), ("IsCRD", "1"), ("IsDC", "0"), ("IsFeaturePreview", "1"),
            ("OSName", "Windows%2010"), ("Is64Bit", "0"), ("IsActive", "0"), ("IsArchive", "1"),
            ("Name", "Studio"), ("Version", "621.1"), ("Version", "621.47\n"), ("Version", "６２１.４７"),
            ("DownloadStatusID", "0"), ("DetailsURL", "https://www.nvidia.com.evil.invalid/"),
            ("DownloadURL", "https://us.download.nvidia.com/Windows/621.40/621.40-notebook-win10-win11-64bit-international-dch-whql.exe"),
            ("series", null), ("IsWHQL", null), ("isWHQL", "0")
        })
            await Check(Reply(Change(data => data["IDS"]![1]!["downloadInfo"]![key] = value)), key);

        await Check(Reply(Change(data => data["Success"] = "5")), "inconsistent count");
        await Check(Reply(Change(data => data["Request"]![0]!["pfid"] = "1002")), "wrong product lookup");
        await Check(Reply(Change(data => data["IDS"]![0] = data["IDS"]![1]!.DeepClone())), "duplicate release");
        await Check(Reply(Change(data => data["IDS"]![0]!["DownloadInfo"] = new JsonObject())), "different-cased alias");
        await Check(Reply(Change(data => data["IDS"]![0]!["downloadInfo"]!["OSList"] = new JsonArray())), "no Windows 11");
        await Check(Reply(Change(data =>
        {
            var series = data["IDS"]![1]!["downloadInfo"]!["series"]!.AsArray();
            series.Add(new JsonObject { ["seriesname"] = "GeForce%20RTX%2040%20Series", ["products"] = new JsonArray() });
        })), "conflicting series");
        await Check(Reply(json.Replace("RTX%204070%20Ti\"", "RTX%204070%20Ti%20SUPER\"")), "only SUPER");
        await Check(Reply("{\"Success\":\"6\"," + json.TrimStart()[1..]), "duplicate key");
        await Check(Reply(json[..^20]), "truncated JSON");
        await Check(Reply(new string(' ', 300000) + json), "oversize");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(new string(' ', 300000) + json));
        var chunked = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
        chunked.Content.Headers.ContentLength = null;
        await Check(chunked, "oversize without declared length");
        var encoded = Reply(json);
        encoded.Content.Headers.ContentEncoding.Add("gzip");
        await Check(encoded, "unexpected encoding");
        var redirect = Reply(json);
        redirect.StatusCode = HttpStatusCode.Redirect;
        redirect.Headers.Location = new Uri(Expected);
        await Check(redirect, "redirect");
        var wrongLocation = Reply(json);
        wrongLocation.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://www.nvidia.com/");
        await Check(wrongLocation, "wrong origin");

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        using var unused = Reply(json);
        using var handler = new Endpoint(unused);
        try { await NvidiaGameReadySource.LatestAsync(handler, canceled.Token); }
        catch (OperationCanceledException) when (handler.Calls == 0)
        {
            Console.WriteLine("PASS NVIDIA metadata, RTX 4070 Ti desktop Game Ready WHQL 621.47, malformed/mixed payloads, limits, redirects and cancellation (offline).");
            return;
        }
        throw new InvalidOperationException("Canceled NVIDIA lookup dispatched.");
    }
}
