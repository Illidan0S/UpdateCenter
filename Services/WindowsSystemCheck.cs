using System.Runtime.InteropServices;
using static UpdateCenter.Services.LocalizationService;

namespace UpdateCenter.Services;

internal enum SystemCheckState { Complete, Incomplete, Cancelled, Failed }
internal sealed record SystemUpdateCheck(SystemCheckState State, int? Count, DateTime CheckedUtc)
{
    internal string Describe(DateTime now)
    {
        if (State == SystemCheckState.Cancelled) return Text("Verifica annullata", "Check cancelled");
        if (State == SystemCheckState.Failed) return Text("Windows Update non disponibile. Riprova.", "Windows Update unavailable. Try again.");
        var stamp = CheckedUtc.ToLocalTime().ToString("g", Culture);
        if (CheckedUtc.Kind != DateTimeKind.Utc || CheckedUtc > now || now - CheckedUtc > TimeSpan.FromHours(24))
            return Text("Verifica da ripetere", "Check again");
        var result = State == SystemCheckState.Incomplete || Count is null or < 0
            ? Text("Verifica incompleta. Controlla in Windows Update.", "Check incomplete. Review in Windows Update.")
            : Count == 0 ? Text("Nessun aggiornamento ordinario di Windows rilevato", "No regular Windows updates found")
            : Text($"Aggiornamenti di Windows rilevati: {Count}", $"Windows updates found: {Count}");
        return result + " · " + stamp;
    }
}

// Read-only WUA query, deliberately separate from driver and installation plans.
internal static class WindowsSystemCheck
{
    internal const string Family = "6964aab4-c5b5-43bd-a17d-ffb4346a8e1d";
    internal const string Security = "0fa1201d-4330-4fa8-8ae9-b877473b6441";
    private static readonly Guid FamilyId = Guid.Parse(Family);
    private static readonly HashSet<Guid> Ordinary = new()
    {
        Guid.Parse(Security), Guid.Parse("e6cf1350-c01b-414d-a61f-263d14d133b4"), // Critical updates
        Guid.Parse("28bc880e-0592-4cbf-8f95-c79b17911d5f"), // Rollups
        Guid.Parse("cd5ffd1e-e932-4e3a-bf74-18bf0b1bbd83")  // Updates
    };

    private static bool TryCategories(string[] values, out HashSet<Guid> ids)
    {
        ids = [];
        foreach (var value in values)
        {
            if (!Guid.TryParse(value, out var guid) || guid == Guid.Empty) return false;
            ids.Add(guid);
        }
        return ids.Count > 0;
    }

    internal sealed record Offer(string Id, int Type, string Title, string[] Families, string[] Classifications);
    internal static SystemUpdateCheck Evaluate(IEnumerable<Offer> offers, bool complete, DateTime time)
    {
        var ids = new HashSet<Guid>();
        foreach (var row in offers)
        {
            if (row.Type == 2) continue;
            if (row.Type != 1 || string.IsNullOrWhiteSpace(row.Title)) { complete = false; continue; }
            // Negative hints are an additional veto only. Titles never establish product membership.
            if (new[] { "Firmware", "BIOS", "UEFI", "microprogram", "microcod" }
                    .Any(part => row.Title.Contains(part, StringComparison.OrdinalIgnoreCase))) continue;
            if (!TryCategories(row.Families, out var families))
            { complete = false; continue; }
            if (!families.Contains(FamilyId)) continue;
            if (!TryCategories(row.Classifications, out var classes))
            { complete = false; continue; }
            if (!classes.Overlaps(Ordinary)) continue;
            if (!Guid.TryParse(row.Id, out var id) || id == Guid.Empty) { complete = false; continue; }
            ids.Add(id);
        }
        return complete ? new(SystemCheckState.Complete, ids.Count, time)
            : new(SystemCheckState.Incomplete, null, time);
    }

    internal static SystemUpdateCheck Search(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var session = new Com(Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session", true)!)!);
        session.Value.ClientApplicationID = "Update Center";
        using var searcher = new Com(session.Value.CreateUpdateSearcher());
        token.ThrowIfCancellationRequested();
        using var result = new Com(WindowsUpdateService.SearchLocal((object)searcher.Value,
            "IsInstalled=0 and IsHidden=0 and Type='Software'", token));
        token.ThrowIfCancellationRequested();
        int code = result.Value.ResultCode;
        if (code is not (2 or 3)) return new(SystemCheckState.Failed, null, DateTime.UtcNow);
        using var warnings = new Com(result.Value.Warnings);
        using var updates = new Com(result.Value.Updates);
        int count = updates.Value.Count;
        bool complete = code == 2 && (int)warnings.Value.Count == 0 && count >= 0;
        var rows = new List<Offer>();
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var item = new Com(updates.Value.Item(i));
                using var identity = new Com(item.Value.Identity);
                using var categories = new Com(item.Value.Categories);
                List<string> families = [], classifications = [];
                int total = categories.Value.Count;
                for (int j = 0; j < total; j++)
                {
                    using var category = new Com(categories.Value.Item(j));
                    ReadCategory(category, families, classifications, 0);
                }
                rows.Add(new((string)identity.Value.UpdateID, (int)item.Value.Type, (string)item.Value.Title,
                    families.ToArray(), classifications.ToArray()));
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidDataException
                    or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { complete = false; }
        }
        token.ThrowIfCancellationRequested();
        return Evaluate(rows, complete, DateTime.UtcNow);
    }

    private static void ReadCategory(Com node, List<string> families, List<string> classifications, int depth)
    {
        string type = node.Value.Type;
        string id = node.Value.CategoryID;
        if (type == "UpdateClassification") { classifications.Add(id); return; }
        if (type == "ProductFamily" || (Guid.TryParse(id, out var category) && category == FamilyId))
        { families.Add(id); return; }
        if (depth >= 6) throw new InvalidDataException();
        object? parent = node.Value.Parent;
        if (parent == null) return;
        using var next = new Com(parent);
        ReadCategory(next, families, classifications, depth + 1);
    }

    private sealed class Com(object value) : IDisposable
    {
        internal dynamic Value => value;
        public void Dispose() { if (Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
    }
}
