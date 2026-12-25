using System.Security.Cryptography;
using UpdateCenter.Services;

internal static class DriverBindingTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    internal static void Run()
    {
        if (AppPaths.DataDirectory == AppPaths.ResolveDefaultRoot()) throw new Exception("Production root");
        var root = Path.Combine(AppPaths.DataDirectory, "binding");
        var source = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "source")).FullName, "test.inf");
        var inf = Directory.CreateDirectory(Path.Combine(root, "inf")).FullName;
        var repository = Directory.CreateDirectory(Path.Combine(root, "repository")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(repository, "test.inf_amd64_qa")).FullName;
        var published = Path.Combine(inf, "oem17.inf");
        var stored = Path.Combine(folder, "test.inf");
        const string content = "[Version]\nClass=Net";
        var digest = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(content)));
        string Fixture(string path, string body = content) { File.WriteAllText(path, body); return path; }

        foreach (var scenario in new[] { "OK", "restart", "source", "cancel-early", "publish", "wrong-directory",
            "system-inf", "invalid-oem", "wrong-published-hash", "no-store", "store-outside", "store-wrong-name",
            "store-unpackaged", "store-traversal", "wrong-store-hash", "staged-refused", "cancel-staged",
            "selection", "boundary", "cancel-boundary", "bind-failed" })
        {
            using var cancel = new CancellationTokenSource();
            Fixture(source, scenario == "source" ? "wrong" : content);
            Fixture(published, scenario == "wrong-published-hash" ? "wrong" : content);
            Fixture(stored, scenario == "wrong-store-hash" ? "wrong" : content);
            if (scenario == "cancel-early") cancel.Cancel();
            var events = new List<string>();
            bool? returned = null;
            try
            {
                returned = DriverBinding.Run(source, digest, inf, repository, () =>
                {
                    events.Add("publish");
                    return scenario switch
                    {
                        "publish" => throw new InvalidDataException(),
                        "wrong-directory" => Fixture(Path.Combine(root, "oem17.inf")),
                        "system-inf" => Fixture(Path.Combine(inf, "net.inf")),
                        "invalid-oem" => Fixture(Path.Combine(inf, "oem17X.inf")),
                        _ => published
                    };
                }, name =>
                {
                    events.Add("locate");
                    Check(name == published, "Unexpected publication name");
                    return scenario switch
                    {
                        "no-store" => throw new InvalidDataException(),
                        "store-outside" => source,
                        "store-wrong-name" => Fixture(Path.Combine(folder, "another.inf")),
                        "store-unpackaged" => Fixture(Path.Combine(repository, "test.inf")),
                        "store-traversal" => Path.Combine(folder, "..", "test.inf_amd64_qa", "test.inf"),
                        _ => stored
                    };
                }, name =>
                {
                    events.Add("staged");
                    Check(name == "oem17.inf", "Only the published file name is a staging receipt");
                    if (scenario == "staged-refused") throw new InvalidDataException();
                    if (scenario == "cancel-staged") cancel.Cancel();
                }, name =>
                {
                    events.Add("select");
                    Check(name == published, "Unexpected candidate path");
                    if (scenario == "selection") throw new InvalidDataException();
                    return () =>
                    {
                        events.Add("bind");
                        foreach (var path in new[] { source, published, stored })
                        {
                            try { File.AppendAllText(path, "change"); }
                            catch (IOException) { continue; }
                            throw new Exception("Released a pinned INF before binding");
                        }
                        if (scenario == "bind-failed") throw new InvalidDataException();
                        return scenario == "restart";
                    };
                }, () =>
                {
                    events.Add("boundary");
                    if (scenario == "boundary") throw new InvalidDataException();
                    if (scenario == "cancel-boundary") cancel.Cancel();
                }, cancel.Token);
            }
            catch (InvalidDataException) when (scenario is not ("OK" or "restart")) { }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }

            var expected = scenario switch
            {
                "source" or "cancel-early" => "",
                "publish" or "wrong-directory" or "system-inf" or "invalid-oem" or "wrong-published-hash" => "publish",
                "no-store" or "store-outside" or "store-wrong-name" or "store-unpackaged" or "store-traversal" or "wrong-store-hash"
                    => "publish locate",
                "staged-refused" or "cancel-staged" => "publish locate staged",
                "selection" => "publish locate staged select",
                "boundary" or "cancel-boundary" => "publish locate staged select boundary",
                _ => "publish locate staged select boundary bind"
            };
            Check(string.Join(" ", events) == expected, $"Unexpected order for {scenario}: {string.Join(" ", events)}");
            Check(returned == (scenario switch { "OK" => false, "restart" => true, _ => (bool?)null }),
                $"Incorrect native acceptance or reboot result for {scenario}");
        }
        Console.WriteLine("PASS D10 published and Driver Store INF digests and paths, staging before selection, one binding attempt, vetoes and restart signal (21 scenarios, simulated SetupAPI)");
    }
}
