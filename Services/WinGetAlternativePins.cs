using System.Text.RegularExpressions;

namespace UpdateCenter.Services;

internal static class WinGetAlternativePins
{
    private static readonly Regex Header = new(
        @"^(?:Name|Nome)\s+(?<id>Id)\s+(?:(?<version>Version|Versione)\s+)?(?<source>Source|Origine)\s+(?<type>Pin type|Tipo di pin)(?:\s+(?<gate>Pinned version|Versione aggiunta))?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static async Task<bool> AllowsAsync(string id, string source, string target, string localId,
        WinGetCommand execute, CancellationToken token)
    {
        var result = await execute(["pin", "list", "--disable-interactivity", "--nowarn"], token, TimeSpan.FromSeconds(30))
            .ConfigureAwait(false);
        if (result.ExitCode == unchecked((int)0x8A150046) && WinGetScopeGuard.IsOfficialSource(source))
        {
            // SOURCE_AGREEMENTS_NOT_ACCEPTED can come from an unrelated Store source.
            // In WinGet 1.29/1.30, PinListCommand loads all pins before OpenSource;
            // ReportPins emits this exact message before any source-filtered search.
            var scoped = await execute(["pin", "list", "--source", "winget", "--disable-interactivity", "--nowarn"],
                token, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            return scoped.Success && string.IsNullOrWhiteSpace(scoped.StandardError) && NoPins(scoped.StandardOutput.Trim());
        }
        if (!result.Success || !string.IsNullOrWhiteSpace(result.StandardError)) return false;
        var lines = WinGetService.Normalize(result.StandardOutput).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !string.IsNullOrWhiteSpace(line) && line.Trim() is not ("-" or "/" or "\\" or "|")).ToArray();
        if (lines.Length == 1 && NoPins(lines[0].Trim())) return true;
        if (lines.Length < 3 || !Regex.IsMatch(lines[1], @"^\s*-{5,}\s*$")) return false;
        var header = Header.Match(lines[0]);
        if (!header.Success) return false;
        var keys = new[] { id, localId, localId.Split('\\')[^1] };
        foreach (var line in lines.Skip(2))
        {
            // WinGet can elide wide cells in a narrow console. Never interpret a partial match as another package.
            if (!ReadCell(line, header, "id", header.Groups["version"].Success ? "version" : "source", out var key) ||
                !ReadCell(line, header, "source", "type", out var pinSource) ||
                !ReadCell(line, header, "type", "gate", out var type)) return false;
            if (key.Contains('…') && keys.Any(k => k.StartsWith(key.Split('…')[0], StringComparison.OrdinalIgnoreCase))) return false;
            if (!keys.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                // A name with combining or wide characters can shift the UTF-16 offsets of the padded columns.
                if (line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Any(word => keys.Contains(word, StringComparer.OrdinalIgnoreCase))) return false;
                continue;
            }
            if (pinSource.Contains('…')) return false;
            if (!pinSource.Equals(source, StringComparison.OrdinalIgnoreCase) && pinSource is not ("Installed" or "Installato")) continue;
            if (type != "Gating" || !ReadCell(line, header, "gate", null, out var gate) || !AcceptsVersion(gate, target)) return false;
        }
        return true;
    }

    private static bool NoPins(string text) => text is "There are no pins configured." or "Nessun PIN configurato.";

    private static bool ReadCell(string line, Match header, string name, string? next, out string value)
    {
        value = "";
        var column = header.Groups[name];
        if (!column.Success || column.Index >= line.Length ||
            column.Index > 0 && !char.IsWhiteSpace(line[column.Index - 1])) return false;
        var end = next != null && header.Groups[next].Success ? Math.Min(line.Length, header.Groups[next].Index) : line.Length;
        if (end < line.Length && !char.IsWhiteSpace(line[end - 1])) return false;
        value = line[column.Index..end].Trim();
        return value.Length > 0;
    }

    private static bool AcceptsVersion(string gate, string target)
    {
        if (gate.Equals(target, StringComparison.OrdinalIgnoreCase)) return true;
        if (!gate.EndsWith(".*", StringComparison.Ordinal)) return false;
        var prefix = gate[..^2];
        return prefix.Split('.').All(p => p.Length > 0 && p.All(char.IsAsciiDigit)) &&
            target.StartsWith(prefix + ".", StringComparison.Ordinal);
    }
}
