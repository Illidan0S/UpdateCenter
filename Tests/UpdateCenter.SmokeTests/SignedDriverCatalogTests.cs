using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UpdateCenter.Services;

internal static class SignedDriverCatalogTests
{
    private const string Entry = """
        {"id":"fixture.wifi","vendor":"Intel","deviceName":"Test Wi-Fi","version":"2.0.0.0",
         "hardwareIds":["PCI\\VEN_8086&DEV_2725&SUBSYS_00208086"],"architectures":["x64"],
         "releasePageUrl":"https://www.intel.com/sample","downloadUrl":"https://www.intel.com/sample.zip",
         "sha256":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
         "signerSubjects":["CN=Fixture, O=Example, C=IT"],"packageType":"zip-inf"}
        """;
    private const string Body = """
        {"purpose":"UpdateCenter.DriverCatalog.v1","sequence":42,
         "issuedUtc":"2026-01-01T00:00:00Z","expiresUtc":"2026-01-31T00:00:00Z",
         "catalog":{"schemaVersion":1,"catalogVersion":"2026.1","entries":[]}}
        """;

    public static void Run()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new InvalidOperationException("Production root");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var larger = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        string pin = Pin(key);
        DateTimeOffset issued = new(2026,1,1,0,0,0,TimeSpan.Zero);
        DateTimeOffset expired = issued.AddDays(30);
        byte[] valid = Sign(Body,key);
        var full = Body.Replace("[]","[" + Entry + "]");
        SignedDriverCatalog Check(byte[] bytes) => SignedDriverCatalog.Verify(bytes,pin,issued);
        var first = Check(valid);
        Require(first.Sequence == 42 && first.IssuedUtc == issued && first.ExpiresUtc == expired &&
            first.Catalog.Entries.Count == 0 && first.Catalog.CatalogVersion == "2026.1" &&
            first.PayloadSha256 == Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Body))), "Envelope fields");
        Require(Check(Sign(full,key)).Catalog.Entries.Single().Id == "fixture.wifi","Entry lost");
        Require(Check(Sign(Body.Replace("00:00:00Z","00:00:00.0000000+00:00"),key)).IssuedUtc == issued,"UTC precision");
        Console.WriteLine("PASS D6 exact signed bytes, empty revocation and populated catalog");

        Reject("wrong key", () => SignedDriverCatalog.Verify(valid,Pin(other),issued));
        Reject("wrong curve", () => SignedDriverCatalog.Verify(Sign(Body,larger),Pin(larger),issued));
        Reject("pin suffix", () => SignedDriverCatalog.Verify(valid,Convert.ToBase64String([.. key.ExportSubjectPublicKeyInfo(), 0]),issued));
        Reject("wrong purpose", () => Check(Sign(Body.Replace("DriverCatalog","OtherCatalog"),key)));
        var payload = Encoding.UTF8.GetBytes(Body);
        byte[] signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        Reject("whitespace changed after signing", () => Check(Wrap([.. payload,32],signature)));
        signature[^1] ^= 1;
        Reject("signature changed", () => Check(Wrap(payload,signature)));
        Reject("unexpected signature format", () => Check(Wrap(payload, key.SignData(payload,HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence))));
        Reject("untrusted key supplied by envelope", () => Check(Encoding.UTF8.GetBytes(
            "{\"publicKey\":\"" + pin + "\"," + Encoding.UTF8.GetString(valid)[1..])));
        Reject("duplicate envelope field", () => Check(Encoding.UTF8.GetBytes(
            "{\"payload\":\"bogus\"," + Encoding.UTF8.GetString(valid)[1..])));
        Reject("invalid Base64", () => Check("""{"payload":"!","signature":"!"}"""u8.ToArray()));
        Reject("excess data", () => Check(new byte[SignedDriverCatalog.MaxBytes+1]));
        Reject("expiry inclusive", () => SignedDriverCatalog.Verify(valid,pin,expired));
        Require(SignedDriverCatalog.Verify(valid,pin,expired,true).Sequence == 42,"Expired history");
        Reject("expired history still signed", () => SignedDriverCatalog.Verify(valid,Pin(other),expired,true));
        Reject("future", () => SignedDriverCatalog.Verify(valid,pin,issued.AddTicks(-1),true));
        Reject("duration", () => Check(Sign(Body.Replace("01-31","02-01"),key)));
        Reject("zero lifetime", () => SignedDriverCatalog.Verify(Sign(Body.Replace("01-31","01-01"),key),pin,issued,true));
        Reject("missing zone", () => Check(Sign(Body.Replace("00Z","00"),key)));

        foreach (var (name,from,to) in new (string,string,string)[]
        {
            ("negative revision",":42",":-1"),
            ("unknown schema","\"schemaVersion\":1","\"schemaVersion\":2"),
            ("duplicate sequence",":42",":3,\"sequence\":42"),
            ("escaped duplicate",":42",":3,\"seque\\u006ece\":42"),
            ("case mismatch","sequence","Sequence"),
            ("extra nested command","\"vendor\"","\"run\":\"reject\",\"vendor\""),
            ("null nested list","[\"x64\"]","null"),
            ("null list member","[\"x64\"]","[null]"),
            ("unexpected control character","Test Wi-Fi","Test\\u000aWi-Fi"),
            ("missing field",",\"entries\":[" + Entry + "]",""),
            ("optional null","\"vendor\"","\"driverDateUtc\":null,\"vendor\""),
            ("empty id","fixture.wifi",""),
            ("ambiguous ids",Entry,Entry + "," + Entry.Replace("fixture.wifi","FIXTURE.WIFI"))
        })
        {
            var changed = full.Replace(from,to);
            Require(changed != full,"No mutation for "+name);
            Reject(name,() => Check(Sign(changed,key)));
        }
        Check(Sign(Body,key)).EnsureNotOlderThan(first);
        Check(Sign(Body.Replace(":42",":43"),key)).EnsureNotOlderThan(first);
        Reject("revision rollback",() => Check(Sign(Body.Replace(":42",":41"),key)).EnsureNotOlderThan(first));
        Reject("equivocation",() => Check(Sign(full,key)).EnsureNotOlderThan(first));
        Console.WriteLine("PASS D6 idempotent re-signing and forward revision");
    }

    private static string Pin(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    private static byte[] Sign(string text,ECDsa key)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return Wrap(bytes,key.SignData(bytes,HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }
    private static byte[] Wrap(byte[] payload,byte[] signature) => JsonSerializer.SerializeToUtf8Bytes(new { payload,signature });
    private static void Require(bool ok,string name)
    {
        if (!ok) throw new InvalidOperationException("FAIL D6 " + name);
    }
    private static void Reject(string name,Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidDataException or CryptographicException)
        { Console.WriteLine("PASS D6 refused " + name); return; }
        throw new InvalidOperationException("FAIL D6 accepted " + name);
    }
}
