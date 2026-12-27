using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using UpdateCenter;
using UpdateCenter.Services;

internal static class Decision213Tests
{
    internal static void Run(Window owner)
    {
        foreach (var language in new[] { "it", "en" })
        {
            LocalizationService.Initialize(language);
            var italian = language == "it";
            var title = italian ? "Aggiornamenti rimandati" : "Deferred updates";
            var action = italian ? "Mostra di nuovo" : "Show again";
            var description = new string('A', 450);
            foreach (var kind in new[] { "choice", "warning", "info" })
            {
                var dialog = new DecisionDialog(title, description, kind == "info" ? null : action,
                    kind == "choice" ? ["Alpha", "Beta"] : null)
                {
                    Owner = owner, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000, Top = -20000
                };
                try
                {
                    dialog.Show();
                    dialog.UpdateLayout();
                    var accept = (Button)dialog.FindName("AcceptButton");
                    var dismiss = (Button)dialog.FindName("DismissButton");
                    var options = (ListBox)dialog.FindName("Options");
                    var expected = kind == "info" ? (italian ? "Chiudi" : "Close") : (italian ? "Annulla" : "Cancel");
                    if (!dismiss.IsCancel || !dismiss.IsVisible || !Equals(dismiss.Content, expected) ||
                        accept.IsDefault || accept.IsVisible != (kind != "info") ||
                        AutomationProperties.GetName(dialog) != title || AutomationProperties.GetHelpText(dialog) != description)
                        throw new Exception($"Unsafe or unlabelled decision UI: {language} {kind}");
                    if (kind == "choice")
                    {
                        if (accept.IsEnabled || !options.IsVisible || options.SelectedIndex != -1)
                            throw new Exception("Deferred choices must be explicit.");
                        options.SelectedIndex = 1;
                        if (!accept.IsEnabled) throw new Exception("Cannot restore an explicitly selected version.");
                    }
                    if (kind == "warning" && (!accept.IsEnabled || !Equals(accept.Content, action)))
                        throw new Exception("Missing named decision.");
                }
                finally { dialog.Close(); }
            }
        }
        LocalizationService.Initialize("it");
        Console.WriteLine("PASS 2.1.3 IT/EN cancel, explicit choices, accessible risk text and informational dialogs.");
    }
}
