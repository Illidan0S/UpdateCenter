using System.IO.Compression;
using System.Security.Cryptography;
using UpdateCenter.Services;

internal static class WinGetNativeManifestCacheTests
{
    // Synthetic index v2.1 with one packages row, Fixture.App. The matching MSZIP
    // versionData contains a valid 2.0, an escaping 3.0, two 4.0 records and a 5.0
    // referencing the 2.0 bytes. Both fixtures were created independently of this reader.
    private const string Index = "eNoLDvTJLElVSMsvyk0sUTBmYGJgZGRwUFBgYGBggWIYYELjMzIQBiwMesmMvIw/GJgZdRgYixiPA6khC1yY2cRlZRljSxKTclILEpOzE9NTi2E0i3OQq2OIq0KIo5OPqwJMVCMzRaEktaJEJyOxOEMhKSc/STOYEWxKNdiU3NSSxJTEkkQYzYRiCkxUIw+oAGyOQkFRZm5iUaVCdmqlTlliTilEWFOfiU3cWZaRITMvJbWiuDAHGKfxiaUl+WB+PMyceEMYixnoHQ6Qn3hBEct4h4HxHZAYBcMKCDAxq/LnZublF4WlFhVn5ucZCjCCRBKz4CJGXOD4v8/A+AFIjIJhlwSYVRmRUwATP7MqJ3ICAOV/RsYLDEA0CoYB0GNkVvZxy6woKS1K1XMsKFjDqvTAa9akfHfB1VnBfr9NI1RnHlaZ8XGxwbF3GzXjtvMDAACyffA=";
    private const string VersionData = "ClHlwBgAmwJhAgAAAAAAAGECAAAAAAAAngAAAENLtc+7CsJAEIXh3qfYFzCbmdlLsp0gYmllvzvZgRRKyMbg4xuwFWKRlAcOfPzlHhRU9WE+h8NRzUHhMpQab0E94rOXXKaiRV/69/Qasz4Ng14eGmPi5VbQumtQjXHcsSAaQehcIiaAVoi8r8HFSOysZHEefYsMaMnGBA070whBar8y/ZCrSufCcchbY2Y10+yU+Z9MO8h2VbbbN38A";
    private const string Manifest = "ManifestType: merged\nPackageIdentifier: Fixture.App\nPackageVersion: 2.0\nInstallers:\n- Architecture: x64\n";

    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("UpdateCenter-NativeCache-");
        try
        {
            var db = Path.Combine(root.FullName, "index.db");
            using (var bytes = new MemoryStream(Convert.FromBase64String(Index)))
            using (var compressed = new ZLibStream(bytes, CompressionMode.Decompress))
            using (var file = File.Create(db)) compressed.CopyTo(file);
            const string family = "Microsoft.Winget.Source_8wekyb3d8bbwe";
            var pvd = Path.Combine(root.FullName, "V2_PVD", family, "packages", "Fixture.App", "ac0522e0", "versionData.mszyml");
            var manifests = Path.Combine(root.FullName, "V2_M", family);
            var filePath = Path.Combine(manifests, "manifests/f/Fixture/App/2.0/2abc");
            Expect("Other.App", "2.0", null, false, absent: true);
            Expect("Fixture.App", "2.0", null, true);
            Directory.CreateDirectory(Path.GetDirectoryName(pvd)!);
            File.WriteAllBytes(pvd, Convert.FromBase64String(VersionData));
            Expect("Fixture.App", "2.0", null, true);
            Expect("Fixture.App", "1.0", null, false);
            Expect("Fixture.App", "3.0", null, false, rejected: true);
            Expect("Fixture.App", "4.0", null, false, rejected: true);
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            File.WriteAllText(filePath, Manifest);
            Expect("Fixture.App", "2.0", Manifest, false);
            // A replaced source index invalidates previously verified bytes even when those
            // bytes and their old versionData are still in the user's cache.
            var original = File.ReadAllBytes(db);
            var changed = original.ToArray();
            var offset = changed.AsSpan().IndexOf(Convert.FromHexString("ac0522e04a9a926f4711ab6a534efb35582599c32498f1a330c6eeb1295eb70f"));
            if (offset < 0) throw new InvalidOperationException("Fixture index has no versionData digest.");
            changed[offset] ^= 1;
            File.WriteAllBytes(db, changed);
            Expect("Fixture.App", "2.0", null, true);
            // Replace the index and its authenticated version list between scan and preflight.
            // Old 2.0 bytes on disk cannot authorize a version which the new complete list omits.
            foreach (var (versionData, absent, rejected) in new[] {
                ("ClHlwBgAXQKGAAAAAAAAAIYAAAAAAAAARgAAAENLKw6zUjDUM+Aqc7Hi0lUog3AUFIoCrBRyE/My01KLS4r10/TdMitKSotS9R0LCvSBKvSNEpOSgcqKjUzNPKwUEikEXAA=", true, false), // 1.0 only
                ("ClHlwBgAhAKRAAAAAAAAAJEAAAAAAAAAUAAAAENLKw6zUjDUM+Aqc7Hi0lUog3AUFIoCrBRyE/My01KLS4r10/TdMitKSotS9R0LCvSBKvSNEpOSgcqKjUzNPKwUEikEQJurgVYb6RnUcgEA", false, false), // second, unrecognized record
                ("ClHlwBgAUgKHAAAAAAAAAIcAAAAAAAAARwAAAENLKw6zUjDUM+Aqc7Hi0lUog3AUFIoCrBRyE/My01KLS4r10/TdMitKSotS9R0LCvSBKvSNEpOSgcqKjUzNPKwUEikEXP8B", false, true), // authenticated invalid UTF-8
                (Convert.ToBase64String("unsupported compression"u8), false, false),
                ("ClHlwBgAhgIPAAAAAAAAAA8AAAAAAAAAEwAAAENLKw6zUjDSM+Aqc7FSiI7lAgAAAAAAAAAAAAAAAAAAAAAAAAAAAA==", false, false) }) // sV: 2.0
            {
                var replacement = Convert.FromBase64String(versionData);
                var digest = SHA256.HashData(replacement);
                digest.CopyTo(changed, offset);
                File.WriteAllBytes(db, changed);
                var path = pvd.Replace("ac0522e0", Convert.ToHexStringLower(digest)[..8], StringComparison.Ordinal);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, replacement);
                Expect("Fixture.App", "2.0", null, false, rejected, absent);
            }
            File.WriteAllBytes(db, []); // unavailable schema cannot certify a package withdrawal
            Expect("Fixture.App", "2.0", null, false);
            File.WriteAllBytes(db, original);
            Expect("Fixture.App", "2.0", Manifest, false);
            // The other package points to the very same, hash-valid bytes. The merged
            // identity still belongs to Fixture.App and must prevent a raw fallback.
            var otherIndex = original.ToArray();
            var idOffset = otherIndex.AsSpan().IndexOf("Fixture.App"u8);
            if (idOffset < 0) throw new InvalidOperationException("Fixture index has no package identifier.");
            "Another.App"u8.CopyTo(otherIndex.AsSpan(idOffset));
            File.WriteAllBytes(db, otherIndex);
            var otherPvd = pvd.Replace("Fixture.App", "Another.App", StringComparison.Ordinal);
            Directory.CreateDirectory(Path.GetDirectoryName(otherPvd)!);
            File.Copy(pvd, otherPvd);
            Expect("Another.App", "2.0", null, false, rejected: true);
            File.WriteAllBytes(db, original);
            var wrongVersion = Path.Combine(manifests, "manifests/f/Fixture/App/5.0/2abc");
            Directory.CreateDirectory(Path.GetDirectoryName(wrongVersion)!);
            File.WriteAllText(wrongVersion, Manifest);
            Expect("Fixture.App", "5.0", null, false, rejected: true);
            File.AppendAllText(filePath, "# changed");
            Expect("Fixture.App", "2.0", null, false, rejected: true);
            File.WriteAllText(filePath, Manifest);
            File.AppendAllText(pvd, "changed");
            Expect("Fixture.App", "2.0", null, false, rejected: true);
            Console.WriteLine("Native manifest cache: index, version data, path, identity and hashes verified.");

            void Expect(string id, string version, string? expected, bool allowPopulation, bool rejected = false, bool absent = false)
            {
                var actual = WinGetNativeManifestCache.ReadVerified(db, root.FullName, id, version, out var mayPopulate, out var actualRejected, out var actualAbsent);
                if (actual != expected || mayPopulate != allowPopulation || rejected != actualRejected || absent != actualAbsent)
                    throw new InvalidOperationException($"Unexpected native cache result for {id} {version}: manifest={actual is not null}, populate={mayPopulate}, rejected={actualRejected}, absent={actualAbsent}.");
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
