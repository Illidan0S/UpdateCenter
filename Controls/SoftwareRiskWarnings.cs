using System.Globalization;
using System.Windows.Data;
using UpdateCenter.Models;
using UpdateCenter.Services;

namespace UpdateCenter.Controls;

// Keep real items as binding sources so a language change refreshes the text.
// The count binding invalidates this projection as filtering changes the group.
public sealed class SoftwareRiskWarnings : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values[0] is not CollectionViewGroup { Name: true } group || values[1] is not int count || count <= 0)
            return Array.Empty<UpdateItem>();

        return group.Items.OfType<UpdateItem>()
            .Where(item => !item.IsVendorDriver && item.RequiresRiskConfirmation)
            .DistinctBy(item => item.SelectionWarning, StringComparer.Ordinal).ToArray();
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

// Only shorten a pending warning. Once a result arrives its actual explanation
// takes precedence, even if the package still requires individual consent.
public sealed class PendingRiskSummary : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var details = values[1] as string ?? "";
        if (values[0] is not string status || status != LocalizationService.Text("Conferma richiesta", "Confirmation required"))
            return details;

        return values[2] switch
        {
            WinGetScopeBinding { VersionedNsis: not null } => LocalizationService.Text(
                "Rimozione prima di UAC", "Uninstall before UAC"),
            WinGetScopeBinding { UserMsi: not null } => LocalizationService.Text(
                "Rimozione e PATH utente", "Removal and user PATH"),
            WinGetScopeBinding { BurnChain: not null } => LocalizationService.Text(
                "Componenti di sistema e PATH", "System components and PATH"),
            WinGetScopeBinding { CompanionMsi: not null } => LocalizationService.Text(
                "Interruzione del servizio", "Service interruption"),
            _ when details == LocalizationService.Translate(LocalizationService.InstallerRemovalRiskMessage) =>
                values[3] as string ?? details,
            _ => details
        };
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
