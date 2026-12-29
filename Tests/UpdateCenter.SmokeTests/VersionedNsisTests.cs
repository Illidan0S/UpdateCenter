using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class VersionedNsisTests
{
    private static void Check(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    internal static async Task SignedMachineReplacement()
    {
        await Exercise("Example.DrawingStudio", "Drawing Studio", "4.5.1", "4.5.2", "45.220.1", "45.315.0", "draw64.exe");
        await Exercise("Other.SoundDesk", "Sound Desk", "11.1", "12.0", "102.4.10", "129.5.8", @"bin\sound.exe");
    }

    private static async Task Exercise(string id, string product, string old, string next, string before, string after, string relative)
    {
        const string publisher = "Example Inc.";
        const string sid = "S-1-5-21-111-222-333-1001", client = WinGetScopeGuard.ReviewedClient;
        const string prefix = @"ARP\Machine\X64\";
        string Payload(string version) => $"https://downloads.example.org/apps/studio-{version}.exe";
        string Hash(string v) => new(v == old ? 'A' : 'B', 64);
        string Manifest(string version) => $"""
            PackageIdentifier: {id}
            PackageVersion: {version}
            ProductCode: {product} {version}
            AppsAndFeaturesEntries:
            - DisplayVersion: {(version == old ? before : after)}
            InstallerType: nullsoft
            UpgradeBehavior: uninstallPrevious
            InstallerSwitches:
              Log: /LOG="<LOGPATH>"
            Installers:
            - Architecture: x64
              Scope: user
              InstallerUrl: {Payload(version)}
              InstallerSha256: {Hash(version)}
            - Architecture: x64
              Scope: machine
              ElevationRequirement: elevationRequired
              InstallerUrl: {Payload(version)}
              InstallerSha256: {Hash(version)}
            """;
        var target = Manifest(next);
        var source = Manifest(old);
        var version = old;
        var name = product + " " + old;
        var item = new UpdateItem { Id = id, Name = name, InstalledVersion = old, AvailableVersion = next,
            Kind = UpdateKind.Software, Source = "winget", WinGetClientVersion = client };
        var catalog = $"Found {product} [{id}]\nVersion: {next}\nInstaller:\n  Installer Type: nullsoft\n  Installer Url: {Payload(next)}\n  Installer SHA256: {Hash(next)}\n";
        WinGetCommand read = (a, ct, _) =>
        {
            ct.ThrowIfCancellationRequested();
            var key = product + " " + version;
            return Task.FromResult(new ProcessResult(0, a[0] switch
            {
                "--version" => client,
                "list" => $"{key} [{id}]\nVersion: {version}\nLocal Identifier: {prefix}{key}\nInstalled Scope: Machine\nInstaller Category: exe\nInstalled Architecture: X64\nPublisher: {publisher}\nProduct Code: {key}\nOrigin Source: winget\n",
                "show" when a.Contains("machine") && a.Contains("nullsoft") && a.Contains("x64") => catalog,
                _ => throw new InvalidOperationException("Unexpected operation")
            }, ""));
        };
        var state = new SignedNsisCopy("Example", relative, publisher, new string('C', 64), Hash(old), new string('D', 64));
        var free = true;
        var split = true;
        var retained = false;
        string Display() => version == old ? before : after;
        var guard = new WinGetScopeGuard(read, (_, v, _) => Task.FromResult<string?>(v == old ? source : target),
            () => sid, (_, _) => "machine", "x64", isAdministrator: () => false, hasSplitToken: () => split,
            readDisplayVersion: _ => Display(), readCopyEvidence: _ => new(Display()), registrationExists: _ => retained,
            readVersionedNsis: (p, v, d, vacant) => p == product && v == version && d == Display() &&
                free && (v == old ? vacant == next : vacant == old) ? state : null);
        Task<WinGetScopeBinding?> Bind() => guard.PrepareAsync(item, target, default);
        item.WinGetBinding = await Bind();
        Check(item.WinGetBinding is { Scope: "machine", Safety: "RemovesPreviousVersion" },
            "A signed, uniquely identified versioned NSIS machine replacement could not be bound.");
        var binding = item.WinGetBinding!;
        Check(WinGetScopeGuard.ValidBinding(binding) &&
            !WinGetScopeGuard.ValidBinding(binding with { VersionedNsis = binding.VersionedNsis! with {
                Installed = state with { VendorDirectory = @"Example\..\Other" } } }) &&
            !WinGetScopeGuard.ValidBinding(binding with { IsAlternative = true }), "Invalid NSIS evidence accepted.");
        item.RemovalManifestSha256 = binding.ManifestSha256;
        WinGetManifestSafetyService.ApplySafetyClassification(item, WinGetUpgradeSafety.RemovesPreviousVersion);
        Check(item.RequiresRiskConfirmation && !item.IsSelected && !HeadlessScanService.Map(item).CanInstall, "Missing local consent.");
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        var snapshot = RunnerPlanSnapshot.Create(new UpdatePlan { Items = [plan] }, false);
        Check(snapshot.Items.Single().ToPlanItem().WinGetBinding == binding && snapshot.RequiresRiskAcknowledgement,
            "The runner dropped the approved replacement.");
        var warning = UpdateCenter.InstallationSummaryRow.From(snapshot.Items.Single(), new UpdateCenter.InstallationSummaryHint(item)).Warning;
        Check(warning.Contains("UAC") && warning.Contains(VersionedNsisRegistration.RemovalNotice) &&
            RunnerConsentPresentation.Describe(snapshot).Contains(warning) && item.ResultDetails.Contains(warning),
            "The local summary, update row and runner must warn about removal before authorizing the new installer.");
        var argv = WinGetService.BuildOperationArguments(plan, false);
        Check(argv.Contains("--silent") && argv.Contains("machine") && argv.Contains("x64") && argv.Contains("nullsoft") &&
            argv[^2] == "--override" && argv[^1] == "/S /D=" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Example", product + " " + next) && await guard.ValidateAsync(plan, default, argv) is null &&
            await guard.SingleDispatchStillCurrentAsync(plan, default), "Failed to verify exact machine operation.");
        Check(await guard.ValidateAsync(plan, default, argv.SkipLast(2).ToArray()) is not null, "Missing fixed arguments allowed.");
        plan.RemovalManifestSha256 = "";
        Check(WinGetService.ValidateTarget(plan) is not null && !await guard.SingleDispatchStillCurrentAsync(plan, default),
            "Stripped removal digest.");
        plan.RemovalManifestSha256 = binding.ManifestSha256;
        free = false;
        Check(await Bind() is null && !await guard.SingleDispatchStillCurrentAsync(plan, default), "Occupied target or second copy.");
        free = true;
        split = false;
        Check(await Bind() is null, "Unconfirmed elevation.");
        split = true;
        source += "\n";
        Check(!await guard.SingleDispatchStillCurrentAsync(plan, default), "Changed historical manifest.");
        source = Manifest(old);
        var unrelated = $"""
            PackageIdentifier: {id}
            PackageVersion: {next}
            Installers:
            - Architecture: x86
              InstallerType: nullsoft
              Scope: user
              UpgradeBehavior: uninstallPrevious
              InstallerUrl: https://example.org/user.exe
              InstallerSha256: {Hash(old)}
            - Architecture: x64
              InstallerType: inno
              ProductCode: {name}
              Scope: machine
              UpgradeBehavior: install
              InstallerUrl: {Payload(next)}
              InstallerSha256: {Hash(next)}
            """;
        Check(await guard.PrepareAsync(item, unrelated, default) is { InstallerType: "inno", Safety: "Safe" },
            "Unrelated NSIS installer masked the machine recipe.");
        foreach (var rejected in new[] {
            target.Replace("elevationRequired", "elevatesSelf"), target.Replace(after, before),
            target.Replace("Log:", "Upgrade:"), target.Replace("Scope: user", "Scope: machine"),
            target.Replace("https://downloads.", "https://different."), target.Replace(product, product + " Beta"),
            target.Replace("uninstallPrevious", "deny"), target.Replace("Scope: machine", "Scope: machine\n  Dependencies:\n    WindowsFeatures:\n    - Sandbox") })
        {
            target = rejected;
            Check(await Bind() is null, "Ambiguous or changed target accepted.");
        }
        target = Manifest(next);
        catalog += "  Installer SHA256: " + Hash(old);
        Check(!await guard.SingleDispatchStillCurrentAsync(plan, default), "Conflicting catalog digests.");
        catalog = catalog.Split("\n  Installer SHA256: " + Hash(old))[0];
        state = state with { UninstallerSha256 = new string('F', 64) };
        Check(!await guard.SingleDispatchStillCurrentAsync(plan, default), "Replaced uninstaller.");
        Check(!(await guard.VerifyAsync(plan)).Verified, "Exit code alone must not confirm replacement.");
        version = next;
        Check(!(await guard.VerifyAsync(plan)).Verified, "Old application bytes accepted.");
        state = state with { AppSha256 = Hash(next) };
        Check((await guard.VerifyAsync(plan)).Verified, "New signed copy was not confirmed.");
        free = false;
        Check(!(await guard.VerifyAsync(plan)).Verified, "Old directory still present after removal.");
        free = true;
        retained = true;
        Check(!(await guard.VerifyAsync(plan)).Verified, "Old registration still present.");
        retained = false;
        state = state with { SignerSha256 = new string('F', 64) };
        Check(!(await guard.VerifyAsync(plan)).Verified, "Different signer.");
        Check(!WinGetScopeGuard.SameNsisReleasePath($"https://{old}.example.org/app.exe",
            $"https://{next}.example.org/app.exe", old, next) &&
            !WinGetScopeGuard.SameNsisReleasePath($"https://example.org/app1{old}.exe",
            $"https://example.org/app1{next}.exe", old, next) &&
            !WinGetScopeGuard.SameNsisReleasePath($"https://example.org/app-{old}.9.exe",
            $"https://example.org/app-{next}.9.exe", old, next) &&
            !WinGetScopeGuard.SameNsisReleasePath($"https://example.org/app-9.{old}.exe",
            $"https://example.org/app-9.{next}.exe", old, next), "Release number matched a host or partial version.");
        Check(VersionedNsisRegistration.MatchesBuild("42.2.3.0-ABC", "42.2.3") &&
            !VersionedNsisRegistration.MatchesBuild("42.2.31", "42.2.3") &&
            !VersionedNsisRegistration.SafeName(@"Company\..\Other"), "Build or path accepted ambiguously.");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try { await guard.PrepareAsync(item, target, cts.Token); throw new Exception("Cancellation ignored."); }
        catch (OperationCanceledException) { }
    }
}
