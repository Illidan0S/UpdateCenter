using UpdateCenter.Agent;
using UpdateCenter.Contracts;

internal static class M8ELanResultTests
{
    internal static void Run()
    {
        RemoteUpdateItem[] selected =
        [
            new() { Id = "Driver.X", Kind = "Driver" },
            new() { Id = "Fixture.App", Kind = "Software" }
        ];
        var app = new RemoteUpdateItemResult { Id = "Fixture.App", Kind = "Software", Success = true, Outcome = "Completed" };
        var driver = new RemoteUpdateItemResult { Id = "Driver.X", Kind = "Driver", Success = true, Outcome = "Completed" };
        var cancelled = new RemoteUpdateItemResult { Id = driver.Id, Kind = driver.Kind, Outcome = "Cancelled" };
        static SessionHelperResponse Final(params RemoteUpdateItemResult[] results) => new()
        {
            IsFinal = true, Success = true, UpdateResult = new() { Results = results }
        };
        var refused = new SessionHelperResponse { IsFinal = true, Phase = "consent-cancelled" };
        var failures = new List<string>();
        void Check(string name, bool pass)
        {
            Console.WriteLine($"{(pass ? "PASS" : "FAIL")} M8E.LanResult.{name}");
            if (!pass) failures.Add(name);
        }
        void Reject(string name, SessionHelperResponse frame, int exit, bool consent = false)
        {
            try { SessionHelperChannel.ResolveFinal(frame, exit, selected); }
            catch (InvalidDataException) { Check(name, !consent); return; }
            catch (OperationCanceledException) { Check(name, consent); return; }
            Check(name, false);
        }

        Reject("ExplicitRefusal", refused, 3, consent: true);
        Reject("RefusalWrongExit", refused, 1);
        Reject("TechnicalFailure", new() { IsFinal = true, Error = "pipe fault" }, 3);
        Reject("NonFinal", new() { Phase = refused.Phase }, 3);
        Reject("RefusalWithResult", new() { IsFinal = true, Phase = refused.Phase, UpdateResult = Final(app).UpdateResult }, 3);
        Reject("Empty", Final(), 0);
        Reject("Missing", Final(app), 0);
        Reject("Duplicate", Final(app, app), 0);
        Reject("WrongId", Final(app, new() { Kind = driver.Kind, Id = "Other", Success = true, Outcome = "Completed" }), 0);
        Reject("WrongKind", Final(app, new() { Kind = app.Kind, Id = driver.Id, Success = true, Outcome = "Completed" }), 0);
        Reject("ContradictoryExit", Final(app, driver), 1);
        Reject("FalseSuccess", Final(app, cancelled), 0);
        // The coordinator intentionally processes software first, even if the request listed drivers first.
        var complete = SessionHelperChannel.ResolveFinal(Final(app, driver), 0, selected);
        Check("Complete", complete.Results.Count == 2 && complete.Results.All(item => item.Success));
        var partial = SessionHelperChannel.ResolveFinal(Final(app, cancelled), 1, selected);
        Check("Partial", partial.Results.Count == 2 && partial.Results[0].Success &&
            partial.Results[0].Id == app.Id && !partial.Results[1].Success && partial.Results[1].Outcome == "Cancelled");
        if (failures.Count != 0) throw new InvalidOperationException(string.Join(", ", failures));
    }
}
