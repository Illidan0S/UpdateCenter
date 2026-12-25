using System.Text.RegularExpressions;
using UpdateCenter.Models;
using static UpdateCenter.Services.OfficialDriverPolicy;

namespace UpdateCenter.Services;

// Online metadata has no path to UpdateItem or to the installer. Preserve actual
// offers and their versions even when a vendor publishes a different branch.
internal static class DiscoveryEvidence
{
    internal static void Link(DriverInventoryItem row,string label,string url)
    {
        if (row.SupportLinks.Any(x=>Same(x.Url,url))) return;
        row.SupportLinks.Insert(0,new VendorSupportItem { Name=label, ActionLabel=label, Url=url,
            SourceLabel=label, Description=label });
    }

    private static void Guides(DriverInventoryItem row)
    {
        // Only a manually clicked link sends the public model ID. Never derive
        // the search text from an instance path, compatible class or serial.
        var kind = row.DeviceClass.ToUpperInvariant();
        if (DriverSupportPolicy.CatalogSearch(row) is { } catalog) Link(row,"Microsoft Update Catalog ↗",catalog);
        if (kind is "PRINTQUEUE" or "PRINTER" or "IMAGE" or "SOFTWAREDEVICE" &&
            Regex.IsMatch(row.DeviceName,@"\bEPSON(?:\d{3,5})?\b",RegexOptions.IgnoreCase))
            Link(row,"Epson ↗","https://epson.com/Support/sl/s");
        if (DriverSupportPolicy.IsGHubDevice(row))
            Link(row,"Logitech G HUB ↗",DriverSupportPolicy.GHubPage);
    }

    internal static void Apply(HardwareScanResult scan, DriverInventoryItem row,
        IEnumerable<OnlineFinding> raw)
    {
        if (row.ConflictingIdentity || row.DeviceId.Length==0) return;
        var it = new List<string>();
        var en = new List<string>();
        void Note(string a,string b) { it.Add(a); en.Add(b); }
        void Mark(DriverAssessment assessment,string source,string confidence,string english)
        {
            row.Assessment=assessment;
            row.AvailableSource=source;
            row.EnglishSource=source;
            row.SourceConfidence=confidence;
            row.EnglishConfidence=english;
        }
        var tool = GraphicsSupport.Route(scan,row);
        OnlineFinding[] results = [];
        if (tool!=null)
        {
            Note($"Controlla il pacchetto grafico in {tool}. I componenti associati non vengono proposti separatamente.",
                 $"Check the graphics package in {tool}. Associated components are not offered separately.");
            if (!row.HasUpdate)
                Mark(DriverAssessment.Managed,tool,"Pacchetto grafico · controllo manuale","Graphics package · manual check");
        }
        else
        {
            Guides(row);
            results = raw.Where(x=>x.State==OnlineState.Failed ||
                MetadataSession.SafePage(x.Url) && DriverSupportPolicy.Allowed(x.Url)).ToArray();
            foreach (var finding in results)
            {
                string date = finding.Released is { } d ? $" ({d:yyyy-MM-dd})" : "";
                string name = finding.Source + date;
                var (type,typeEn) = finding.State switch
                {
                    OnlineState.Failed => ("Errore","Error"),
                    OnlineState.Manual => ("Manuale","Manual"),
                    OnlineState.Metadata => ("Metadati online","Online metadata"),
                    _ => ("Confronto online","Online comparison")
                };
                Note($"{type} · {name} · {finding.Detail}",$"{typeEn} · {name} · {finding.English}");
                if (MetadataSession.SafePage(finding.Url) && DriverSupportPolicy.Allowed(finding.Url))
                    Link(row,finding.Source+" ↗",finding.Url);
            }
            var candidates = results.Where(f=>f.State==OnlineState.Candidate && !row.IsUnbound &&
                row.IsSigned && !string.IsNullOrWhiteSpace(row.InfName) && row.DeviceErrorCode is null or 0 &&
                VersionValid(f.Version) && VersionValid(row.InstalledVersion) &&
                Version.Parse(f.Version)>Version.Parse(row.InstalledVersion)).ToArray();
            var versions = candidates.Select(x=>Version.Parse(x.Version)).Distinct().ToArray();
            var sources = string.Join(" / ",candidates.Select(x=>x.Source).Distinct());
            if (!row.HasUpdate && versions.Length==1)
            {
                Mark(DriverAssessment.Candidate,sources,"Componente · applicabilità da confermare","Component · applicability unconfirmed");
                row.AvailableVersion=candidates[0].Version;
            }
            else if (!row.HasUpdate && versions.Length>1)
            {
                Mark(DriverAssessment.Review,sources,"Versioni discordanti","Conflicting versions");
                Note("Le fonti indicano versioni diverse.","Sources report different versions.");
            }
            else if (!row.HasUpdate && results.Any(x=>x.State==OnlineState.Failed))
            {
                Mark(DriverAssessment.Incomplete,string.Join(" / ",results.Where(x=>x.State==OnlineState.Failed)
                    .Select(x=>x.Source).Distinct()),"Ricerca incompleta","Incomplete search");
            }
            else if (row.Assessment==DriverAssessment.NoOffer && results.Any(x=>x.State==OnlineState.Checked))
            {
                var checkedSources=results.Where(x=>x.State==OnlineState.Checked).Select(x=>x.Source).Distinct();
                Mark(DriverAssessment.NoOffer,string.Join(" + ",checkedSources.Append("Windows Update")),
                    "Solo fonti confrontate","Compared sources only");
            }
            if (row.SupportLinks.Any(l=>l.Url.Contains("catalog.update.microsoft.com/",StringComparison.Ordinal)))
                Note("Catalogo Microsoft · ricerca manuale per ID hardware del modello.",
                    "Microsoft Catalog · manual search by model hardware ID.");
            if (row.SupportLinks.Any(l=>l.Url.Contains("epson.com/",StringComparison.Ordinal)))
                Note("Epson · verifica manuale del modello, della regione e del driver di stampa o scansione.",
                    "Epson · check model, region and printer or scanner driver manually.");
            if (row.SupportLinks.Any(l=>l.Url.Contains("logitechg.com/",StringComparison.Ordinal)))
                Note("Driver virtuale · verifica manualmente il pacchetto G HUB.",
                    "Virtual driver · check the G HUB package manually.");
        }
        if (row.Assessment is DriverAssessment.NoOffer or DriverAssessment.Incomplete or DriverAssessment.Review &&
            DriverSupportPolicy.HasMsiReference(row))
        {
            if (row.Assessment==DriverAssessment.NoOffer)
                Mark(DriverAssessment.Review,"MSI · Microsoft Update Catalog",
                    "Riferimento manuale · revisione non indicata","Manual reference · revision unspecified");
            Note("Catalogo Microsoft · scheda MSI del 2026-07-01 per la versione 3.6.0.1434. Riferimento salvato il 2026-12-24. Il sottosistema coincide, la revisione non è indicata.",
                 "Microsoft Catalog · MSI entry dated 2026-07-01 for version 3.6.0.1434. Reference saved on 2026-12-24. The subsystem matches, the revision is unspecified.");
        }
        DriverSupportPolicy.Capture(scan,row,tool,results);
        if (it.Count==0) return;
        it.Add(row.ItalianDetail);
        en.Add(row.EnglishDetail ?? "");
        row.CompatibilityDetail=string.Join(Environment.NewLine,it);
        row.EnglishDetail=string.Join(Environment.NewLine,en);
    }
}
