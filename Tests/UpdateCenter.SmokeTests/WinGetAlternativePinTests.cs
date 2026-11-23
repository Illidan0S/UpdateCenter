using UpdateCenter.Services;

internal static class WinGetAlternativePinTests
{
    internal static async Task RunAsync()
    {
        const string id = "Audacity.Audacity";
        const string localId = @"ARP\Machine\X64\Audacity_is1";
        static string Row(string name, string key, string version, string source, string type, string gate = "") =>
            $"{name,-14} {key,-21} {version,-8} {source,-10} {type,-12} {gate}".TrimEnd();
        var header = Row("Nome", "Id", "Versione", "Origine", "Tipo di pin", "Versione aggiunta") + "\n" + new string('-', 85) + "\n";
        async Task Check(string output, bool expected, int exitCode = 0)
        {
            var actual = await WinGetAlternativePins.AllowsAsync(id, "winget", "3.7.9", localId,
                (args, ct, timeout) => args is ["pin", "list", "--disable-interactivity", "--nowarn"]
                    ? Task.FromResult(new ProcessResult(exitCode, output, ""))
                    : throw new InvalidOperationException(string.Join(' ', args)), default);
            if (actual != expected) throw new InvalidOperationException("Unexpected pin decision for " + output);
        }
        await Check("Nessun PIN configurato.", true);
        await Check("There are no pins configured.", true);
        await Check("Nessun PIN configurato.", false, 1);
        await Check("unrecognized output", false);
        await Check(header + Row("Editor", "Other.Editor", "1", "winget", "Blocking"), true);
        await Check(header + Row("Audacity", id, "3.7.8", "winget", "Blocking"), false);
        // The native table pads display cells. Combining characters take extra UTF-16 positions in the line.
        await Check(header + Row("Ed", id, "3.7.8", "winget", "Pinning").Replace("Ed", "E\u0300\u0300\u0300\u0300\u0300\u0300d"), false);
        await Check(header + Row("Audacity", "Audacity_is1", "3.7.8", "Installato", "Pinning"), false);
        await Check(header + Row("Audacity", id, "3.7.8", "winget", "Gating", "3.7.*"), true);
        await Check(header + Row("Audacity", id, "3.7.8", "winget", "Gating", "3.7.9"), true);
        await Check(header + Row("Audacity", id, "3.7.8", "winget", "Gating", "3.70.*"), false);
        await Check(header + Row("Audacity", "Audacity.Aud…", "3.7.8", "winget", "Blocking"), false);
        await Check(header + Row("Audacity", id, "3.7.8", "winget", "Gating", "3.*") + "\n" +
            Row("Audacity", "Audacity_is1", "3.7.8", "Installato", "Blocking"), false);
        Console.WriteLine("WinGet alternative pin policies passed.");
    }
}
