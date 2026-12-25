using System.Text.RegularExpressions;
using UpdateCenter.Models;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter.Services;

// The base package backup cannot reproduce a separate OEM customization.
// A matching published Extension is a veto, not proof it is active.
internal static class DriverExtensionGuard
{
    internal sealed record Inf(string ClassName, Guid ClassId, IReadOnlyList<string> Ids);
    internal static readonly Guid Extension = new("e2f84ce7-8efa-411c-aa69-97454ca4cb57");
    private static readonly Guid Net = new("4d36e972-e325-11ce-bfc1-08002be10318");
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    internal static void RequireClear(DriverInventoryItem device, CancellationToken token) =>
        RequireClear(device, token, DriverExtensionNative.Published, file => DriverExtensionNative.Read(file, token),
            DriverExtensionNative.HasChild);

    internal static void RequireClear(DriverInventoryItem device, CancellationToken token,
        Func<IEnumerable<string>> published, Func<string, Inf> read, Func<string, bool> hasChild)
    {
        token.ThrowIfCancellationRequested();
        string[] Inventory()
        {
            var files = published().Take(4097).Order(IgnoreCase).ToArray();
            if (files.Length is 0 or > 4096 || files.Distinct(IgnoreCase).Count() != files.Length ||
                !files.Contains(device.InfName, IgnoreCase) ||
                files.Any(name => !Regex.IsMatch(name, @"\Aoem[0-9]{1,10}\.inf\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))) throw new InvalidDataException();
            return files;
        }

        bool conflict;
        try
        {
            if (device.Quantity != 1 || string.IsNullOrWhiteSpace(device.DeviceId) ||
                !IgnoreCase.Equals(device.DeviceClass, "Net") || device.HardwareIds.Count == 0 ||
                device.CompatibleIds.Count == 0) throw new InvalidDataException();
            var ids = device.HardwareIds.Concat(device.CompatibleIds).ToHashSet(IgnoreCase);
            if (ids.Any(id => !ValidId(id))) throw new InvalidDataException();
            var files = Inventory();
            conflict = hasChild(device.DeviceId);
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                if (conflict) break;
                var inf = read(file);
                if (inf.ClassId == Guid.Empty || string.IsNullOrWhiteSpace(inf.ClassName) ||
                    IgnoreCase.Equals(file, device.InfName) && (inf.ClassId != Net || !IgnoreCase.Equals(inf.ClassName, "Net")) ||
                    IgnoreCase.Equals(inf.ClassName, "Extension") != (inf.ClassId == Extension))
                    throw new InvalidDataException();
                if (inf.ClassId != Extension) continue;
                if (inf.Ids.Count == 0 || inf.Ids.Any(id => !ValidId(id))) throw new InvalidDataException();
                conflict = inf.Ids.Any(ids.Contains);
            }
            if (!conflict && !files.SequenceEqual(Inventory(), IgnoreCase)) throw new InvalidDataException();
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            throw new InvalidOperationException(Text(
                "Impossibile escludere estensioni OEM per questa scheda. Usa Windows Update o il supporto del produttore del PC.",
                "Could not rule out OEM extensions for this adapter. Use Windows Update or contact the PC manufacturer."), ex);
        }
        if (conflict) throw new InvalidOperationException(Text(
            "Rilevata una possibile estensione OEM o un dispositivo figlio. Usa Windows Update o il supporto del produttore del PC.",
            "A possible OEM extension or a child device was found. Use Windows Update or contact the PC manufacturer."));
    }

    private static bool ValidId(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 4096 &&
        !id.Contains('%') && !id.Any(char.IsControl) && id == id.Trim();

    // SetupAPI resolves strings, continuation lines and quoted fields. Consider
    // every declared OS decoration conservatively, including other builds.
    internal static IReadOnlyList<string> Models(Func<string, IReadOnlyList<string[]>> rows)
    {
        var sections = new HashSet<string>(IgnoreCase);
        foreach (var manufacturer in rows("Manufacturer"))
        {
            if (manufacturer.Length == 0 || manufacturer.Any(field => !ValidId(field))) throw new InvalidDataException();
            var name = manufacturer[0];
            if (manufacturer.Length == 1) sections.Add(name);
            else foreach (var suffix in manufacturer.Skip(1)) sections.Add(name + "." + suffix);
            if (sections.Count > 512) throw new InvalidDataException();
        }
        var result = new HashSet<string>(IgnoreCase);
        foreach (var section in sections)
        {
            var models = rows(section);
            if (models.Count == 0) throw new InvalidDataException();
            foreach (var fields in models)
            {
                if (fields.Length < 2 || fields.Any(field => !ValidId(field))) throw new InvalidDataException();
                // Field one is the install section. All subsequent IDs matter.
                foreach (var id in fields.Skip(1)) result.Add(id);
                if (result.Count > 65536) throw new InvalidDataException();
            }
        }
        return result.Count == 0 ? throw new InvalidDataException() : result.ToArray();
    }
}
