using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// The public key is provisioned out of band. No URL, algorithm, key or
// serializer options are selected by the document under verification.
internal sealed record SignedDriverCatalog(long Sequence, DateTimeOffset IssuedUtc, DateTimeOffset ExpiresUtc,
    string PayloadSha256, OfficialDriverCatalog Catalog)
{
    internal const int MaxBytes = 1_048_576;
    internal const string Purpose = "UpdateCenter.DriverCatalog.v1";

    private sealed record Envelope(string Payload, string Signature);
    private sealed record Body(string Purpose, long Sequence, string IssuedUtc, string ExpiresUtc, CatalogBody Catalog);
    // Keep an omitted entries array distinct from a signed withdrawal of all offers.
    private sealed record CatalogBody(int SchemaVersion, string CatalogVersion, List<OfficialDriverCatalogEntry> Entries);

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 10
    };

    // allowExpired is only for recovering the previous revision floor.
    // Even an expired catalog must remain authentic and structurally valid.
    internal static SignedDriverCatalog Verify(byte[] envelope, string publicKeySpkiBase64, DateTimeOffset now,
        bool allowExpired = false)
    {
        if (envelope is not { Length: > 0 and <= MaxBytes }) throw Invalid();
        var container = Read<Envelope>(envelope);
        var signature = Decode(container.Signature, 88);
        var payload = Decode(container.Payload, MaxBytes);
        var pin = Decode(publicKeySpkiBase64, 256);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(pin, out var read);
        if (signature.Length != 64 || read != pin.Length ||
            verifier.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value ||
            !verifier.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new CryptographicException("Invalid driver catalog signature.");

        var body = Read<Body>(payload);
        var issued = Utc(body.IssuedUtc);
        var expires = Utc(body.ExpiresUtc);
        if (body.Purpose != Purpose || body.Sequence <= 0 || issued > now || expires <= issued ||
            expires - issued > TimeSpan.FromDays(30) || (!allowExpired && now >= expires))
            throw Invalid();

        var data = body.Catalog;
        if (data.SchemaVersion != 1 || !Text(data.CatalogVersion, 128) || data.Entries.Count > 1024)
            throw Invalid();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in data.Entries)
        {
            if (!WellFormed(entry) || !ids.Add(entry.Id)) throw Invalid();
        }

        return new(body.Sequence, issued, expires, Convert.ToHexString(SHA256.HashData(payload)),
            new OfficialDriverCatalog { SchemaVersion = 1, CatalogVersion = data.CatalogVersion, Entries = data.Entries });
    }

    internal void EnsureNotOlderThan(SignedDriverCatalog previous)
    {
        if (Sequence < previous.Sequence ||
            (Sequence == previous.Sequence && PayloadSha256 != previous.PayloadSha256))
            throw Invalid();
    }

    private static T Read<T>(byte[] bytes) where T : class
    {
        try
        {
            // Optional fields must be omitted. This also covers null list elements
            // that nullable reference annotations cannot express at runtime.
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = Strict.MaxDepth });
            int count = 0;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.Null || ++count > 65_536) throw Invalid();
            }
            return JsonSerializer.Deserialize<T>(bytes, Strict) ?? throw Invalid();
        }
        catch (JsonException ex) { throw new InvalidDataException("Malformed driver catalog JSON.", ex); }
    }

    private static byte[] Decode(string value, int limit)
    {
        if (string.IsNullOrEmpty(value) || value.Length > limit) throw Invalid();
        try
        {
            var bytes = Convert.FromBase64String(value);
            if (Convert.ToBase64String(bytes) != value) throw Invalid();
            return bytes;
        }
        catch (FormatException ex) { throw new InvalidDataException("Malformed driver catalog Base64.", ex); }
    }

    private static DateTimeOffset Utc(string text)
    {
        if (!text.EndsWith('Z') && !text.EndsWith("+00:00", StringComparison.Ordinal)) throw Invalid();
        var value = text.EndsWith('Z') ? text[..^1] : text[..^6];
        if (value.EndsWith('.') || !DateTimeOffset.TryParseExact(value,
            ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var result))
            throw Invalid();
        return result;
    }

    // Structural bounds only. The same application-specific policy must still
    // authorize device, Windows build, package type, vendor, URLs and publisher.
    private static bool WellFormed(OfficialDriverCatalogEntry e) =>
        Text(e.Id, 128) && e.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':') &&
        Text(e.Vendor, 128) && Text(e.DeviceName, 256) && Text(e.Version, 64) &&
        Text(e.SourceName, 128) && (e.Notes.Length == 0 || Text(e.Notes, 2048)) &&
        Text(e.ReleasePageUrl, 2048) && Text(e.DownloadUrl, 2048) && Text(e.PackageType, 80) &&
        e.Sha256.Length == 64 && e.Sha256.All(char.IsAsciiHexDigit) &&
        e.MinimumWindowsBuild >= 17763 && !(e.MaximumWindowsBuild < e.MinimumWindowsBuild) &&
        ListValid(e.HardwareIds, 1, 16, 512) && ListValid(e.CompatibleIds, 0, 16, 512) &&
        ListValid(e.Architectures, 1, 8, 24) && ListValid(e.SignerSubjects, 1, 8, 1024);

    private static bool ListValid(List<string> values, int min, int max, int itemSize) =>
        values.Count >= min && values.Count <= max && values.All(v => Text(v, itemSize)) &&
        values.Distinct(StringComparer.OrdinalIgnoreCase).Count() == values.Count;

    private static bool Text(string value, int max) =>
        value.Length > 0 && value.Length <= max && value == value.Trim() &&
        !value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format or
            UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    private static InvalidDataException Invalid() => new("Invalid driver catalog, validity period or revision.");
}
