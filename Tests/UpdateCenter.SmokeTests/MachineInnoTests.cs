using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class MachineInnoTests
{
    private const string Client = WinGetScopeGuard.ReviewedClient;
    private const string Sid = "S-1-5-21-111-222-333-1001";
    private const string Prefix = @"ARP\Machine\X64\";
    private static readonly string Programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

    internal static string Manifest(string id)
    {
        var assembly = typeof(MachineInnoTests).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(x => x.EndsWith(".MachineInno." + id + ".yaml"));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    private static string Show(string yaml, string id, string name, string target)
    {
        var recipe = WinGetInstallerMetadata.Parse(yaml)!.Installers.Single(x => x.Architecture == "x64" && x.Scope == "machine");
        return $"Found {name} [{id}]\nVersion: {target}\nInstaller:\n  Installer Type: inno\n  Installer Url: {recipe.Url}\n  Installer SHA256: {recipe.Hash}\n";
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static async Task GitMachine()
    {
        const string id = "Git.Git", local = Prefix + "Git_is1", target = "2.56.1.2";
        var yaml = Manifest(id);
        var version = "2.50.1";
        var token = true;
        var hash = new string('A', 64);
        var path = Path.Combine(Programs, @"Git\cmd\git.exe");
        var catalog = Show(yaml, id, "Git", target);
        var item = new UpdateItem { Id = id, Name = "Git", Source = "winget", Kind = UpdateKind.Software,
            InstalledVersion = version, AvailableVersion = target, WinGetClientVersion = Client };
        WinGetCommand read = (a, _, _) => Task.FromResult(new ProcessResult(0, a[0] switch
        {
            "--version" => Client,
            "list" => $"Git [{id}]\nVersion: {version}\nLocal Identifier: {local}\nInstalled Scope: Machine\nInstaller Category: exe\n",
            "show" when a.Contains("machine") && a.Contains("inno") && a.Contains("x64") => catalog,
            _ => throw new InvalidOperationException("Unexpected operation")
        }, ""));
        var guard = new WinGetScopeGuard(read, (_, _, _) => Task.FromResult<string?>(yaml), () => Sid, (_, _) => "machine",
            "x64", isAdministrator: () => false, readDisplayVersion: _ => version, hasSplitToken: () => token,
            readMachineInnoCopy: key => key == local ? new(version, false, path, "Git", "The Git Development Community",
                version == target ? "2.56.1.windows.2" : "2.50.1.windows.1", hash) : null);
        Task<WinGetScopeBinding?> Bind() => guard.PrepareAsync(item, yaml, default);
        item.WinGetBinding = await Bind();
        Check(item.WinGetBinding is { LocalId: local, Architecture: "x64", Scope: "machine" } &&
            !HeadlessScanService.Map(item).CanInstall, "Git requires the local machine installation.");
        var plan = ElevatedUpdateRunner.ToPlanItem(item);
        var argv = WinGetService.BuildOperationArguments(plan, false);
        Check(argv.Contains("--silent") && argv.Contains("machine") && argv.Contains("--override") &&
            argv.Last().EndsWith($"/DIR=\"{Programs}\\Git\"") && await guard.ValidateAsync(plan, default, argv) is null &&
            await guard.SingleDispatchStillCurrentAsync(plan, default), "Git needs the approved fixed directory.");
        Check(await guard.ValidateAsync(plan, default, argv.SkipLast(1).Append("/DIR=C:\\Temp").ToArray()) is not null,
            "A different installation directory was allowed.");
        token = false;
        Check(await Bind() is null && !await guard.SingleDispatchStillCurrentAsync(plan, default), "A user-only account cannot update machine Git.");
        token = true;
        catalog += "  Installer SHA256: " + hash;
        Check(!await guard.SingleDispatchStillCurrentAsync(plan, default), "Changed catalog after Git preflight.");
        catalog = Show(yaml, id, "Git", target);
        hash = new string('B', 64);
        Check(!await guard.SingleDispatchStillCurrentAsync(plan, default), "Replaced Git executable.");
        version = target;
        Check((await guard.VerifyAsync(plan)).Verified, "Git verification on the same updated executable.");
        path = Path.Combine(Programs, @"OldGit\cmd\git.exe");
        Check(!(await guard.VerifyAsync(plan)).Verified, "Wrong Git directory accepted after install.");
    }

    internal static async Task CrystalDiskMark9()
    {
        const string id = "CrystalDewWorld.CrystalDiskMark", target = "9.0.4";
        const string local = Prefix + "CrystalDiskMark9_is1", legacy = Prefix + "CrystalDiskMark8_is1";
        var version = "9.0.1";
        var yaml = Manifest(id);
        var otherHash = new string('B', 64);
        var currentHash = new string('A', 64);
        string Row(bool old) => $"CrystalDiskMark {(old ? "8.0.5" : version)} [{id}]\nVersion: {(old ? "8.0.5" : version)}\n" +
            $"Local Identifier: {(old ? legacy : local)}\nInstaller Category: exe\nInstalled Scope: Machine\n" +
            "Installed Architecture: X64\nOrigin Source: winget\n" +
            (old || version != target ? $"Available Upgrades:\n  winget [{target}]\n" : "");
        string Table() => $"{"Name",-29}{"Id",-37}{"Version",-12}{"Available",-12}Source\n" + new string('-', 96) +
            $"\n{"CrystalDiskMark 8.0.5",-29}{id,-37}{"8.0.5",-12}{target,-12}winget\n" +
            $"{"CrystalDiskMark " + version,-29}{id,-37}{version,-12}{(version == target ? "" : target),-12}winget\n";
        WinGetCommand read = (a, _, _) => Task.FromResult(new ProcessResult(0, a[0] switch
        {
            "--version" => Client,
            "show" => Show(yaml, id, "CrystalDiskMark", target),
            "list" when !a.Contains("--details") => Table(),
            "list" when a.Contains(local) => Row(false),
            "list" => "(1/2) " + Row(true) + "(2/2) " + Row(false),
            _ => throw new InvalidOperationException("Unexpected operation")
        }, ""));
        var guard = new WinGetScopeGuard(read, (_, _, _) => Task.FromResult<string?>(yaml), () => Sid, (_, _) => "ambiguous",
            "x64", isAdministrator: () => false, readDisplayVersion: key => key == legacy ? "8.0.5" : version,
            registrationExists: _ => true, readMachineInnoCopy: key => new(key == legacy ? "8.0.5" : version, false,
                Path.Combine(Programs, key == legacy ? "CrystalDiskMark8" : "CrystalDiskMark9", "DiskMark64.exe"),
                "CrystalDiskMark", "Crystal Dew World", key == legacy ? "8.0.5.0" : version + ".0",
                key == legacy ? otherHash : currentHash));
        var item = new UpdateItem { Id = id, Name = "CrystalDiskMark 9.0.1", InstalledVersion = version, AvailableVersion = target,
            Source = "winget", Kind = UpdateKind.Software, WinGetClientVersion = Client, CanInstall = false };
        var choices = await guard.DescribeCopiesAsync(item, yaml, WinGetService.ParsePackageRows(Table()), default);
        Check(choices is [{ Eligible: false }, { Eligible: true }] && !item.CanInstall,
            "Only CrystalDiskMark 9 may be selected. " + string.Join(", ", choices.Select(c => c.BlockReason)));
        var localScan = await WinGetCopySelectionTests.ScanCopiesAsync(Table(), read, guard, _ => yaml);
        Check(localScan is { CanInstall: true, IsSelected: false, IsCopyAutoSelected: true, HasSharedExecutable: false,
                SelectedCopy.LocalId: local, WinGetBinding.LocalId: local } && localScan.CopyChoices.Count == 2 &&
            !CopyRemovalService.IsCandidate(localScan, localScan.SelectedCopy) &&
            CopyRemovalService.IsCandidate(localScan, localScan.CopyChoices.Single(x => x.LocalId == legacy)),
            "Scanning must protect the active copy, even with the legacy one listed first.");
        Check(await guard.ResolveSelectedCopyAsync(item, legacy, yaml, null, default) is null &&
            await guard.ResolveSelectedCopyAsync(item, local, yaml + "\n", null, default) is null, "Wrong copy or manifest allowed.");
        var selected = (await guard.ResolveSelectedCopyAsync(item, local, yaml, null, default))!;
        selected.SelectedCopy = choices[1];
        var plan = ElevatedUpdateRunner.ToPlanItem(selected);
        var argv = WinGetService.BuildOperationArguments(plan, false);
        Check(argv.Contains("--silent") && argv.Contains(local) && !argv.Contains(legacy) &&
            argv.Last().EndsWith($"/DIR=\"{Programs}\\CrystalDiskMark9\"") && await guard.ValidateAsync(plan, default, argv) is null &&
            await guard.SelectedDispatchStillCurrentAsync(plan, default), "Exact local ID and fixed Inno directory required.");
        otherHash = new string('D', 64);
        Check(!await guard.SelectedDispatchStillCurrentAsync(plan, default), "Stale sibling approved.");
        otherHash = new string('B', 64);
        version = target;
        Check(!(await guard.VerifyAsync(plan)).Verified, "Unchanged executable accepted.");
        currentHash = new string('C', 64);
        Check((await guard.VerifyAsync(plan)).Verified, "New name for the same CrystalDiskMark 9 registration not verified.");
        otherHash = new string('D', 64);
        Check(!(await guard.VerifyAsync(plan)).Verified, "Other installation changed.");
    }
}
