using System.Windows;
using System.Windows.Controls;
using UpdateCenter.Models;
using UpdateCenter.Services;

namespace UpdateCenter;

public partial class WinGetCopyWindow : Window
{
    private WinGetCopyChoice? _choice;
    private readonly UpdateItem _item;
    private readonly bool _canChoose;
    internal WinGetCopyChoice? ConfirmedCopy { get; private set; }
    internal WinGetCopyChoice? RemovalToCheck { get; private set; }

    internal WinGetCopyWindow(UpdateItem item)
    {
        _item = item;
        InitializeComponent();
        DialogPresentation.Initialize(this, () => DialogResult = false, () => CancelButton);
        var eligible = item.CopyChoices.Count(c => c.Eligible);
        // A single already resolved target has nothing to choose. A legacy row
        // still awaiting explicit selection must never silently acquire consent.
        _canChoose = eligible > 1 || eligible == 1 && item.SelectedCopy is null;
        Title = _canChoose ? T("Scegli copia", "Choose copy") : T("Gestisci copie", "Manage copies");
        PackageNameText.Text = PackageTitle(item);
        if (_canChoose)
        {
            InstructionText.Text = T("Scegli l’installazione da aggiornare. Potrai includerla negli aggiornamenti dopo la verifica.",
                "Choose the installation to update. You can include it in your updates after verification.");
            CancelButton.Content = T("Annulla", "Cancel");
            ConfirmButton.Content = T("Usa questa copia", "Use this copy");
        }
        else
        {
            if (item.SelectedCopy is null)
                InstructionText.Text = T("Nessuna copia aggiornabile al momento.", "No installation can be updated at this time.");
            else InstructionText.Visibility = Visibility.Collapsed;
            ConfirmButton.Visibility = Visibility.Collapsed;
            CancelButton.Content = T("Chiudi", "Close");
            CancelButton.SetResourceReference(StyleProperty, "DialogPrimaryButton");
            if (item.CopyChoices.Count <= 2 && !item.HasSharedExecutable) Height = 470;
        }
        if (item.HasSharedExecutable)
        {
            SharedNotice.Visibility = Visibility.Visible;
            SharedText.Text = T("Più registrazioni usano lo stesso eseguibile. Rimuoverne una potrebbe eliminare anche la copia da conservare.",
                "Multiple registrations share an executable. Removing one could also remove the installation you want to keep.");
        }
        CopiesList.ItemsSource = item.CopyChoices.OrderByDescending(c => c == item.SelectedCopy)
            .ThenByDescending(c => c.Eligible)
            .Select(c => new CopyRow(item, c, _canChoose, PackageNameText.Text)).ToArray();
    }

    private static string PackageTitle(UpdateItem item)
    {
        var name = item.Name;
        if (item.SelectedCopy is { InstalledVersion.Length: > 0 } selected &&
            name.Length > selected.InstalledVersion.Length + 1 &&
            name.EndsWith(" " + selected.InstalledVersion, StringComparison.Ordinal))
            return name[..^(selected.InstalledVersion.Length + 1)];
        return name;
    }

    private sealed class CopyRow(UpdateItem item, WinGetCopyChoice choice, bool canChoose, string title)
    {
        public bool Current => choice == item.SelectedCopy;
        public bool Selectable => canChoose && choice.Eligible;
        public bool Removable => !item.HasSharedExecutable && CopyRemovalService.IsCandidate(item, choice);
        public WinGetCopyChoice Choice => choice;
        private bool UseVersionHeading => !canChoose && choice.Name == title + " " + choice.InstalledVersion;
        public string Heading => UseVersionHeading ? T("Versione ", "Version ") + choice.InstalledVersion :
            string.IsNullOrWhiteSpace(choice.Name) ? T("Installazione", "Installation") : choice.Name;
        public string Badge => item.IsCopyAutoSelected ? T("Scelta automaticamente", "Chosen automatically") :
            T("Copia scelta", "Selected copy");
        private string Versions => Field(choice.InstalledVersion) +
            (!choice.Eligible || choice.AvailableVersion.Length == 0 ? "" : " → " + choice.AvailableVersion);
        public string Version => canChoose ? string.Join(" · ", ScopeLabel(choice.Scope), Versions, Field(choice.Architecture)) :
            UseVersionHeading && Current && choice.AvailableVersion.Length > 0 ?
                T($"Aggiornamento alla {choice.AvailableVersion}", $"Update to {choice.AvailableVersion}") :
            !choice.Eligible && choice.Name.EndsWith(" " + choice.InstalledVersion, StringComparison.Ordinal) ?
                ScopeLabel(choice.Scope) : Versions;
        public string Details => string.Join(" · ", Field(choice.Name), ScopeLabel(choice.Scope), Versions,
            T("Architettura ", "Architecture ") + Field(choice.Architecture));
        public string Identity => T("ID locale ", "Local ID ") + Field(choice.LocalId);
        public string PackageId => T("ID pacchetto ", "Package ID ") + Field(item.Id);
        public string Reason => LocalizationService.Translate(choice.BlockReason);
        public string Note => Current || Selectable ? "" :
            item.HasSharedExecutable ? T("Disinstallazione separata non disponibile.", "Cannot be uninstalled separately.") :
            item.IsCopyAutoSelected ? T("Questa copia non verrà aggiornata.", "This installation will not be updated.") : Reason;
        public bool HasNote => Note.Length > 0;
        public bool ShowReason => Reason.Length > 0 && Reason != Note;
        public string Location { get; } = DisplayFolder(choice);
        public bool HasLocation => Location.Length > 0;
        public string AccessibleLabel => string.Join(". ", new[] { Details, Current ? Badge : "", Location, Identity, Note }.Where(s => s.Length > 0));
        public string DetailsLabel => T("Dettagli tecnici", "Technical details") + " · " + AccessibleLabel;
        public string RemovalText => T("Verifica disinstallazione…", "Check uninstall options…");
        public string RemovalLabel => $"{RemovalText} · {AccessibleLabel}";
        public string RemovalHint => T("Controlla se questa copia può essere rimossa separatamente. Per disinstallare serve una conferma distinta.",
            "Check whether this copy can be removed separately. Uninstalling requires separate confirmation.");

        private static string Field(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
        private static string ScopeLabel(string scope) => scope.ToLowerInvariant() switch
        {
            "user" => T("Utente corrente", "Current user"),
            "machine" => T("Tutti gli utenti", "All users"),
            _ => T("Ambito sconosciuto", "Unknown scope")
        };
    }

    private static string T(string it, string en) => LocalizationService.Text(it, en);

    private void Row_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || sender is not Grid grid) return;
        var button = grid.Children.OfType<Button>().Single();
        bool stack = e.NewSize.Width < 540;
        Grid.SetRow(button, stack ? 1 : 0);
        Grid.SetColumn(button, stack ? 0 : 1);
        button.Margin = stack ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0);
    }

    // Display only. Never open this path or pass it to the removal service.
    private static string DisplayFolder(WinGetCopyChoice choice)
    {
        if (!WinGetScopeGuard.ValidLocalId(choice.LocalId, choice.Scope) ||
            choice.LocalId.Split('\\') is not ["ARP", "User" or "Machine", "X64" or "X86", var key]) return "";
        try
        {
            using var hive = Microsoft.Win32.RegistryKey.OpenBaseKey(choice.Scope == "user"
                ? Microsoft.Win32.RegistryHive.CurrentUser : Microsoft.Win32.RegistryHive.LocalMachine,
                choice.LocalId.Contains(@"\X64\", StringComparison.Ordinal) ? Microsoft.Win32.RegistryView.Registry64 :
                    Microsoft.Win32.RegistryView.Registry32);
            using var app = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + key);
            if (app?.GetValue("DisplayVersion") as string != choice.InstalledVersion ||
                app.GetValue("InstallLocation", null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames)
                    is not string { Length: >= 4 and <= 400 } path ||
                !char.IsAsciiLetter(path[0]) || !path.AsSpan(1).StartsWith(@":\") ||
                path.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
                return "";
            return T("Cartella registrata · ", "Registered folder · ") + path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        { return ""; }
    }

    private void CheckRemoval_Click(object sender, RoutedEventArgs e)
    {
        if (_item.HasSharedExecutable || sender is not Button { IsEnabled: true, Tag: WinGetCopyChoice copy } ||
            !CopyRemovalService.IsCandidate(_item, copy)) return;
        if (copy == _choice)
        {
            DecisionDialog.Inform(this, Title, T("Hai scelto questa copia per l’aggiornamento. Scegli un’altra copia o riapri la finestra.",
                "You chose this copy to update. Choose a different copy or reopen this window."));
            return;
        }
        RemovalToCheck = copy;
        DialogResult = true;
    }

    private void Copy_Checked(object sender, RoutedEventArgs e)
    {
        if (!_canChoose) return;
        _choice = (sender as RadioButton)?.Tag as WinGetCopyChoice;
        ConfirmButton.IsEnabled = _choice?.Eligible == true && _item.CopyChoices.Contains(_choice);
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (!_canChoose || _choice is not { Eligible: true } || !_item.CopyChoices.Contains(_choice)) return;
        ConfirmedCopy = _choice;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
