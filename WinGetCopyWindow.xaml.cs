using System.Windows;
using System.Windows.Controls;
using UpdateCenter.Models;
using UpdateCenter.Services;

namespace UpdateCenter;

public partial class WinGetCopyWindow : Window
{
    private WinGetCopyChoice? _choice;
    internal WinGetCopyChoice? ConfirmedCopy { get; private set; }

    internal WinGetCopyWindow(UpdateItem item)
    {
        InitializeComponent();
        DialogPresentation.Initialize(this, () => DialogResult = false, () => CancelButton);
        Title = T("Scegli copia", "Choose copy");
        PackageNameText.Text = item.Name;
        PackageIdText.Text = item.Id;
        InstructionText.Text = item.CopyChoices.Any(c => c.Eligible)
            ? T("Scegli l’installazione da aggiornare. Potrai includerla negli aggiornamenti dopo la verifica.",
                "Choose the installation to update. You can include it in your updates after verification.")
            : T("WinGet ha trovato più installazioni. Consulta il motivo indicato per ciascuna copia.",
                "WinGet found multiple installations. See the reason listed for each copy.");
        CancelButton.Content = T("Annulla", "Cancel");
        ConfirmButton.Content = T("Usa questa copia", "Use this copy");
        CopiesList.ItemsSource = item.CopyChoices.Select(c => new CopyRow(c, Equals(c, item.SelectedCopy))).ToArray();
    }

    private sealed class CopyRow(WinGetCopyChoice choice, bool current)
    {
        public WinGetCopyChoice Choice => choice;
        public string Heading => string.IsNullOrWhiteSpace(choice.Name) ? T("Installazione", "Installation") : choice.Name;
        public string Details => string.Join(" · ", ScopeLabel(choice.Scope), T("Versione ", "Version ") + Field(choice.InstalledVersion) +
            (choice.AvailableVersion.Length == 0 ? "" : " → " + choice.AvailableVersion),
            T("Architettura ", "Architecture ") + Field(choice.Architecture));
        public string Identity => T("ID locale ", "Local ID ") + Field(choice.LocalId);
        public string Note => current ? T("Copia attualmente scelta", "Currently chosen copy") : LocalizationService.Translate(choice.BlockReason);
        public string AccessibleLabel => string.Join(". ", new[] { Heading, Details, Identity, Note }.Where(s => s.Length > 0));

        private static string Field(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
        private static string ScopeLabel(string scope) => scope.ToLowerInvariant() switch
        {
            "user" => T("Utente corrente", "Current user"),
            "machine" => T("Tutti gli utenti", "All users"),
            _ => T("Ambito sconosciuto", "Unknown scope")
        };
    }

    private static string T(string it, string en) => LocalizationService.Text(it, en);

    private void Copy_Checked(object sender, RoutedEventArgs e)
    {
        _choice = (sender as RadioButton)?.Tag as WinGetCopyChoice;
        ConfirmButton.IsEnabled = _choice?.Eligible == true;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (_choice is not { Eligible: true }) return;
        ConfirmedCopy = _choice;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
