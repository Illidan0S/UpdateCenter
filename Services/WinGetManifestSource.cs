using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace UpdateCenter.Services;

internal sealed partial class WinGetManifestSafetyService
{
    // Only responses from the exact official HTTPS URI enter this process-local cache.
    // A current/preflight read always contacts the origin, even inside HTTP max-age.
    internal sealed class ManifestSource(HttpClient client, Func<DateTimeOffset> utcNow, HttpClient? installerClient = null,
        Func<string, string, CancellationToken, Task<WinGetNativeManifest?>>? nativeManifest = null,
        Func<CancellationToken, Task<bool>>? officialSource = null)
    {
        private sealed record Result(string? Text = null, bool Missing = false, DateTimeOffset? RetryAt = null,
            bool Temporary = false, bool SourceUnverified = false);
        private sealed record Entry(Result Value, EntityTagHeaderValue? Validator, TimeSpan Lifetime,
            DateTimeOffset FreshUntil, object? Observation);
        private sealed class Flight
        {
            internal readonly CancellationTokenSource Cancellation = new();
            internal readonly TaskCompletionSource<Result> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal int Readers;
        }

        private readonly object _gate = new();
        private readonly Dictionary<Uri, Entry> _entries = [];
        private readonly Dictionary<Uri, Flight> _pending = [];
        private readonly SemaphoreSlim _requests = new(4);
        private DateTimeOffset _retryAt;
        private int _backoffSeconds = 30;

        internal async Task<string?> ReadCurrentAsync(string id, string version, CancellationToken token) =>
            (await ReadAsync(id, version, false, token).ConfigureAwait(false)).Manifest;

        internal async Task<string?> ReadForScanAsync(string id, string version, CancellationToken token) =>
            (await ReadAsync(id, version, true, token).ConfigureAwait(false)).Manifest;

        internal async Task<string?> ReadCurrentRawAsync(string id, string version, CancellationToken token) =>
            (await ReadCoreAsync(id, version, false, token, rawOnly: true).ConfigureAwait(false)).Text;

        internal async Task<(string? Manifest, DateTimeOffset? RetryAt)> ReadAsync(string id, string version,
            bool allowFresh, CancellationToken token)
        {
            var result = await ReadCoreAsync(id, version, allowFresh, token).ConfigureAwait(false);
            return (result.Text, result.RetryAt);
        }

        internal async Task<ManifestInspection> InspectAsync(string id, string version, CancellationToken token)
        {
            var result = await ReadCoreAsync(id, version, true, token).ConfigureAwait(false);
            if (result.Text is not { } manifest)
                return new(WinGetUpgradeSafety.Unknown, 0, "", null, result.RetryAt, result.Temporary, result.SourceUnverified);
            var parsed = WinGetInstallerMetadata.Parse(manifest);
            return new(UpgradeSafety(manifest, parsed, null), 0, InstallerScope(parsed), manifest);
        }

        private async Task<Result> ReadCoreAsync(string id, string version, bool allowFresh, CancellationToken token, bool rawOnly = false)
        {
            token.ThrowIfCancellationRequested();
            if (!WinGetService.IsSafePackageId(id) || id.Split('.').Any(string.IsNullOrEmpty) ||
                !WinGetService.IsExactPackageVersion(version)) return new();
            if (officialSource is not null && !await officialSource(token).ConfigureAwait(false))
                return new(Temporary: true, SourceUnverified: true);
            if (!rawOnly && nativeManifest is not null && await nativeManifest(id, version, token).ConfigureAwait(false) is { } manifest &&
                !(manifest.AbsentVersion && WinGetCommunitySource.IsHistorical(id, version)))
                return new(manifest.Projection);
            foreach (var uri in BuildManifestUris(id, version))
            {
                var result = await ReadUriAsync(uri, id, version, allowFresh, token).ConfigureAwait(false);
                // Only an actual absence permits trying the alternative manifest layout.
                if (!result.Missing) return result;
            }
            return new(Missing: true);
        }

        private async Task<Result> ReadUriAsync(Uri uri, string id, string version, bool allowFresh, CancellationToken token)
        {
            Flight flight;
            bool start;
            Entry? cached;
            lock (_gate)
            {
                var now = utcNow();
                if (_retryAt > now) return new(RetryAt: _retryAt);
                start = !_pending.TryGetValue(uri, out var existing) || existing.Completion.Task.IsCompleted;
                _entries.TryGetValue(uri, out cached);
                if (start && allowFresh && cached?.FreshUntil > now &&
                    ReferenceEquals(cached.Observation, WinGetCommunitySource.ObservationKey)) return cached.Value;
                flight = start ? new Flight() : existing!;
                if (start) _pending[uri] = flight;
                flight.Readers++;
            }

            if (start) _ = FetchAsync(uri, id, version, cached, flight);
            try { return await flight.Completion.Task.WaitAsync(token).ConfigureAwait(false); }
            finally
            {
                lock (_gate)
                {
                    if (--flight.Readers == 0 && !flight.Completion.Task.IsCompleted)
                    {
                        _pending.Remove(uri);
                        flight.Cancellation.Cancel();
                    }
                }
            }
        }

        private async Task FetchAsync(Uri uri, string id, string version, Entry? cached, Flight flight)
        {
            var token = flight.Cancellation.Token;
            try
            {
                await _requests.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    lock (_gate)
                        if (_retryAt > utcNow())
                        {
                            flight.Completion.TrySetResult(new(RetryAt: _retryAt));
                            return;
                        }
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Headers.CacheControl = new() { NoCache = true };
                    if (cached?.Validator is { } validator) request.Headers.IfNoneMatch.Add(validator);
                    using var response = await client.SendAsync(request, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    Result result = new();
                    var sameUri = response.RequestMessage?.RequestUri is not { } actual || actual == uri;
                    if (!sameUri)
                        result = new();
                    else if (response.StatusCode == HttpStatusCode.TooManyRequests)
                        result = new(RetryAt: RecordRateLimit(response.Headers.RetryAfter));
                    else if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.RequestTimeout)
                        result = new(Temporary: true);
                    else if (response.StatusCode == HttpStatusCode.NotFound) result = new(Missing: true);
                    else if (response.StatusCode == HttpStatusCode.NotModified && cached?.Validator is { } sent &&
                        (response.Headers.ETag is null || response.Headers.ETag.Equals(sent)))
                        result = cached.Value;
                    else if (response.StatusCode == HttpStatusCode.OK)
                    {
                        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                        var parsed = WinGetInstallerMetadata.Parse(body);
                        if (parsed?.Id == id && parsed.Version == version) result = new(body);
                    }
                    lock (_gate)
                    {
                        token.ThrowIfCancellationRequested();
                        _entries.Remove(uri);
                        if (result.Text is not null || result.Missing)
                        {
                            if (_retryAt <= utcNow()) _backoffSeconds = 30;
                            Store(uri, result, response, cached);
                        }
                        flight.Completion.TrySetResult(result);
                    }
                }
                finally { _requests.Release(); }
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                lock (_gate)
                {
                    if (!token.IsCancellationRequested) _entries.Remove(uri);
                    flight.Completion.TrySetResult(new(Temporary: true));
                }
            }
            catch (Exception ex) { flight.Completion.TrySetException(ex); }
            finally
            {
                lock (_gate)
                {
                    if (_pending.TryGetValue(uri, out var current) && current == flight) _pending.Remove(uri);
                    flight.Cancellation.Dispose();
                }
            }
        }

        private void Store(Uri uri, Result result, HttpResponseMessage response, Entry? previous)
        {
            var headers = response.Headers;
            if (headers.CacheControl?.NoStore == true || headers.Vary.Contains("*")) return;
            var revalidated = response.StatusCode == HttpStatusCode.NotModified;
            var validator = headers.ETag ?? (revalidated ? previous?.Validator : null);
            if (validator?.IsWeak == true || result.Missing) validator = null;
            var lifetime = headers.CacheControl?.NoCache == true ? TimeSpan.Zero :
                headers.CacheControl?.MaxAge ?? (revalidated ? previous!.Lifetime : TimeSpan.Zero);
            if (lifetime <= TimeSpan.Zero && validator is null) return;
            var now = utcNow();
            var age = headers.Age ?? TimeSpan.Zero;
            if (headers.Date is { } date && now - date > age) age = now - date;
            var remaining = lifetime - age;
            // A long-lived server header must not create a long-lived scan decision.
            var fresh = remaining > TimeSpan.Zero ? now.AddSeconds(Math.Min(remaining.TotalSeconds, 300)) : now;
            while (_entries.Count >= 128 || _entries.Values.Sum(e => e.Value.Text?.Length ?? 0) + (result.Text?.Length ?? 0) > 4 * 1024 * 1024)
                _entries.Remove(_entries.Keys.First());
            _entries[uri] = new(result, validator, lifetime, fresh, WinGetCommunitySource.ObservationKey);
        }

        private DateTimeOffset RecordRateLimit(RetryConditionHeaderValue? header)
        {
            lock (_gate)
            {
                var now = utcNow();
                var requested = header?.Date ?? (header?.Delta is { } delta ? now.Add(delta) : (DateTimeOffset?)null);
                if (requested > now)
                {
                    if (requested > _retryAt) _retryAt = requested.Value;
                }
                else if (_retryAt <= now)
                {
                    _retryAt = now.AddSeconds(_backoffSeconds);
                    _backoffSeconds = Math.Min(120, _backoffSeconds * 2);
                }
                return _retryAt;
            }
        }

        private readonly Dictionary<(Uri, string), long> _sizes = [];
        private readonly SemaphoreSlim[] _sizeLocks = Enumerable.Range(0, 8).Select(_ => new SemaphoreSlim(1)).ToArray();

        internal async Task<long> ReadSizeAsync(Uri uri, string sha256, CancellationToken token)
        {
            var key = (uri, sha256.ToUpperInvariant());
            var lane = _sizeLocks[(uint)key.GetHashCode() % (uint)_sizeLocks.Length];
            await lane.WaitAsync(token).ConfigureAwait(false);
            try
            {
                lock (_gate) if (_sizes.TryGetValue(key, out var size)) return size;
                var length = await ReadDownloadSizeAsync(installerClient ?? client, uri, token).ConfigureAwait(false);
                if (length > 0)
                    lock (_gate)
                    {
                        if (_sizes.Count >= 256) _sizes.Remove(_sizes.Keys.First());
                        _sizes[key] = length;
                    }
                return length;
            }
            finally { lane.Release(); }
        }
    }
}
