using UpdateCenter.Models;
using UpdateCenter.Services;
using System.Text.Json;

internal static class MsiIdentityTests
{
    private const string Code = "{11111111-1111-4111-8111-111111111111}";
    private const string Package = "{22222222-2222-4222-8222-222222222222}";
    private const string Other = "{33333333-3333-4333-8333-333333333333}";
    private const string Sid = "S-1-5-21-111-222-333-1001";
    private const string Local = @"ARP\Machine\X86\" + Code;
    private static MsiRegistrationEvidence Proof() => new(Code, 4, "", "1.0.0.0", "1033", Package);

    internal static async Task RunAsync()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root");
        var tests = new Func<Task>[] { SameProductUpgrade, WrongScopeOrCopy, AmbiguousOrUnavailableRegistration,
            NestedWindowsInstallerRequiresRegistration, ArchiveCannotBorrowBoundMsiRegistration,
            RegisteredMsiCannotBindExe, RegisteredMsiCannotDispatchExe,
            MsiDatabaseTests.ReadDatabaseOnly, NativeRemovalRows, NativeSequenceEffects, NativeAdvertisedVersion, DynamicMajorUpgrade, DynamicScopeFromMsi, ReviewedArduinoMajorUpgrade, Reviewed7ZipMsiPinsMachineContext, ChangedProductCodeStillNeedsTransition, LowerAndUnverifiableVersions, EvidenceDriftAfterConsent,
            ConsentContainsRegistration, LegacyCannotStripMsiProof, CancelledBeforeDispatch, PendingVerification,
            ReviewedNativeMsiRepresentations, UnreviewedProductCodeConflict, ReviewedProductCodeFromPayload,
            GameInputTransition, BoundedGameInputArchive, ManualInstallerReasons };
        var failures = 0;
        foreach (var test in tests)
            try { await test(); Console.WriteLine("PASS MSI " + test.Method.Name); }
            catch (Exception ex) { failures++; Console.WriteLine("FAIL MSI " + test.Method.Name + ": " + ex.Message); }
        Console.WriteLine($"MSI: {tests.Length - failures} PASS, {failures} FAIL; simulated dispatch only");
        Environment.ExitCode = failures == 0 ? 0 : 1;
    }

    private static async Task ManualInstallerReasons()
    {
        var fixture = new Fixture();
        var hash = new string('A', 64);
        var msi = fixture.Manifest.Replace(Code, Other);
        var zip = msi.Replace("InstallerType: wix", "InstallerType: zip\nNestedInstallerType: exe")
            .Replace("UpgradeBehavior: install", "UpgradeBehavior: uninstallPrevious")
            .Replace("target.msi", "tool.zip");
        async Task<string> Blocked(string manifest, string issue)
        {
            var item = fixture.Item();
            item.WinGetClientVersion = "v1.29.290";
            var reads = 0;
            Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(new ProcessResult(0, args[0] switch
                {
                    "--version" => item.WinGetClientVersion,
                    "list" => $"Fixture [Fixture.Msi]\nVersion: 1.0.0.0\nLocal Identifier: {Local}\nInstalled Scope: machine\nInstalled Architecture: x86\nInstaller Category: msi\n",
                    "show" => $"Found Fixture [Fixture.Msi]\nVersion: 2.0\nInstaller:\n  Installer Type: wix\n  Installer Url: https://example.org/target.msi\n  Installer SHA256: {hash}\n",
                    _ => throw new InvalidOperationException("Unexpected operation in diagnostic scan")
                }, ""));
            }
            var guard = new WinGetScopeGuard(Read, (_, _, _) => Task.FromResult<string?>(manifest), () => Sid,
                (_, _) => "machine", "x64", isAdministrator: () => false, readDisplayVersion: _ => "1.0.0.0",
                readCopyEvidence: _ => new WinGetCopyEvidence("1.0.0.0", MsiRegistration: Proof()),
                readPackageArchitecture: (registration, _) =>
                {
                    if (issue != "registration") return registration with { PackageArchitecture = "x86" };
                    MsiInspectionObservation.RegistrationMismatch(registration.ProductCode);
                    return registration;
                },
                readMsiPackage: async (_, digest, token) =>
                {
                    reads++;
                    await Task.Yield();
                    token.ThrowIfCancellationRequested();
                    MsiInspectionObservation.PackageBlocked(issue == "other" ? new string('B', 64) : digest, issue switch
                    {
                        "chainer" or "other" => MsiInspectionObservation.Block.Chainer,
                        "action" => MsiInspectionObservation.Block.ImmediateAction,
                        _ => MsiInspectionObservation.Block.None
                    });
                    return null;
                });
            var service = new WinGetManifestSafetyService((_, _, _) => Task.FromResult(
                new WinGetManifestSafetyService.ManifestInspection(WinGetManifestSafetyService.ParseUpgradeSafety(manifest),
                    0, "machine", manifest)), _ => guard, (_, _) => "machine", "x64", () => false);
            await service.ApplyAsync([item], default, Read);
            Check(!item.CanInstall && !item.IsSelected && item.WinGetBinding is null &&
                item.WinGetVerification is null && !item.CanInspectInstaller, "Diagnostic changed eligibility: " + issue);
            Check(reads == (manifest == msi && issue != "registration" ? 1 : 0), "Unexpected MSI read count: " + issue);
            return item.ResultDetails;
        }
        var results = await Task.WhenAll(Blocked(msi, "chainer"), Blocked(msi, "action"), Blocked(msi, "registration"),
            Blocked(msi, "other"), Blocked(msi, "missing"), Blocked(zip, "zip"),
            Blocked(zip.Replace("NestedInstallerType: exe", "NestedInstallerType: inno"), "unknown"));
        Check(results[0].Contains(LocalizationService.Text("collegato", "chained installer")) &&
            results[1].Contains(LocalizationService.Text("prima della rimozione", "before removal")) &&
            results[2].Contains(LocalizationService.Text("codice prodotto o la lingua", "product code or language")),
            "The exact MSI rejection was not shown.");
        Check(results[3] == results[4] && !results.Take(3).Contains(results[4]),
            "The reason leaked between different or unavailable MSI payloads.");
        Check(results[5].Contains("MSI") && results[5].Contains("EXE") && results[5].Contains("ZIP") &&
            !results[6].Contains("EXE"), "The archive warning did not follow the declared nested type.");
    }

    private static async Task GameInputTransition()
    {
        const string id = "Microsoft.GameInput";
        const string root = @"ARP\Machine\X64\";
        var old = new MsiRegistrationEvidence("{DE540882-68F6-4A5E-888D-7E7902BB4CE7}", 4, "", "4.0.306.0", "1033",
            "{BD5A44F9-7DB8-4114-8A42-36F7B0AD29C6}");
        var target = new MsiRegistrationEvidence("{75831374-AAC5-4E2A-8399-53F033E7B448}", 4, "", "4.1.327.0", "1033",
            "{7F4006D5-D2D3-4758-9A59-57EA7FB85FF2}");
        var manifest = """
            AppsAndFeaturesEntries:
            - ProductCode: '{75831374-AAC5-4E2A-8399-53F033E7B448}'
              UpgradeCode: '{37042BD3-CED5-451B-818A-3E9454BDF060}'
            ElevationRequirement: elevatesSelf
            InstallationMetadata:
              DefaultInstallLocation: '%ProgramFiles%\Microsoft GameInput'
            InstallerType: zip
            ManifestType: merged
            ManifestVersion: 1.28.0
            NestedInstallerFiles:
            - RelativeFilePath: redist\GameInputRedist.msi
            NestedInstallerType: wix
            PackageIdentifier: Microsoft.GameInput
            PackageVersion: 4.1.327
            ProductCode: '{75831374-AAC5-4E2A-8399-53F033E7B448}'
            ReleaseDate: 2026-12-16
            Scope: machine
            Installers:
            - Architecture: x64
              InstallerSha256: 356BCE505E679284497F78B72C675AE69B766562651FC6B35E05DCC454ECCC95
              InstallerUrl: https://globalcdn.nuget.org/packages/microsoft.gameinput.4.1.327.nupkg
            """.Replace("\r\n", "\n") + "\n";
        var recipe = WinGetInstallerMetadata.Parse(manifest)!.Installers.Single();
        var catalogHash = recipe.Hash;
        var current = manifest;
        var occupied = "";
        var archiveOk = true;
        var installed = old;
        var sid = Sid;
        var patched = false;
        var patchOnGlobalList = false;
        var showCount = 0;
        Action? onSecondShow = null;
        var item = new UpdateItem { Id = id, Name = "Microsoft GameInput", Kind = UpdateKind.Software, Source = "winget",
            InstalledVersion = old.ProductVersion, AvailableVersion = "4.1.327", WinGetClientVersion = WinGetScopeGuard.ReviewedClient130310 };
        WinGetCopyEvidence? Copy(string local) => local == root + installed.ProductCode
            ? new(installed.ProductVersion, MsiRegistration: installed) : null;
        Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            token.ThrowIfCancellationRequested();
            if (args[0] == "show" && ++showCount == 2) onSecondShow?.Invoke();
            if (patchOnGlobalList && args[0] == "list" && !args.Contains("--scope")) patched = true;
            return Task.FromResult(new ProcessResult(0, args[0] switch
            {
                "--version" => item.WinGetClientVersion,
                "show" when args.Contains("wix") && args.Contains("machine") && args.Contains("x64") =>
                    $"Found Microsoft GameInput [{id}]\nVersion: 4.1.327\nInstaller:\n  Installer Type: wix (zip)\n  Installer Url: {recipe.Url}\n  Installer SHA256: {catalogHash}\n",
                "list" when args.Contains("--details") =>
                    $"Microsoft GameInput [{id}]\nVersion: {installed.ProductVersion}\nLocal Identifier: {root}{installed.ProductCode}\nInstalled Scope: machine\nInstaller Category: msi\n",
                _ => throw new InvalidOperationException("Unexpected operation in GameInput test.")
            }, ""));
        }
        var guard = new WinGetScopeGuard(Read, (_, _, _) => Task.FromResult<string?>(current), () => sid, (_, _) => "machine",
            "x64", windowsVersion: new Version(10, 0, 22631), isAdministrator: () => false, readCopyEvidence: Copy,
            registrationExists: key => Copy(key) is not null,
            matchesMsiFamily: (family, present, absent, other) => family == recipe.MappingUpgradeCode &&
                installed.ProductCode == present && installed.ProductCode != absent && family != occupied && other != occupied,
            readPackageArchitecture: (registration, unpatched) => unpatched && !patched ? registration with { PackageArchitecture = "x64" } : registration,
            verifyGameInputArchive: _ => Task.FromResult(archiveOk));
        var safety = new WinGetManifestSafetyService((_, _, _) => Task.FromResult(new WinGetManifestSafetyService.ManifestInspection(
            WinGetUpgradeSafety.Unknown, 0, "machine", manifest)), _ => guard, (_, _) => "machine", "x64", () => false);
        await safety.ApplyAsync([item], default, Read);
        Check(item.CanInstall && item.RequiresRiskConfirmation && !item.IsSelected && item.WinGetBinding?.MsiMajorUpgrade is { } transition &&
            transition.PayloadSha256 == recipe.Hash && transition.TargetPackageCode == target.PackageCode &&
            !HeadlessScanService.Map(item).CanInstall, "Expected local GameInput removal consent and the approved target package proof.");
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        var args = WinGetService.BuildOperationArguments(plan, silent: false);
        Check(args.Contains("--silent") && args.Contains("wix") && args.Contains("machine") && args.Contains("x64") &&
            !args.Contains("zip") && !args.Contains("--force") && await guard.ValidateAsync(plan) is null &&
            await guard.SingleDispatchStillCurrentAsync(plan, default), "GameInput did not reach the exact guarded dispatch.");
        var metadata = WinGetInstallerMetadata.Parse(manifest)!;
        Check(!WinGetScopeGuard.AssessRequirements(metadata, id, "4.1.327", "x64", "machine", item.WinGetBinding, new Version(10, 0, 17763)).CanContinue &&
            !WinGetScopeGuard.AssessRequirements(metadata, id, "4.1.327", "arm64", "machine", item.WinGetBinding).CanContinue,
            "GameInput ignored the reviewed MSI launch condition or the native architecture.");
        async Task RejectDuringLastShow(Action change, string reason)
        {
            showCount = 0;
            onSecondShow = change;
            var allowed = await guard.SingleDispatchStillCurrentAsync(plan, default);
            Check(showCount == 2 && !allowed, "GameInput ignored a change during the last catalog query: " + reason);
            onSecondShow = null;
            sid = Sid;
            installed = old;
            occupied = "";
            patched = false;
        }
        await RejectDuringLastShow(() => sid = "S-1-5-21-111-222-333-1002", "account");
        await RejectDuringLastShow(() => installed = old with { PackageCode = Package }, "package code");
        await RejectDuringLastShow(() => patched = true, "source patch");
        foreach (var family in new[] { recipe.MappingUpgradeCode, "{C1CEE75D-DB06-65B1-DFE3-EF588A5C3468}", "{EB53D3A0-F53C-50FF-BB3B-13C5B310D4DA}" })
        {
            await RejectDuringLastShow(() => occupied = family, "competing registration in " + family);
            occupied = family;
            Check(await guard.ValidateAsync(plan) is not null && !await guard.SingleDispatchStillCurrentAsync(plan, default),
                "GameInput would affect another installed family.");
            occupied = "";
        }
        foreach (var invalid in new[] { manifest.Replace("GameInputRedist.msi", "Other.msi"), manifest.Replace("zip", "wix"),
            manifest.Replace("4.1.327", "4.1.328"), manifest.Replace("Scope: machine", "Scope: user"),
            manifest.Replace("redist\\GameInputRedist.msi", "redist\\GameInputRedist.msi\n- RelativeFilePath: Other.msi") })
        {
            current = invalid;
            Check(await guard.PrepareAsync(item, invalid, default) is null && !await guard.SingleDispatchStillCurrentAsync(plan, default),
                "A changed or ambiguous archive reused the reviewed recipe.");
        }
        current = manifest;
        archiveOk = false;
        Check(await guard.PrepareAsync(item, manifest, default) is null && !await guard.SingleDispatchStillCurrentAsync(plan, default),
            "Unverified GameInput payload reached dispatch.");
        archiveOk = true;
        catalogHash = new string('B', 64);
        Check(!await guard.SingleDispatchStillCurrentAsync(plan, default), "Catalog drift ignored.");
        catalogHash = recipe.Hash;
        installed = old with { PackageCode = Package };
        Check(!await guard.SingleDispatchStillCurrentAsync(plan, default), "Unexpected old package admitted.");
        installed = old;
        Check(!(await guard.VerifyAsync(plan)).Verified, "An early successful exit was treated as a completed upgrade.");
        installed = target;
        Check((await guard.VerifyAsync(plan)).Verified, "Expected proof of the target registration.");
        patchOnGlobalList = true;
        Check(!(await guard.VerifyAsync(plan)).Verified && patched, "A target patched during the last WinGet lookup was accepted.");
        patchOnGlobalList = patched = false;
        installed = target with { PackageCode = Package };
        Check(!(await guard.VerifyAsync(plan)).Verified, "Another MSI with the same version was accepted.");
    }

    private static async Task BoundedGameInputArchive()
    {
        const string name = "redist/GameInputRedist.msi";
        var payload = new byte[3_694_592];
        async Task<string?> Inspect(string? other, CancellationToken token = default)
        {
            using var stream = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = zip.CreateEntry(name);
                entry.ExternalAttributes = 0;
                using (var writer = entry.Open()) writer.Write(payload);
                if (other is not null) zip.CreateEntry(other).ExternalAttributes = 0;
            }
            stream.Position = 0;
            return await GameInputArchive.HashInnerMsiAsync(stream, token);
        }
        Check(await Inspect(null) == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)),
            "Incorrect digest of the sole nested MSI.");
        foreach (var invalid in new[] { name, name.ToUpperInvariant(), "redist/other.msi", "../evil", @"redist\other", "dir/file:stream" })
            Check(await Inspect(invalid) is null, "Unsafe ZIP structure accepted.");
        try { await Inspect(null, new CancellationToken(true)); throw new InvalidOperationException("Cancellation ignored."); }
        catch (OperationCanceledException) { }
    }

    private static async Task ReviewedNativeMsiRepresentations()
    {
        foreach (var (id, installed, target) in new[] { ("ArduinoSA.CLI", "1.5.1", "1.6.0"),
            ("GitHub.cli", "2.104.0", "2.105.0"), ("7zip.7zip", "26.02", "26.06") })
        {
            var assembly = typeof(MsiIdentityTests).Assembly;
            using var fixture = new StreamReader(assembly.GetManifestResourceStream(
                assembly.GetManifestResourceNames().Single(x => x.EndsWith($"MsiNative.{id}.yaml", StringComparison.Ordinal)))!);
            var manifest = await fixture.ReadToEndAsync();
            var msi = WinGetInstallerMetadata.Parse(manifest)!.DispatchRecipes("machine", "wix", "x64").Single();
            var local = @"ARP\Machine\X64\" + Code;
            var item = new UpdateItem { Id = id, Name = id, Source = "winget", Kind = UpdateKind.Software,
                InstalledVersion = installed, AvailableVersion = target, WinGetClientVersion = "v1.29.290" };
            var guard = new WinGetScopeGuard((args, _, _) => Task.FromResult(new ProcessResult(0, args[0] switch
            {
                "--version" => item.WinGetClientVersion,
                "show" => $"Found {id} [{id}]\nVersion: {target}\nInstaller:\n  Installer Type: wix\n  Installer Url: {msi.Url}\n  Installer SHA256: {msi.Hash}\n",
                _ => $"{id} [{id}]\nVersion: {installed}\nLocal Identifier: {local}\nInstalled Scope: machine\nInstalled Architecture: x64\nInstaller Category: msi\n"
            }, "")), (_, _, _) => Task.FromResult<string?>(manifest), () => Sid, (_, _) => "machine", "x64",
                isAdministrator: () => false, readCopyEvidence: key => key == local ?
                    new(installed, MsiRegistration: new(Code, 4, "", installed, "1033", Package)) : null,
                registrationExists: key => key == local, matchesMsiFamily: (_, _, _, _) => true);
            var binding = await guard.PrepareAsync(item, manifest, default);
            Check(binding?.MsiMajorUpgrade is not null &&
                binding.ManifestSha256 == WinGetScopeGuard.Digest(manifest) && binding.MsiMajorUpgrade.PayloadSha256 == msi.Hash,
                $"The reviewed native {id} receipt required a second MSI payload inspection or failed to bind consent.");
            var altered = manifest.Replace("Installers:", "InstallerSwitches:\n  Upgrade: /example\nInstallers:");
            Check(await guard.PrepareAsync(item, altered, default) is null, $"Changed {id} command borrowed a reviewed receipt.");
        }
    }

    private static Task NativeRemovalRows()
    {
        var row = new MsiUpgradeRule(Other, "1.0", "2.0", "1033,1040", 256, null, "OLD_PRODUCTS");
        Check(row.Removes(Proof()), "Native upgrade rule did not include its lower version bound.");
        foreach (var refused in new[] {
            row with { Attributes = 0 }, row with { Attributes = 258 }, row with { Attributes = 260 },
            row with { Attributes = 1280 }, row with { Remove = "" }, row with { Remove = "[FEATURE]" },
            row with { Maximum = "1.0" }, row with { Minimum = "0.300.0" }, row with { Languages = "unknown" } })
            Check(!refused.Removes(Proof()), "Unproven native removal rule passed: " + refused);
        Check((row with { Attributes = 768, Maximum = "1.0.0.5" }).Removes(Proof()), "Inclusive MSI upper bound ignores the fourth field.");
        return Task.CompletedTask;
    }

    private static Task NativeAdvertisedVersion()
    {
        var recipe = new WinGetInstallerVariant("x86", "machine", "msi", "", "", "", Code, "", "", "", [], [], "",
            DisplayVersion: "3.15.2150.0", MappingProductCode: Code, HasVersionMapping: true);
        Check(MsiPackageFacts.MatchesAdvertisedVersion(recipe, "3.15.2", Code, "3.15.2150.0"), "Mapped MSI version.");
        Check(!MsiPackageFacts.MatchesAdvertisedVersion(recipe with { MappingProductCode = Other }, "3.15.2", Code, "3.15.2150.0"),
            "A different product borrowed an MSI display version mapping.");
        Check(!MsiPackageFacts.MatchesAdvertisedVersion(recipe, "3.15.2", Code, "3.15.2"), "Ignored contradictory display version.");
        return Task.CompletedTask;
    }

    private static Task NativeSequenceEffects()
    {
        HashSet<string> sensitive = ["ALLUSERS", "OLD"];
        Check(MsiPackageReader.ChangesRemovalProof(1, "DLL", true, sensitive), "An immediate DLL can alter OLD.");
        Check(MsiPackageReader.ChangesRemovalProof(307, "ALLUSERS", true, sensitive), "Context can be overwritten.");
        Check(MsiPackageReader.ChangesRemovalProof(7, "OtherMSI", false, sensitive), "Unexpected nested installer.");
        Check(!MsiPackageReader.ChangesRemovalProof(3073, "DLL", true, sensitive), "Deferred actions have no writable session properties.");
        Check(!MsiPackageReader.ChangesRemovalProof(51, "LOGFILE", true, sensitive), "Independent property setter.");
        return Task.CompletedTask;
    }

    private static Task DynamicMajorUpgrade() => ExerciseMajorUpgrade(useNativeRules: true);
    private static Task DynamicScopeFromMsi() => ExerciseMajorUpgrade(useNativeRules: true, omittedScope: true);
    private static Task ReviewedArduinoMajorUpgrade() => ExerciseMajorUpgrade(useNativeRules: false);

    private static Task UnreviewedProductCodeConflict() => ExerciseMajorUpgrade(useNativeRules: true, staleCode: true);

    private static async Task ReviewedProductCodeFromPayload()
    {
        const string id = "OneWare.OneWareStudio";
        const string sourceCode = "{E517439E-1B6C-46FD-9AF1-6C4DE5B04D8C}";
        const string targetCode = "{A2B2C912-2F5A-4A42-A0E6-D380E6D21724}";
        const string family = "{5A012316-D68C-4FB9-94F3-BB504A21B77C}";
        const string root = @"ARP\Machine\X64\";
        var assembly = typeof(MsiIdentityTests).Assembly;
        using var input = new StreamReader(assembly.GetManifestResourceStream(
            assembly.GetManifestResourceNames().Single(x => x.EndsWith("MsiMajor.OneWare.OneWareStudio.yaml")))!);
        var manifest = await input.ReadToEndAsync();
        var recipe = WinGetInstallerMetadata.Parse(manifest)!.DispatchRecipes("machine", "wix", "x64").Single();
        var old = new MsiRegistrationEvidence(sourceCode, 4, "", "1.0.23.0", "1033", "{7813374E-B7C8-4DDD-9194-57D852401A46}", "x64");
        var target = new MsiRegistrationEvidence(targetCode, 4, "", "1.0.48.0", "1033", "{1247816A-56BA-4191-918B-5479495694D6}", "x64");
        bool upgraded = false, unique = true;
        var listAfterUpgrade = new ProcessResult(unchecked((int)0x8A150014), "", "");
        var item = new UpdateItem { Id = id, Name = "OneWare Studio", Kind = UpdateKind.Software, Source = "winget",
            InstalledVersion = old.ProductVersion, AvailableVersion = "1.0.48", WinGetClientVersion = WinGetScopeGuard.ReviewedClient };
        WinGetCopyEvidence? Copy(string local)
        {
            var product = upgraded ? target : old;
            return local == root + product.ProductCode ? new(product.ProductVersion, MsiRegistration: product) : null;
        }
        var guard = new WinGetScopeGuard((args, _, _) => Task.FromResult(upgraded && args[0] == "list" ? listAfterUpgrade : new ProcessResult(0, args[0] switch {
            "--version" => item.WinGetClientVersion,
            "show" => $"Found OneWare Studio [{id}]\nVersion: 1.0.48\nInstaller:\n  Installer Type: wix\n  Installer Url: {recipe.Url}\n  Installer SHA256: {recipe.Hash}\n",
            _ => $"OneWare Studio [{id}]\nVersion: 1.0.23.0\nLocal Identifier: {root}{sourceCode}\nInstalled Scope: machine\nInstalled Architecture: x64\nInstaller Category: msi\n"
        }, "")), (_, _, _) => Task.FromResult<string?>(manifest), () => Sid, (_, _) => "machine", "x64",
            isAdministrator: () => false, readCopyEvidence: Copy, registrationExists: key => Copy(key) != null,
            matchesMsiFamily: (code, present, absent, other) => unique && code == family && other == "" &&
                present == (upgraded ? targetCode : sourceCode) && absent == (upgraded ? sourceCode : targetCode));
        item.WinGetBinding = await guard.PrepareAsync(item, manifest, default);
        Check(item.WinGetBinding?.MsiMajorUpgrade?.TargetProductCode == targetCode, "Reviewed payload must supply the actual MSI identity.");
        item.RemovalManifestSha256 = item.WinGetBinding!.ManifestSha256;
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        Check(await guard.ValidateAsync(plan) is null, "The approved source registration failed preflight.");
        var command = WinGetService.BuildOperationArguments(plan, silent: false);
        Check(command.Contains("--silent") && !command.Contains("--interactive"), "The reviewed execute sequence requires silent dispatch.");
        unique = false;
        Check(await guard.ValidateAsync(plan) is not null, "A second family member must stop dispatch.");
        unique = true;
        var original = old;
        old = old with { PackageCode = Package };
        Check(await guard.PrepareAsync(item, manifest, default) is null, "An unreviewed source package was admitted.");
        old = original;
        Check(!(await guard.VerifyAsync(plan)).Verified, "The old registration was reported as an upgrade.");
        upgraded = true;
        Check((await guard.VerifyAsync(plan)).Verified, "Exact native replacement was not verified.");
        foreach (var response in new[] { new ProcessResult(0, "", ""), new ProcessResult(1, "", "Source unavailable"),
            new ProcessResult(unchecked((int)0x8A150016), "", ""),
            new ProcessResult(0, $"OneWare Studio [{id}]\nVersion: 1.0.48\nLocal Identifier: {root}{Other}\nInstalled Scope: machine\nInstalled Architecture: x64\nInstaller Category: msi\n", "") })
        {
            listAfterUpgrade = response;
            Check(!(await guard.VerifyAsync(plan)).Verified, "An ambiguous, unavailable or conflicting identity passed verification.");
        }
        listAfterUpgrade = new(unchecked((int)0x8A150014), "", "");
        target = target with { PackageCode = Package };
        Check(!(await guard.VerifyAsync(plan)).Verified, "A different MSI package was reported as the reviewed target.");
    }

    private static async Task ExerciseMajorUpgrade(bool useNativeRules, bool omittedScope = false, bool staleCode = false)
    {
        const string oldProduct = "{3F00811F-1F52-4247-B739-4C5568850FA8}";
        const string targetProduct = "{7D561C01-58C7-4C5B-ADE0-A1004F13FBB1}";
        const string family = "{96AEA20C-2FB2-431D-87A4-D7A6E57F70B7}";
        const string oldLocal = @"ARP\Machine\X64\" + oldProduct;
        const string targetLocal = @"ARP\Machine\X64\" + targetProduct;
        var id = useNativeRules ? "Example.NewPackage" : "ArduinoSA.CLI";
        var assembly = typeof(MsiIdentityTests).Assembly;
        using var reader = new StreamReader(assembly.GetManifestResourceStream(
            assembly.GetManifestResourceNames().Single(x => x.EndsWith("MsiMajor.ArduinoSA.CLI.yaml", StringComparison.Ordinal)))!);
        var reviewed = (await reader.ReadToEndAsync()).Replace("ArduinoSA.CLI", id);
        if (omittedScope) reviewed = reviewed.Replace("Scope: machine", "");
        if (staleCode)
        {
            var start = reviewed.IndexOf("AppsAndFeaturesEntries:", StringComparison.Ordinal);
            var end = reviewed.IndexOf("InstallationMetadata:", start, StringComparison.Ordinal);
            reviewed = reviewed.Remove(start, end - start).Replace(targetProduct, Other);
        }
        var currentManifest = reviewed;
        var targetFacts = new MsiPackageFacts(targetProduct, "{1ECE5E3E-BC49-4DC7-99A5-55A2D5E7E049}", family,
            "1.6.0", "1033", "x64", "1", "OLDER", [new(family, null, "1.6.0", null, 0, null, "OLDER")]);
        var observedHash = "FE89BCFBBFE30A9F179CB6FD0FB4A9EBD2FB6D1F57348D8F7C37E8C16C6118B6";
        var completed = false;
        var familyUnique = true;
        var cachedArchitecture = "x64";
        var before = new WinGetCopyEvidence("1.5.1", MsiRegistration: new(oldProduct, 4, "", "1.5.1", "1033", Package));
        var after = new WinGetCopyEvidence("1.6.0", MsiRegistration: new(targetProduct, 4, "", "1.6.0", "1033",
            "{1ECE5E3E-BC49-4DC7-99A5-55A2D5E7E049}", useNativeRules ? "x64" : ""));
        WinGetCopyEvidence? ReadCopy(string key) => completed ? key == targetLocal ? after : null : key == oldLocal ? before : null;
        var item = new UpdateItem { Id = id, Name = "Arduino CLI", Kind = UpdateKind.Software, Source = "winget",
            InstalledVersion = "1.5.1", AvailableVersion = "1.6.0", WinGetClientVersion = "v1.29.290" };
        var guard = new WinGetScopeGuard((args, _, _) => Task.FromResult(new ProcessResult(0, args[0] switch
        {
            "--version" => "v1.29.290",
            "show" => $"Found Arduino CLI [{id}]\nVersion: 1.6.0\nInstaller:\n  Installer Type: wix\n  Installer Url: https://github.com/arduino/arduino-cli/releases/download/v1.6.0/arduino-cli_1.6.0_Windows_64bit.msi\n  Installer SHA256: {observedHash}\n",
            _ => $"Arduino CLI [{id}]\nVersion: {(completed ? "1.6.0" : "1.5.1")}\nLocal Identifier: {(completed ? targetLocal : oldLocal)}\nInstalled Scope: machine\nInstalled Architecture: x64\nInstaller Category: msi\n"
        }, "")),
            (_, _, _) => Task.FromResult<string?>(currentManifest), () => Sid, (_, _) => "machine", "x64",
            isAdministrator: () => false, readDisplayVersion: key => ReadCopy(key)?.DisplayVersion, readCopyEvidence: ReadCopy,
            registrationExists: key => ReadCopy(key) is not null,
            matchesMsiFamily: (upgrade, expected, absent, competing) => familyUnique && upgrade == family && competing == "" &&
                expected == (completed ? targetProduct : oldProduct) && absent == (completed ? oldProduct : targetProduct),
            readMsiPackage: useNativeRules ? (_, hash, _) => Task.FromResult<MsiPackageFacts?>(hash == observedHash ? targetFacts : null) : null,
            readPackageArchitecture: (registration, _) => registration with { PackageArchitecture = cachedArchitecture });
        item.WinGetBinding = await guard.PrepareAsync(item, reviewed, default);
        if (staleCode)
        {
            Check(item.WinGetBinding is null, "An unreviewed disagreement with the catalog was accepted.");
            return;
        }
        Check(item.WinGetBinding?.Safety == WinGetUpgradeSafety.RemovesPreviousVersion.ToString(),
            "The exact replacement must become eligible with individual removal consent.");
        if (useNativeRules) Check(item.WinGetBinding?.MsiMajorUpgrade?.TargetPackageCode == targetFacts.PackageCode, "Native receipt not bound.");
        Check(WinGetService.ValidateTarget(ElevatedUpdateRunner.ToPlanItem(item)) is not null,
            "The removal acknowledgement must match the major upgrade.");
        item.RemovalManifestSha256 = item.WinGetBinding!.ManifestSha256;
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        Check(await guard.ValidateAsync(plan) is null, "The approved Arduino MSI recipe failed preflight.");
        if (useNativeRules)
        {
            // A plain ARP/MSI read has no package architecture. Only the cached
            // Windows Installer database supplies it, also at the final check.
            Check(await guard.SingleDispatchStillCurrentAsync(plan, default), "A stable MSI lost its cached architecture at dispatch.");
            foreach (var changed in new[] { "x86", "" })
            {
                cachedArchitecture = changed;
                Check(!await guard.SingleDispatchStillCurrentAsync(plan, default), "Missing or changed MSI architecture accepted.");
            }
            cachedArchitecture = "x64";
        }
        var dispatched = 0;
        Task<ProcessResult> Dispatch(IReadOnlyList<string> args, CancellationToken _, TimeSpan timeout)
        {
            dispatched++;
            Check(args.Contains("--installer-type") && args.Contains("wix") && args.Contains("--scope") &&
                args.Contains("machine") && args.Contains("--architecture") && args.Contains("x64") &&
                !args.Contains("--custom") && !args.Contains("--uninstall-previous"), "Unbound dispatch or unapproved installer option.");
            return Task.FromResult(new ProcessResult(0, "", ""));
        }
        Check(WinGetService.Upgrade(plan, true, Dispatch, guard).Success && dispatched == 1, "Reviewed MSI was not dispatched.");
        familyUnique = false;
        Check(!await guard.SingleDispatchStillCurrentAsync(plan, default), "A second related product appeared after preflight.");
        Check(WinGetService.Upgrade(plan, true, Dispatch, guard).PreflightRejected && dispatched == 1, "A second related product was ignored.");
        familyUnique = true;
        observedHash = new string('0', 64);
        Check(WinGetService.Upgrade(plan, true, Dispatch, guard).PreflightRejected && dispatched == 1, "The installer hash in WinGet drifted after consent.");
        observedHash = item.WinGetBinding.MsiMajorUpgrade!.PayloadSha256;
        currentManifest = reviewed + "\n# changed after consent";
        Check(WinGetService.Upgrade(plan, true, Dispatch, guard).PreflightRejected && dispatched == 1, "A changed manifest reached dispatch.");
        currentManifest = reviewed;
        Check(!(await guard.VerifyAsync(plan)).Verified, "The source registration was treated as an updated target.");
        completed = true;
        Check((await guard.VerifyAsync(plan)).Verified, "The exact replacement registration was not verified.");
        after = after with { MsiRegistration = after.MsiRegistration! with { PackageCode = Package } };
        Check(!(await guard.VerifyAsync(plan)).Verified, "An unreviewed target package code was reported as success.");
    }
    private static async Task Reviewed7ZipMsiPinsMachineContext()
    {
        const string old = "{23170F69-40C1-2702-2602-000001000000}";
        const string local = @"ARP\Machine\X64\" + old;
        const string id = "7zip.7zip";
        var assembly = typeof(MsiIdentityTests).Assembly;
        using var reader = new StreamReader(assembly.GetManifestResourceStream(
            assembly.GetManifestResourceNames().Single(x => x.EndsWith("MsiMajor.7zip.yaml", StringComparison.Ordinal)))!);
        var manifest = await reader.ReadToEndAsync();
        var version = "26.02.00.0";
        var item = new UpdateItem { Id = id, Name = "7-Zip 26.02 (x64)", Source = "winget", Kind = UpdateKind.Software,
            InstalledVersion = "26.02", AvailableVersion = "26.06", WinGetClientVersion = "v1.29.290" };
        var guard = new WinGetScopeGuard((args, _, _) => Task.FromResult(new ProcessResult(0, args[0] switch
        {
            "--version" => "v1.29.290",
            "show" => $"Found 7-Zip [{id}]\nVersion: 26.06\nInstaller:\n  Installer Type: wix\n  Installer Url: https://github.com/ip7z/7zip/releases/download/26.06/7z2606-x64.msi\n  Installer SHA256: 6DC822569E777D9A3ECD5FFCBC22B55600AF87E6C5D9810A64E8566CF5A4AF9F\n",
            _ => $"{item.Name} [{id}]\nVersion: {item.InstalledVersion}\nLocal Identifier: {local}\nInstalled Scope: machine\nInstalled Architecture: x64\nInstaller Category: msi\n"
        }, "")),
            (_, _, _) => Task.FromResult<string?>(manifest), () => Sid, (_, _) => "machine", "x64",
            isAdministrator: () => false, readDisplayVersion: _ => version,
            readCopyEvidence: key => key == local ? new(version, MsiRegistration: new(old, 4, "", version, "1033", Package)) : null,
            registrationExists: key => key == local, matchesMsiFamily: (family, source, target, extra) =>
                family == "{23170F69-40C1-2702-0000-000004000000}" && source == old &&
                target == "{23170F69-40C1-2702-2606-000001000000}" && extra == "");
        item.WinGetBinding = await guard.PrepareAsync(item, manifest, default);
        Check(item.WinGetBinding is not null, "Expected an exact machine MSI transition for 7-Zip 26.02.");
        item.RemovalManifestSha256 = item.WinGetBinding!.ManifestSha256;
        string[] arguments = [];
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        var result = WinGetService.Upgrade(plan, true, (args, _, _) => {
            arguments = args.ToArray(); return Task.FromResult(new ProcessResult(0, "", "")); }, guard);
        var custom = Array.IndexOf(arguments, "--custom");
        Check(result.Success && custom >= 0 && custom + 1 < arguments.Length && arguments[custom + 1] == "ALLUSERS=1" &&
            arguments.Count(x => x == "--custom") == 1 && !arguments.Contains("--override"), "7-Zip machine context not pinned.");
        item.WinGetBinding = null;
        foreach (var outside in new[] { "4.37.0", "26.06.0" })
        {
            version = outside;
            item = new UpdateItem { Id = id, Name = item.Name, Source = "winget", Kind = UpdateKind.Software,
                InstalledVersion = outside, AvailableVersion = "26.06", WinGetClientVersion = "v1.29.290" };
            Check(await guard.PrepareAsync(item, manifest, default) is null, "7-Zip admitted a version outside its MSI Upgrade table.");
        }
    }
    private static Task NestedWindowsInstallerRequiresRegistration()
    {
        // GameInput 4.1.314 is packaged as a ZIP containing a WiX MSI with a new ProductCode.
        foreach (var nestedType in new[] { "wix", "msi" })
        {
            var manifest = $$"""
                PackageIdentifier: Microsoft.GameInput
                PackageVersion: 4.1.314
                InstallerType: zip
                NestedInstallerType: {{nestedType}}
                Scope: machine
                ProductCode: '{AD3B7A9F-628D-4472-A9C2-5D2495CE8441}'
                ElevationRequirement: elevatesSelf
                Installers:
                - Architecture: x64
                  InstallerUrl: https://example.invalid/gameinput.nupkg
                  InstallerSha256: 3C5D5700A210DE289E9F02E2A1CB98848F32B981A5C22F7687A692F762A6CD26
                """;
            var assessment = WinGetScopeGuard.AssessRequirements(WinGetInstallerMetadata.Parse(manifest),
                "Microsoft.GameInput", "4.1.314", "x64", "machine");
            Check(!assessment.CanContinue && assessment.State == WinGetRequirementState.ManualRequired,
                "Packaging Windows Installer in a ZIP bypassed the registration and product transition guard.");
        }
        return Task.CompletedTask;
    }

    private static async Task RegisteredMsiCannotBindExe()
    {
        var f = new Fixture();
        f.Manifest = f.Manifest.Replace("InstallerType: wix", "InstallerType: exe");
        var item = f.Item();
        item.WinGetClientVersion = "v1.29.290";
        Check(await f.Guard().PrepareAsync(item, f.Manifest, default) is null,
            "Matching an ARP key granted an executable permission to update a registered MSI.");
    }

    private static async Task ArchiveCannotBorrowBoundMsiRegistration()
    {
        foreach (var declaration in new[] { "  NestedInstallerType: wix\n", "" })
        {
            var f = new Fixture();
            f.Manifest += "- Architecture: neutral\n  InstallerType: zip\n" + declaration +
                "  InstallerUrl: https://example.invalid/bundle.zip\n  InstallerSha256: " + new string('B', 64) + "\n";
            var item = f.Item();
            item.WinGetClientVersion = "v1.29.290";
            item.WinGetBinding = await f.Guard().PrepareAsync(item, f.Manifest, default);
            var assessment = WinGetScopeGuard.AssessRequirements(WinGetInstallerMetadata.Parse(f.Manifest),
                item.Id, item.AvailableVersion, "x64", "machine", item.WinGetBinding);
            Check(!assessment.CanContinue, "A competing archive inherited a direct installer's MSI registration proof.");
            var result = WinGetService.Upgrade(ElevatedUpdateRunner.ToPlanItem(item), true, f.Dispatch, f.Guard());
            Check(result.PreflightRejected && f.Dispatches == 0, "An archive competed with the bound direct MSI installer.");
        }
    }

    private static Task RegisteredMsiCannotDispatchExe()
    {
        var f = new Fixture();
        f.Manifest = f.Manifest.Replace("InstallerType: wix", "InstallerType: exe");
        var item = f.Item();
        item.WinGetClientVersion = "v1.29.290";
        var result = WinGetService.Upgrade(ElevatedUpdateRunner.ToPlanItem(item), true, f.Dispatch, f.Guard());
        Check(result.PreflightRejected && f.Dispatches == 0,
            "An unbound executable reached dispatch for a registered MSI installation.");
        return Task.CompletedTask;
    }

    private static async Task SameProductUpgrade()
    {
        var f = new Fixture(); var plan = await f.Prepare();
        Check(plan.WinGetBinding?.CopyEvidence?.MsiRegistration == Proof(), "Native proof not frozen");
        var result = WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard());
        Check(result.Success && f.Dispatches == 1 && f.Arguments.Contains("--scope") && f.Arguments.Contains("machine") &&
            f.Arguments.Contains("--installer-type") && f.Arguments.Contains("wix"), "Valid existing same-product path changed");
    }

    private static async Task WrongScopeOrCopy()
    {
        foreach (var evidence in new[] { Proof() with { Context = 2, UserSid = Sid }, Proof() with { ProductCode = Other } })
        {
            var f = new Fixture { Evidence = evidence };
            Check(await f.Guard().PrepareAsync(f.Item(), f.Manifest, default) is null, "Wrong scope/copy bound");
            Check(MsiRegistrationReader.Resolve(Local, "1.0.0.0", Sid, [evidence]) is null, "ARP overrode native scope/copy");
        }
        var user = Proof() with { Context = 2, UserSid = Sid };
        Check(MsiRegistrationReader.Resolve(Local.Replace("Machine", "User"), "1.0.0.0", Sid, [user]) == user, "Valid user context rejected");
        Check(MsiRegistrationReader.Resolve(Local.Replace("Machine", "User"), "1.0.0.0", Sid + "9", [user]) is null, "Other user accepted");
    }

    private static Task AmbiguousOrUnavailableRegistration()
    {
        foreach (var rows in new MsiRegistrationEvidence[]?[] { null, [], [Proof(), Proof()], [Proof() with { Context = 0 }],
            [Proof() with { Language = "" }], [Proof() with { PackageCode = "unknown" }] })
            Check(MsiRegistrationReader.Resolve(Local, "1.0.0.0", Sid, rows) is null, "Unknown/ambiguous native registration accepted");
        return Task.CompletedTask;
    }

    private static async Task ChangedProductCodeStillNeedsTransition()
    {
        var f = new Fixture(); f.Manifest = f.Manifest.Replace("ProductCode: '" + Code, "ProductCode: '" + Other);
        // A valid shared UpgradeCode is a relation, not proof of the authored
        // removal set, context, launch conditions or a frozen execution payload.
        f.Manifest = f.Manifest.Replace("Installers:", "AppsAndFeaturesEntries:\n- UpgradeCode: '{44444444-4444-4444-8444-444444444444}'\nInstallers:");
        Check(await f.Guard().PrepareAsync(f.Item(), f.Manifest, default) is null, "UpgradeCode alone authorized ProductCode transition");
        var result = WinGetService.Upgrade(ElevatedUpdateRunner.ToPlanItem(f.Item()), true, f.Dispatch, f.Guard());
        Check(result.PreflightRejected && f.Dispatches == 0, "Unimplemented transition dispatched via legacy");
    }

    private static async Task LowerAndUnverifiableVersions()
    {
        foreach (var raw in new[] { "0.9", "unknown", "1.0-beta", "1.0.0.1" })
            Check(MsiRegistrationReader.Resolve(Local, raw, Sid, [Proof()]) is null, "Different raw version was treated as the same observation");
        var f = new Fixture(); var plan = await f.Prepare(); plan.AvailableVersion = "0.9";
        Check(WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard()).PreflightRejected && f.Dispatches == 0, "Downgrade dispatched");
    }

    private static async Task EvidenceDriftAfterConsent()
    {
        foreach (var changed in new[] { Proof() with { Context = 2, UserSid = Sid }, Proof() with { PackageCode = Other },
            Proof() with { Language = "1040" }, Proof() with { ProductVersion = "1.0.0.1" } })
        {
            var f = new Fixture(); var plan = await f.Prepare(); f.Evidence = changed;
            Check(WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard()).PreflightRejected && f.Dispatches == 0, "Changed MSI evidence dispatched");
        }
    }

    private static async Task ConsentContainsRegistration()
    {
        var f = new Fixture(); var plan = await f.Prepare();
        RunnerPlanSnapshot Snapshot() => RunnerPlanSnapshot.Create(new UpdatePlan { Items = [plan] }, false);
        var original = Snapshot(); var gate = new UnifiedConsentGate([original]);
        Check(gate.Confirm(_ => true, () => { }, () => true), "Consent fixture");
        plan.WinGetBinding = plan.WinGetBinding! with { CopyEvidence = plan.WinGetBinding.CopyEvidence! with { MsiRegistration = Proof() with { PackageCode = Other } } };
        var rejected = false; try { gate.Consume(0, Snapshot()); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected && original.Items[0].ToPlanItem().WinGetBinding!.CopyEvidence!.MsiRegistration == Proof(), "MSI proof escaped frozen consent");
        foreach (var language in new[] { "it", "en" }) { LocalizationService.Initialize(language); Check(RunnerConsentPresentation.Describe(original).Contains(Code), "MSI identity omitted from consent"); }
        Directory.CreateDirectory(AppPaths.DataDirectory);
        var path = Path.Combine(AppPaths.DataDirectory, "msi-schema-" + Guid.NewGuid().ToString("N") + ".json");
        var serialized = JsonSerializer.Serialize(new UpdatePlan { Items = [original.Items[0].ToPlanItem()] });
        File.WriteAllText(path, serialized.Replace("\"Context\":4", "\"Context\":4,\"context\":2", StringComparison.Ordinal));
        rejected = false; try { RunnerPlanSnapshot.Read(path, false); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "Duplicate MSI context in JSON accepted");
    }

    private static async Task LegacyCannotStripMsiProof()
    {
        var f = new Fixture(); var plan = await f.Prepare();
        plan.WinGetBinding = plan.WinGetBinding! with { CopyEvidence = plan.WinGetBinding.CopyEvidence! with { MsiRegistration = null } };
        Check(WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard()).PreflightRejected && f.Dispatches == 0, "Stripped MSI proof accepted");
        plan.WinGetBinding = null;
        Check(WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard()).PreflightRejected && f.Dispatches == 0, "Legacy MSI bypass");
    }

    private static async Task CancelledBeforeDispatch()
    {
        var f = new Fixture(); var plan = await f.Prepare(); using var token = new CancellationTokenSource(); token.Cancel();
        var cancelled = false; try { WinGetService.Upgrade(plan, true, f.Dispatch, f.Guard(), token.Token); } catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled && f.Dispatches == 0, "Cancellation dispatched");
    }

    private static async Task PendingVerification()
    {
        var f = new Fixture(); var plan = await f.Prepare();
        Check(!(await f.Guard().VerifyAsync(plan)).Verified, "Old target declared verified");
        f.Version = "2.0"; f.Evidence = Proof() with { ProductVersion = "2.0" };
        Check((await f.Guard().VerifyAsync(plan)).Verified, "Same-copy exact target not verified");
        f.CopyUnavailable = true;
        Check(!(await f.Guard().VerifyAsync(plan)).Verified, "Missing native MSI proof was promoted to verified");
        f.CopyUnavailable = false; f.Evidence = f.Evidence with { Context = 2, UserSid = Sid };
        Check(!(await f.Guard().VerifyAsync(plan)).Verified, "Changed native MSI context was promoted to verified");
        f.Evidence = Proof() with { ProductVersion = "2.0", Language = "1040" };
        Check(!(await f.Guard().VerifyAsync(plan)).Verified, "Changed native MSI language was promoted to verified");
    }

    private sealed class Fixture
    {
        internal MsiRegistrationEvidence Evidence = Proof();
        internal string Version = "1.0.0.0";
        internal int Dispatches;
        internal bool CopyUnavailable;
        internal IReadOnlyList<string> Arguments = [];
        internal string Manifest = $"PackageIdentifier: Fixture.Msi\nPackageVersion: 2.0\nInstallerType: wix\nScope: machine\nProductCode: '{Code}'\nUpgradeBehavior: install\nInstallers:\n- Architecture: x86\n  InstallerUrl: https://example.org/target.msi\n  InstallerSha256: {new string('A',64)}\n";
        internal UpdateItem Item() => new() { Id = "Fixture.Msi", Name = "Fixture", Source = "winget", Kind = UpdateKind.Software, InstalledVersion = "1.0.0.0", AvailableVersion = "2.0" };
        internal WinGetScopeGuard Guard() => new((args, token, _) => { token.ThrowIfCancellationRequested(); return Task.FromResult(new ProcessResult(0,
            args[0] == "--version" ? "v1.29.290" : $"Fixture [Fixture.Msi]\nVersion: {Version}\nLocal Identifier: {Local}\nInstalled Scope: machine\nInstalled Architecture: x86\n", "")); },
            (_, _, _) => Task.FromResult<string?>(Manifest), () => Sid, (_, _) => "machine", "x64", isAdministrator: () => false,
            readDisplayVersion: _ => Version, readCopyEvidence: _ => CopyUnavailable ? null : new WinGetCopyEvidence(Version, MsiRegistration: Evidence));
        internal async Task<PlanItem> Prepare() { var item = Item(); item.WinGetBinding = await Guard().PrepareAsync(item, Manifest, default); Check(item.WinGetBinding is not null, "Fixture did not bind"); return ElevatedUpdateRunner.ToPlanItem(item); }
        internal Task<ProcessResult> Dispatch(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout) { Dispatches++; Arguments = args; return Task.FromResult(new ProcessResult(0, "simulated", "")); }
    }
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

    internal static void NativeReadOnly()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new InvalidOperationException("Production root");
        var copy = WinGetCopyEvidenceReader.Read(@"ARP\Machine\X86\{69012533-AE90-48A1-B7E5-7124E81C4B40}");
        Console.WriteLine($"Native ARP machine / MSI user contradiction rejected: {copy is null}; installations=0");
        var machine = WinGetCopyEvidenceReader.Read(@"ARP\Machine\X86\{1F3BC6BD-2010-40E7-85B2-F1A5E2EB5FF2}");
        var machineValid = machine?.MsiRegistration is { Context: 4, ProductVersion: "3.13.150.0", Language: "1033" };
        Console.WriteLine($"Native coherent machine registration retained: {machineValid}; installations=0");
        var blocked = 0;
        foreach (var candidate in new[] {
            new PlanItem { Id = "OpenMedia.4KVideoDownloader", Name = "4K Video Downloader", Source = "winget", Kind = "Software", InstalledVersion = "4.29.0.5640", AvailableVersion = "4.33.5.0172" },
            new PlanItem { Id = "Python.Launcher", Name = "Python Launcher", Source = "winget", Kind = "Software", InstalledVersion = "3.13.5", AvailableVersion = "3.15.2" } })
        {
            Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
            {
                Check(args[0] == "--version" || args[0] == "list" && args.Contains(candidate.Id) && args.Contains("--exact") && args.Contains("--source"), "Non-read-only native command");
                return ProcessRunner.RunAsync("winget.exe", args, token, timeout);
            }
            var refusal = WinGetScopeGuard.Native(Read).ValidateAsync(candidate).GetAwaiter().GetResult();
            if (refusal is not null) blocked++;
            Console.WriteLine($"REAL READONLY PREFLIGHT {candidate.Id}: admitted={refusal is null}; reason={refusal?.StandardError}; installations=0");
        }
        Environment.ExitCode = copy is null && machineValid && blocked == 2 ? 0 : 1;
    }
}
