using System.Diagnostics;
using System.IO.Pipes;
using UpdateCenter.Models;
using UpdateCenter.Services;
using static UnifiedConsentTests;

internal static class M8EConsentTests
{
    internal static async Task RunAsync()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production profile");
        Check(SessionConsent.RunRunner(["--update-runner-user", "plan"], (_, _, _, _, _) =>
            throw new Exception("Legacy entry reached the runner")) == 2, "Unauthenticated fallback");
        await OwnerExit();
        var failures = new List<string>();
        foreach (var scenario in new[] { "approve", "refuse", "drop-at-summary", "drop-after-click",
                     "expire", "mixed", "drop-between-batches", "wrong-agent", "prepare-cancel", "uac-denied" })
        {
            try { await Scenario(scenario); Console.WriteLine("PASS M8E " + scenario); }
            catch (Exception ex) { failures.Add(scenario); Console.WriteLine($"FAIL M8E {scenario}: {ex}"); }
        }
        Check(failures.Count == 0, "Session consent failures: " + string.Join(", ", failures));
    }

    private static async Task OwnerExit()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true };
        start.ArgumentList.Add("--m8e-owner-child");
        using var owner = Process.Start(start)!;
        var line = await owner.StandardOutput.ReadLineAsync(limit.Token);
        var parts = line?.Split('|') ?? [];
        Check(parts.Length == 3 && parts[0] == "awaiting", "Missing child handshake: " + line);
        using var runner = Process.GetProcessById(int.Parse(parts[1]));
        _ = runner.SafeHandle;
        Check(!runner.HasExited && !File.Exists(parts[2] + ".effects"), "Runner was not waiting for consent");
        await owner.StandardInput.WriteLineAsync("exit");
        await owner.WaitForExitAsync(limit.Token);
        await runner.WaitForExitAsync(limit.Token);
        Check(owner.ExitCode == 0 && runner.ExitCode != 0 && !File.Exists(parts[2] + ".effects"),
            "Owner exit did not revoke the pending grant");
        Console.WriteLine("PASS M8E abrupt helper exit, separate runner, zero effects");
    }

    internal static async Task Scenario(string scenario)
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production profile");
        // An immediate simulated UAC refusal can close the pipe before the first
        // child connects. Allow its existing 30 s connect timeout to elapse.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(scenario == "uac-denied" ? 45 : 25));
        var name = "UpdateCenter.Agent.Helper.v1." + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(limit.Token), client.ConnectAsync(limit.Token));
        var items = new List<UpdateItem> { new() { Id = "Contoso.Tool", Name = "Tool", Kind = UpdateKind.Software,
            Source = "winget", InstalledVersion = "1.0", AvailableVersion = "2.0" } };
        if (scenario is "mixed" or "drop-between-batches" or "wpf-mixed" or "uac-denied")
        {
            var id = Guid.NewGuid().ToString();
            items.Add(new() { Id = id, Name = "Driver", Kind = UpdateKind.Driver, Source = "Windows Update",
                InstalledVersion = "1", AvailableVersion = "2", DriverInstallMode = DriverInstallModes.WindowsUpdate,
                WindowsUpdateId = id, WindowsUpdateRevision = 1, WindowsUpdateServerSelection = 2 });
        }
        var settings = new AppSettings { CreateRestorePoint = false, SilentSoftwareInstall = true };
        var paths = new List<string>();
        var children = new List<Process>();
        Process Launch(ProcessStartInfo supplied)
        {
            Check(supplied.ArgumentList.Count == 6 && supplied.ArgumentList[2] == "--consent-channel" &&
                supplied.UseShellExecute == (paths.Count == 1) && (paths.Count == 0 || supplied.Verb == "runas"), "Runner contract");
            Check(SessionConsent.RunRunner(supplied.ArgumentList.ToArray(), (path, admin, pipe, owner, created) =>
                path == supplied.ArgumentList[1] && admin == supplied.UseShellExecute && pipe == supplied.ArgumentList[3] &&
                owner == Environment.ProcessId && created > 0 ? 0 : 1) == 0, "SessionHelper argument parser");
            if (scenario == "prepare-cancel") throw new OperationCanceledException("Synthetic internal handshake timeout");
            if (scenario == "uac-denied" && supplied.UseShellExecute) throw new System.ComponentModel.Win32Exception(1223);
            paths.Add(supplied.ArgumentList[1]);
            // Never execute the supplied start info. This child has simulated effects and no elevation.
            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            info.ArgumentList.Add("--unified-consent-child");
            info.ArgumentList.Add(AppPaths.DataDirectory);
            foreach (var part in supplied.ArgumentList) info.ArgumentList.Add(part);
            var child = Process.Start(info)!;
            var observer = Process.GetProcessById(child.Id);
            _ = observer.SafeHandle;
            children.Add(observer);
            return child;
        }
        var prompts = 0;
        var revoked = false;
        var drop = false;
        using var expiry = new CancellationTokenSource();
        bool Confirm(IReadOnlyList<RunnerPlanSnapshot> plans, CancellationToken token)
        {
            prompts++;
            Check(plans.Count == items.Count && !paths.Any(path => File.Exists(path + ".effects")), "Premature effect");
            if (scenario == "exit-owner")
            {
                Console.WriteLine($"awaiting|{children.Single().Id}|{paths.Single()}");
                Console.Out.Flush();
                if (Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult() == "exit")
                    Environment.Exit(0); // Only this disposable helper exits, without disposing its grant pipe.
                throw new InvalidOperationException("Missing parent signal");
            }
            if (scenario == "wpf-mixed") return M8EWpfTests.ConfirmSyntheticBatch(plans, token);
            if (scenario == "drop-at-summary") server.Dispose();
            if (scenario == "expire") expiry.Cancel();
            if (scenario is "drop-at-summary" or "expire")
                revoked = token.WaitHandle.WaitOne(TimeSpan.FromSeconds(2));
            return scenario != "refuse"; // A late positive answer must have no authority.
        }
        void Progress(UpdateRunStatus status)
        {
            if (!drop && (scenario == "drop-after-click" ||
                scenario == "drop-between-batches" && status.Results.Any(x => x.Success)))
            {
                drop = true;
                server.Dispose();
            }
        }
        UpdateRunStatus? result = null;
        var rejected = false;
        try
        {
            result = await SessionConsent.RunCoreAsync(client, items, settings, Progress, limit.Token, Confirm,
                Launch, scenario == "wrong-agent" ? Path.Combine(AppContext.BaseDirectory, "UpdateCenter.Agent.exe") :
                    Environment.ProcessPath!, expiry.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or IOException or
                                   UnauthorizedAccessException or TimeoutException)
        {
            if (scenario is not ("wrong-agent" or "prepare-cancel" or "drop-at-summary" or "drop-after-click" or "expire")
                || limit.IsCancellationRequested) throw;
            rejected = true;
        }
        finally
        {
            foreach (var child in children)
            {
                await child.WaitForExitAsync(limit.Token);
                child.Dispose();
            }
        }
        var count = paths.Count(path => File.Exists(path + ".effects"));
        if (scenario is "prepare-cancel" or "wrong-agent" or "uac-denied")
        {
            Check(rejected == (scenario != "uac-denied") && prompts == 0 && result is null && count == 0 &&
                paths.Count == (scenario == "uac-denied" ? 1 : 0), "Technical refusal confused with user cancellation");
            return;
        }
        var expected = scenario switch { "approve" or "drop-between-batches" => 1, "mixed" or "wpf-mixed" => 2, _ => 0 };
        Check(prompts == 1 && paths.Count == items.Count && count == expected,
            $"Expected one summary, {expected} simulated effects, observed {prompts} and {count}");
        if (scenario is "drop-at-summary" or "expire") Check(revoked, "Dialog token not revoked");
        if (scenario == "refuse") Check(result is null && !rejected, "Refusal misclassified");
        if (scenario is "approve" or "mixed" or "wpf-mixed")
            Check(result?.Results.Count == items.Count && result.Results.All(x => x.Success), "Lost successful result");
        if (scenario == "drop-between-batches")
            Check(drop && result is { State: "Cancelled", Results.Count: 2 } && result.Results[0].Success &&
                result.Results[1].Outcome == UpdateOutcomes.Cancelled, "Partial result lost");
        if (scenario == "wpf-mixed") Console.WriteLine("PASS M8E real STA summary, simulated click, two separate mock runners");
    }
}
