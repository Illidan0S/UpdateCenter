using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

public sealed class PreflightResult
{
    internal Func<PowerReading?>? PowerProbe { get; init; }
    internal bool SensitivePowerCheck { get; init; }
    internal PowerReading? Power { get; set; }
    internal string? PowerWarning { get; set; }
    internal string? PowerBlock { get; set; }
    public List<string> BlockingIssues { get; } = [];
    public List<string> Warnings { get; } = [];
    public bool CanContinue => BlockingIssues.Count == 0;
    public string PowerStatus { get; set; } = LocalizationService.Text("Stato alimentazione non disponibile.", "Power status not available.");
    public string DiskStatus { get; set; } = LocalizationService.Text("Spazio disponibile non verificato.", "Available space not verified.");
    public bool PowerSafe { get; set; } = true;
    public bool DiskSafe { get; set; } = true;
}

internal readonly record struct PowerReading(byte Line, byte BatteryFlag, byte Percent)
{
    // Unknown percentage / battery status and a missing battery are not a low reading.
    internal bool LowBattery => Line == 0 && (BatteryFlag & 128) == 0 && Percent < 30;
}

public sealed record MachinePreflightSnapshot(
    bool HasBattery,
    bool IsOnBattery,
    int BatteryPercentage,
    long SystemDriveFreeBytes);

public static class PreflightService
{
    public static bool ShouldCreateRestorePoint(IReadOnlyList<UpdateItem> items, AppSettings settings) =>
        settings.CreateRestorePoint && items.Any(x => x.Kind == UpdateKind.Driver || x.IsImportant);

    public static PreflightResult Check(IReadOnlyList<UpdateItem> selectedItems)
    {
        var result = new PreflightResult
        {
            PowerProbe = ReadPower,
            SensitivePowerCheck = selectedItems.Any(x => x.Kind == UpdateKind.Driver || x.IsImportant)
        };

        if (selectedItems.Any(x => !x.CanInstall))
            result.BlockingIssues.Add(LocalizationService.Text("Uno o più driver sono risultati informativi e non possono essere installati automaticamente.", "One or more drivers are informational only and cannot be installed automatically."));

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            result.BlockingIssues.Add(LocalizationService.Text("Update Center richiede Windows 10 versione 1809 (build 17763) o successiva.", "Update Center requires Windows 10 version 1809 (build 17763) or later."));

        if (!NetworkInterface.GetIsNetworkAvailable())
            result.BlockingIssues.Add(LocalizationService.Text("Nessuna connessione di rete rilevata.", "No network connection detected."));

        try
        {
            var root = Path.GetPathRoot(AppPaths.DataDirectory);
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                const long oneGb = 1024L * 1024 * 1024;
                var (knownDownloadSize, knownCount, unknownCount) = CalculatePackageSize(selectedItems);
                result.DiskStatus = unknownCount == 0
                    ? LocalizationService.Text(
                        $"{FormatBytes(drive.AvailableFreeSpace)} liberi · pacchetti selezionati: {FormatBytes(knownDownloadSize)}",
                        $"{FormatBytes(drive.AvailableFreeSpace)} free · selected packages: {FormatBytes(knownDownloadSize)}")
                    : knownCount > 0
                        ? LocalizationService.Text(
                            $"{FormatBytes(drive.AvailableFreeSpace)} liberi · peso noto {FormatBytes(knownDownloadSize)}; {unknownCount} senza dimensione dichiarata",
                            $"{FormatBytes(drive.AvailableFreeSpace)} free · known size {FormatBytes(knownDownloadSize)}; {unknownCount} without declared size")
                        : LocalizationService.Text(
                            $"{FormatBytes(drive.AvailableFreeSpace)} liberi · dimensione non dichiarata per {unknownCount} pacchetti",
                            $"{FormatBytes(drive.AvailableFreeSpace)} free · undeclared size for {unknownCount} packages");

                // Oltre al download noto, conserva margine per estrazione e rollback senza inventare
                // una dimensione per i pacchetti la cui fonte non la pubblica.
                var workingMargin = knownDownloadSize > 0
                    ? Math.Max(256L * 1024 * 1024, knownDownloadSize)
                    : 0;
                var estimatedRequired = knownDownloadSize + workingMargin;
                if (estimatedRequired > 0 && drive.AvailableFreeSpace < estimatedRequired)
                {
                    result.DiskSafe = false;
                    result.BlockingIssues.Add(LocalizationService.Text(
                        $"Spazio insufficiente: i pacchetti noti e lo spazio temporaneo richiedono circa {FormatBytes(estimatedRequired)}, " +
                        $"ma sono disponibili {FormatBytes(drive.AvailableFreeSpace)}.",
                        $"Insufficient space: known packages and temporary space require about {FormatBytes(estimatedRequired)}, " +
                        $"but {FormatBytes(drive.AvailableFreeSpace)} are available."));
                }
                else if (estimatedRequired > 0 && drive.AvailableFreeSpace < estimatedRequired + 3 * oneGb)
                {
                    result.Warnings.Add(LocalizationService.Text("Lo spazio sul disco di sistema è sufficiente ma ridotto.", "System disk space is sufficient but limited."));
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Write("Controllo spazio disponibile non riuscito.", ex);
            result.Warnings.Add(LocalizationService.Text("Non è stato possibile verificare lo spazio disponibile.", "Could not verify available disk space."));
        }

        RefreshPower(result);
        return result;
    }

    private static PowerReading? ReadPower() => TryGetPowerStatus(out var value)
        ? new(value.ACLineStatus, value.BatteryFlag, value.BatteryLifePercent) : null;

    internal static bool RefreshPower(PreflightResult result)
    {
        if (result.PowerProbe is null) return false;
        var reading = result.PowerProbe();
        if (reading == result.Power) return false;
        // An unavailable reading cannot clear a previously observed power block.
        if (result.PowerBlock is not null && reading is not ({ Line: 1 } or { Line: 0, Percent: <= 100 })) return false;
        if (result.PowerWarning is { } warning) result.Warnings.Remove(warning);
        if (result.PowerBlock is { } block) result.BlockingIssues.Remove(block);
        result.PowerWarning = result.PowerBlock = null;
        result.PowerSafe = true;
        result.Power = reading;
        result.PowerStatus = LocalizationService.Text("Stato alimentazione non disponibile.", "Power status not available.");
        if (reading is { } power)
        {
            if (power.Line == 0)
            {
                var percentage = power.Percent <= 100 ? power.Percent : (byte?)null;
                result.PowerStatus = percentage.HasValue
                    ? LocalizationService.Text($"Alimentazione a batteria · {percentage.Value}%", $"Battery power · {percentage.Value}%")
                    : LocalizationService.Text("Alimentazione a batteria", "Battery power");
                if (result.SensitivePowerCheck && percentage.HasValue && percentage.Value <= 25)
                {
                    result.PowerSafe = false;
                    result.PowerBlock = LocalizationService.Text("Batteria troppo bassa per aggiornare driver o componenti importanti. Collega l'alimentatore.", "Battery too low to update drivers or important components. Connect the power adapter.");
                    result.BlockingIssues.Add(result.PowerBlock);
                }
                else if (result.SensitivePowerCheck)
                {
                    result.PowerSafe = false;
                    result.PowerWarning = LocalizationService.Text("Il PC usa la batteria. È consigliato collegare l'alimentatore prima di aggiornare driver o componenti importanti.", "The PC is on battery. Connecting the power adapter before updating drivers or important components is recommended.");
                    result.Warnings.Add(result.PowerWarning);
                }
            }
            else if (power.Line == 1)
            {
                result.PowerStatus = power.Percent <= 100
                    ? LocalizationService.Text($"Alimentatore collegato · batteria {power.Percent}%", $"Power adapter connected · battery {power.Percent}%")
                    : LocalizationService.Text("Alimentatore collegato", "Power adapter connected");
            }
            else
            {
                result.PowerStatus = LocalizationService.Text("Stato alimentazione non determinato da Windows.", "Power status not determined by Windows.");
            }
        }

        return true;
    }

    public static MachinePreflightSnapshot CaptureMachineSnapshot()
    {
        var hasBattery = false;
        var isOnBattery = false;
        var batteryPercentage = -1;
        if (TryGetPowerStatus(out var power))
        {
            hasBattery = power.BatteryFlag != 128;
            isOnBattery = hasBattery && power.ACLineStatus == 0;
            batteryPercentage = hasBattery && power.BatteryLifePercent <= 100
                ? power.BatteryLifePercent
                : -1;
        }

        long freeBytes = 0;
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (!string.IsNullOrWhiteSpace(root)) freeBytes = new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex)
        {
            LogService.Write("Lettura dello spazio libero per il riepilogo remoto non riuscita.", ex);
        }

        return new MachinePreflightSnapshot(hasBattery, isOnBattery, batteryPercentage, freeBytes);
    }

    internal static (long TotalBytes, int KnownCount, int UnknownCount) CalculatePackageSize(
        IReadOnlyList<UpdateItem> selectedItems)
    {
        long total = 0;
        var known = 0;
        foreach (var item in selectedItems)
        {
            var bytes = item.DownloadSizeBytes > 0 ? item.DownloadSizeBytes : ParseSize(item.Size);
            if (bytes <= 0) continue;
            total += bytes;
            known++;
        }
        return (total, known, selectedItems.Count - known);
    }

    internal static bool OnVerifiedAcPower() => TryGetPowerStatus(out var power) && power.ACLineStatus == 1;

    private static bool TryGetPowerStatus(out SystemPowerStatus status)
    {
        status = default;
        try { return OperatingSystem.IsWindows() && GetSystemPowerStatus(out status); }
        catch { return false; }
    }

    private static long ParseSize(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value == "—") return 0;
        var parts = value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !double.TryParse(parts[0].Replace(',', '.'),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var amount)) return 0;
        var multiplier = parts[1].ToUpperInvariant() switch
        {
            "KB" => 1024d,
            "MB" => 1024d * 1024,
            "GB" => 1024d * 1024 * 1024,
            "TB" => 1024d * 1024 * 1024 * 1024,
            _ => 1d
        };
        return (long)Math.Max(0, amount * multiplier);
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.#} {units[unit]}";
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }
}
