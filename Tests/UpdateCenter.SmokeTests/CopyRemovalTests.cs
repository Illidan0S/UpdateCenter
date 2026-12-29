using System.Buffers.Binary;
using System.Text;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class CopyRemovalTests
{
    internal static async Task RunAsync(bool checkViewModel = false)
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        const string id = "Studio.Editor";
        const string client = WinGetScopeGuard.ReviewedClient130310;
        const string source = """
            {"Name":"winget","Type":"Microsoft.PreIndexed.Package","Identifier":"Microsoft.Winget.Source_8wekyb3d8bbwe","Data":"Microsoft.Winget.Source_8wekyb3d8bbwe","Arg":"https://cdn.winget.microsoft.com/cache","TrustLevel":["StoreOrigin","Trusted"]}
            """;
        var old = new WinGetCopyChoice("Editor 1.0", "1.0", "machine", "x64", @"ARP\Machine\X64\Editor1_is1", "manual");
        var kept = new WinGetCopyChoice("Editor 2.0", "2.0", "machine", "x64", @"ARP\Machine\X64\Editor2_is1", "");
        var item = new UpdateItem { Id = id, Kind = UpdateKind.Software, Name = kept.Name, Source = "winget",
            InstalledVersion = "2.0", AvailableVersion = "2.1", WinGetClientVersion = client, CopyChoices = [old, kept],
            SelectedCopy = kept, CanInstall = true, IsSelected = true };

        Check(!CopyRemovalService.IsCandidate(item, kept), "The selected copy cannot be removed.");
        item.CopyChoices = [old];
        Check(!CopyRemovalService.IsCandidate(item, old), "The last copy cannot be removed.");
        item.CopyChoices = [old, kept, old with { Name = "Alias" }];
        Check(!CopyRemovalService.IsCandidate(item, old), "Duplicate local IDs are not independent copies.");
        item.CopyChoices = [old, kept];
        Check(CopyRemovalInno.IsSupported(old) &&
            !CopyRemovalInno.IsSupported(old with { Scope = "user" }) &&
            !CopyRemovalInno.IsSupported(old with { LocalId = @"ARP\Machine\X64\..\Editor1_is1" }) &&
            !CopyRemovalInno.IsSupported(old with { LocalId = @"ARP\Machine\X64\Editor1 --force&_is1" }),
            "The reviewed machine registration grammar was weakened.");

        var journal = new byte[512];
        Encoding.ASCII.GetBytes("Inno Setup Uninstall Log (b) 64-bit").CopyTo(journal, 0);
        Encoding.ASCII.GetBytes("Editor1").CopyTo(journal, 64);
        Encoding.ASCII.GetBytes("Editor 1").CopyTo(journal, 192);
        BinaryPrimitives.WriteUInt32LittleEndian(journal.AsSpan(320), 1048);
        BinaryPrimitives.WriteUInt32LittleEndian(journal.AsSpan(324), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(journal.AsSpan(328), (uint)journal.Length);
        bool JournalIsFor(string app) => CopyRemovalInno.LogMatches(new MemoryStream(journal), app, "Editor", old);
        Check(JournalIsFor("Editor1") && !JournalIsFor("Editor2"), "The uninstall log must identify the target AppId.");
        journal[328]++;
        Check(!JournalIsFor("Editor1"), "A torn uninstall journal must not pass.");

        var oldFiles = new CopyRemovalFiles(@"C:\Program Files\Editor1", "Studio", "Editor", "Signed One",
            @"C:\Program Files\Editor1\editor.exe", @"C:\Program Files\Editor1\unins000.exe", "one");
        var keptFiles = new CopyRemovalFiles(@"C:\Program Files\Editor2", "Studio", "Editor", "Signed Two",
            @"C:\Program Files\Editor2\editor.exe", @"C:\Program Files\Editor2\unins000.exe", "two");
        var next = oldFiles;
        var current = keptFiles;
        var sid = "test-user";
        var version = client;
        bool sent = false, alone = false, validSource = true, missing = true, changeSibling = false, corrupt = false;
        int starts = 0, exit = 0, unexpected = 0;
        string Block(WinGetCopyChoice copy, string prefix) =>
            $"{prefix}{copy.Name} [{id}]\nVersion: {copy.InstalledVersion}\nLocal Identifier: {copy.LocalId}\n" +
            "Installer Category: exe\nInstalled Scope: Machine\nInstalled Architecture: X64\nOrigin Source: winget\n";

        Task<ProcessResult> Read(IReadOnlyList<string> args, CancellationToken token, TimeSpan timeout)
        {
            token.ThrowIfCancellationRequested();
            string result;
            if (args is ["source", "export", "--name", "winget", "--disable-interactivity", "--nowarn"])
                result = validSource ? source : "{}";
            else if (args is ["--version"]) result = version;
            else if (args is ["list", "--id", id, "--exact", "--source", "winget", "--details", "--disable-interactivity", "--nowarn"])
                result = alone ? Block(kept, "") : Block(old, "(1/2) ") + Block(kept, "(2/2) ");
            else { unexpected++; throw new InvalidOperationException("Unexpected operation."); }
            return Task.FromResult(new ProcessResult(0, result, ""));
        }

        var service = new CopyRemovalService(Read, () => sid, (copy, _) => corrupt ? null : copy == old ? next : current,
            files =>
            {
                starts++;
                sent = files == oldFiles;
                alone = true;
                if (changeSibling) current = current with { Fingerprint = "changed" };
                return Task.FromResult(exit);
            }, (copy, files) => missing && copy == old && files == oldFiles);
        async Task<CopyRemovalPlan> Prepare()
        {
            alone = sent = false;
            current = keptFiles;
            var plan = await service.PrepareAsync(item, old, default);
            Check(!sent && plan.Plan?.Target == old && plan.Plan.Executable == oldFiles.Executable &&
                plan.Plan.Keep.Single().Choice == kept && plan.Plan.Keep.Single().Directory == keptFiles.Directory,
                "Preparation must be read only and tied to the exact copy.");
            return plan.Plan!;
        }

        alone = true;
        Check((await service.PrepareAsync(item, old, default)).Plan is null, "A partial live set must not pass.");
        alone = false;
        next = oldFiles with { Application = keptFiles.Application };
        Check((await service.PrepareAsync(item, old, default)).Plan is null, "Two aliases for one executable are not removable.");
        next = oldFiles;
        corrupt = true;
        Check((await service.PrepareAsync(item, old, default)).Plan is null, "Missing local evidence must block.");
        corrupt = false;

        var approval = await Prepare();
        current = keptFiles with { Fingerprint = "swapped" };
        Check(!(await service.RemoveAsync(item, approval, default)).Started, "A changed sibling must block launch.");
        approval = await Prepare();
        item.SelectedCopy = old;
        Check(!(await service.RemoveAsync(item, approval, default)).Started, "Selection changed while confirming.");
        item.SelectedCopy = kept;
        approval = await Prepare();
        validSource = false;
        Check(!(await service.RemoveAsync(item, approval, default)).Started, "The client source changed.");
        validSource = true;
        approval = await Prepare();
        sid = "other-user";
        Check(!(await service.RemoveAsync(item, approval, default)).Started, "The user changed.");
        sid = "test-user";
        approval = await Prepare();
        version = "v0.0.0";
        Check(!(await service.RemoveAsync(item, approval, default)).Started, "The WinGet version changed.");
        version = client;
        approval = await Prepare();
        try { await service.RemoveAsync(item, approval, new CancellationToken(true)); throw new Exception("Cancellation ignored."); }
        catch (OperationCanceledException) { }
        Check(!(await service.RemoveAsync(item, approval, default)).Started && starts == 0, "Cancelled consent cannot be replayed.");

        missing = false;
        var result = await service.RemoveAsync(item, await Prepare(), default);
        Check(sent && result.Started && !result.Verified, "A clean exit and WinGet absence do not prove removal.");
        missing = true;
        changeSibling = true;
        Check(!(await service.RemoveAsync(item, await Prepare(), default)).Verified, "The surviving copy changed.");
        changeSibling = false;
        exit = 1;
        Check(!(await service.RemoveAsync(item, await Prepare(), default)).Verified, "A failed uninstaller was accepted.");
        exit = 0;
        approval = await Prepare();
        result = await service.RemoveAsync(item, approval, default);
        Check(sent && result is { Started: true, Verified: true } && item.IsSelected && item.SelectedCopy == kept,
            "The exact copy should pass only after the remaining identity was revalidated.");
        Check(!(await service.RemoveAsync(item, approval, default)).Started && starts == 4 && unexpected == 0,
            "Approval was replayed or a non-read-only WinGet command was attempted.");
        if (checkViewModel)
        {
            var vm = new UpdateCenter.ViewModels.MainViewModel(null!);
            var other = new UpdateItem { Id = "QA.Other", Kind = UpdateKind.Software, Name = "Other", IsSelected = true };
            vm.Updates.Add(item);
            vm.Updates.Add(other);
            alone = sent = false;
            int prompts = 0;
            var cancelled = await vm.CheckAndRemoveCopyAsync(item, old, service, _ => { prompts++; return false; });
            Check(cancelled is null && prompts == 1 && !sent && !vm.IsBusy && !vm.IsInspectingInstaller &&
                item.SelectedCopy == kept && item.IsSelected && other.IsSelected, "Cancelled consent changed selections.");
            var stale = await vm.CheckAndRemoveCopyAsync(item, old, service, _ => { vm.Updates.Remove(item); return true; });
            Check(stale is null && !sent && !vm.IsBusy && !vm.Updates.Contains(item), "Stale confirmation dispatched.");
            vm.Updates.Add(item);
            var done = await vm.CheckAndRemoveCopyAsync(item, old, service, plan => plan.Target == old && vm.IsBusy);
            Check(done is { Verified: true } && starts == 5 && !vm.IsBusy && !vm.IsInspectingInstaller &&
                !item.CanInstall && !item.IsSelected && item.SelectedCopy is null && !item.HasCopyChoices &&
                item.WinGetBinding is null && !item.CanRecheckWinGet && other.IsSelected && vm.SelectedCount == 1,
                "A removal left stale authorization or changed another selection.");
            Console.WriteLine("PASS WPF removal flow: declined, stale and confirmed requests, other selections protected.");
        }
        Console.WriteLine("PASS copy removal: simulated dispatch, protected choice, stale state, cancellation, journal, aliases and postconditions. No process launched.");
    }
}
