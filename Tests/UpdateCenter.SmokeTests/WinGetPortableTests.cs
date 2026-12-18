using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class WinGetPortableTests
{
    private const string Id = "Fixture.Portable";
    private const string Local = @"ARP\User\X64\Fixture.Portable_Microsoft.Winget.Source_8wekyb3d8bbwe";
    private const string Root = @"C:\Packages\Fixture";
    private static readonly string Hash = new('A', 64);

    internal static async Task RunAsync()
    {
        await PinsWithUnrelatedSourceAgreement();
        var directRegistry = new Dictionary<string, string> { ["TargetFullPath"] = @"C:\fixture\tool.exe", ["SHA256"] = Hash };
        bool Direct(bool symlink) => WinGetPortableRegistration.DirectFieldsAgree(key => directRegistry.GetValueOrDefault(key),
            @"C:\fixture\tool.exe", Hash, @"C:\links\tool.exe", symlink);
        Check(Direct(false) && !Direct(true), "Legacy portable PATH and symlink registrations were confused");
        directRegistry["SymlinkFullPath"] = @"C:\links\tool.exe";
        Check(Direct(true), "Native WinGet direct executable registration was rejected");
        directRegistry["SymlinkFullPath"] = @"C:\elsewhere\tool.exe";
        Check(!Direct(true), "Foreign direct executable alias was accepted");
        foreach (bool zip in new[] { true, false })
        {
            var fixture = new Fixture(zip);
            var item = fixture.ScanItem;
            var guard = fixture.Guard;
            var binding = await fixture.PrepareAsync() ?? throw new InvalidOperationException("Existing native portable registration was rejected");
            Check(binding.InstallerType == "portable" && binding.Portable?.InstallLocation == Root, "Missing native portable constraints");
            item.WinGetBinding = binding;
            var plan = ElevatedUpdateRunner.ToPlanItem(item);
            Check(fixture.Upgrade(plan).Success && fixture.Dispatches.Count == 1,
                "Approved portable was not dispatched in the simulation");
            var dispatched = fixture.Dispatches.Single();
            foreach (var (flag, value) in new[] { ("--id", Id), ("--version", "2.0"), ("--source", "winget"), ("--scope", "user"),
                ("--architecture", "x64"), ("--location", Root), ("--installer-type", "portable") })
            {
                var index = Array.IndexOf(dispatched, flag);
                Check(index >= 0 && dispatched[index + 1] == value, "Missing portable dispatch constraint " + flag);
            }
            Check(await guard.PortableDispatchStillCurrentAsync(plan, default), "Unchanged copy rejected");
            fixture.Location += "Moved";
            Check(!await guard.PortableDispatchStillCurrentAsync(plan, default), "Moved copy authorized");
            fixture.Location = Root;
            fixture.DestinationFree = false;
            Check(await fixture.PrepareAsync() is null && !await guard.PortableDispatchStillCurrentAsync(plan, default), "Occupied target authorized");
            fixture.DestinationFree = true;
            fixture.Pin = "unrecognized pin state";
            Check(await fixture.PrepareAsync() is null && !await guard.PortableDispatchStillCurrentAsync(plan, default), "Pin ignored");
            fixture.Pin = "There are no pins configured.";
            fixture.LocalId = Local + "_otherSource";
            Check(await fixture.PrepareAsync() is null, "Foreign source authorized");
            fixture.LocalId = Local;
            var initialOrigin = fixture.CliOrigin;
            fixture.CliOrigin = "\nOrigin Source: another-source";
            Check(await fixture.PrepareAsync() is null, "Contradictory CLI source authorized");
            fixture.CliOrigin = initialOrigin;
            fixture.Duplicate = true;
            Check(await fixture.PrepareAsync() is null, "Duplicate registration authorized");
            fixture.Duplicate = false;
            fixture.CatalogMismatch = true;
            Check(await fixture.PrepareAsync() is null, "Different catalog payload authorized");
            fixture.CatalogMismatch = false;
            if (zip)
            {
                fixture.TargetManifest = fixture.TargetManifest.Replace("PortableCommandAlias: tool", "PortableCommandAlias: changed");
                Check(await fixture.PrepareAsync() is null, "Different command alias authorized");
                fixture.TargetManifest = fixture.TargetManifest.Replace("PortableCommandAlias: changed", "PortableCommandAlias: tool")
                    .Replace("2.0/tool.exe", "../tool.exe");
                Check(await fixture.PrepareAsync() is null, "Escaping archive entry authorized");
                fixture.TargetManifest = Manifest("2.0", zip);
            }
            Check(!(await guard.VerifyAsync(plan)).Verified, "Old executable reported updated");
            fixture.InstalledVersion = "2.0";
            if (zip)
            {
                Check(!(await guard.VerifyAsync(plan)).Verified, "Previous executable copied to a new path was reported updated");
                fixture.FileHash = new string('B', 64);
            }
            Check((await guard.VerifyAsync(plan)).Verified, "Exact upgraded registration and file were not verified");
            fixture.WrongFile = true;
            Check(!(await guard.VerifyAsync(plan)).Verified, "Missing registered alias reported updated");
        }
        Console.WriteLine("PASS Portable ZIP/direct, pin, alias, path, source, catalog, ambiguous copy and verification; installations=0");
    }

    internal sealed class Fixture
    {
        private readonly bool _zip;
        internal string InstalledVersion = "1.0";
        internal string LocalId = Local;
        internal string Location = Root;
        internal string TargetManifest;
        internal string Pin = "There are no pins configured.";
        internal string CliOrigin;
        internal string FileHash = Hash;
        internal bool Duplicate, WrongFile, CatalogMismatch;
        internal bool DestinationFree = true;
        internal List<string[]> Dispatches { get; } = [];
        internal UpdateItem ScanItem { get; } = new()
        {
            Id = Id, Name = "Fixture", Kind = UpdateKind.Software, Source = "winget",
            InstalledVersion = "1.0", AvailableVersion = "2.0", WinGetClientVersion = WinGetScopeGuard.ReviewedClient
        };
        internal WinGetScopeGuard Guard { get; }

        internal Fixture(bool zip)
        {
            _zip = zip;
            TargetManifest = Manifest("2.0", zip);
            CliOrigin = zip ? "" : "\nOrigin Source: winget";
            Guard = new WinGetScopeGuard(Read, (_, v, _) => Task.FromResult<string?>(v == "2.0" ? TargetManifest : Manifest(v, _zip)),
                () => "S-1-5-21-1-2-3-1001", (_, _) => "user", "x64", isAdministrator: () => false,
                windowsVersion: new Version(10, 0, 17763),
                readPortableFile: (local, id, version, relative, alias, archive) =>
                    local == Local && id == Id && InstalledVersion == version && !WrongFile && _zip == archive && alias == "tool.exe" &&
                    relative == (_zip ? version + @"\tool.exe" : "tool.exe") ? new(Location, FileHash) : null,
                portableDestinationAvailable: (_, _) => DestinationFree);
        }

        internal Task<WinGetScopeBinding?> PrepareAsync(Action<WinGetScopeGuard.InstalledIdentity>? observeIdentity = null) =>
            Guard.PrepareAsync(ScanItem, TargetManifest, default, observeIdentity);

        internal ProcessResult Upgrade(PlanItem plan, Action<string>? phase = null) =>
            WinGetService.Upgrade(plan, true,
                (args, ct, timeout) => WinGetService.ExecutePinnedAsync(plan, args, ct, timeout, Read, Guard),
                Guard, phase: phase);

        internal Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken _, TimeSpan __)
        {
            var detail = $"Fixture [{Id}]\nVersion: {InstalledVersion}\nLocal Identifier: {LocalId}\nInstalled Scope: user\nInstalled Architecture: x64\nInstaller Type: portable" + CliOrigin;
            var result = args[0] switch
            {
                "--version" => WinGetScopeGuard.ReviewedClient,
                "upgrade" when args.SequenceEqual(new[] { "upgrade", "--help" }) =>
                    "Windows Package Manager " + WinGetScopeGuard.ReviewedClient + "\n  -l,--location  Install location",
                "upgrade" => RecordDispatch(args),
                "list" => !args.Contains("--scope") && Duplicate ? detail + "\n" + detail : detail,
                "pin" => Pin,
                "show" when args.Contains("portable") && args.Contains("x64") && args.Contains("user") =>
                    $"Found Fixture [{Id}]\nVersion: 2.0\nInstaller:\n  Installer Type: {(_zip ? "portable (zip)" : "portable")}\n  Installer Url: https://example.invalid/tool.{(_zip ? "zip" : "exe")}\n  Installer SHA256: {(CatalogMismatch ? new string('B', 64) : Hash)}",
                _ => throw new InvalidOperationException("Unexpected command in read-only portable fixture: " + string.Join(' ', args))
            };
            return Task.FromResult(new ProcessResult(0, result, ""));
        }

        private string RecordDispatch(IReadOnlyList<string> args)
        {
            Dispatches.Add(args.ToArray());
            return "Simulated";
        }
    }

    private static string Manifest(string version, bool zip) =>
        $"PackageIdentifier: {Id}\nPackageVersion: {version}\nInstallerType: {(zip ? "zip" : "portable")}\n" +
        (zip ? "NestedInstallerType: portable\n" : "Commands:\n- tool\n") + "Installers:\n- Architecture: x64\n" +
        (zip ? $"  NestedInstallerFiles:\n  - RelativeFilePath: {version}/tool.exe\n    PortableCommandAlias: tool\n" : "") +
        $"  InstallerUrl: https://example.invalid/tool.{(zip ? "zip" : "exe")}\n  InstallerSha256: {Hash}\n";

    private static async Task PinsWithUnrelatedSourceAgreement()
    {
        string scopedResponse = "";
        int failure = unchecked((int)0x8A150046);
        int queries = 0;
        Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken _, TimeSpan __)
        {
            queries++;
            if (args.SequenceEqual(new[] { "pin", "list", "--disable-interactivity", "--nowarn" }))
                return Task.FromResult(new ProcessResult(failure, "Source agreements are required.", ""));
            if (args.SequenceEqual(new[] { "pin", "list", "--source", "winget", "--disable-interactivity", "--nowarn" }))
                return Task.FromResult(new ProcessResult(0, scopedResponse, ""));
            throw new InvalidOperationException("Pin lookup changed the source or accepted agreements");
        }
        Task<bool> Allowed() => WinGetAlternativePins.AllowsAsync(Id, "winget", "2.0", Local, Read, default);
        foreach (var response in new[] { "", "No matching pins.", "Name       Id        Source    Pin type\n---------------------------------------\nTool       Other.Id  winget    Blocking",
            "Warning: partial output\nThere are no pins configured." })
        {
            scopedResponse = response;
            Check(!await Allowed(), "A partial or scoped pin table was accepted as proof of no pins");
        }
        scopedResponse = "There are no pins configured.";
        Check(await Allowed(), "An unrelated source agreement blocked a demonstrably empty global pin database");
        failure = 1;
        queries = 0;
        Check(!await Allowed() && queries == 1, "A failed pin database was treated as an unrelated agreement");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
