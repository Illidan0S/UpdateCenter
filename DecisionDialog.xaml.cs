using System.Windows;
using System.Windows.Automation;
using UpdateCenter.Services;

namespace UpdateCenter;

internal partial class DecisionDialog : Window
{
    internal DecisionDialog(string title, string message, string? action, string[]? options = null)
    {
        InitializeComponent();
        Title = "Update Center";
        Heading.Text = title;
        Explanation.Text = message;
        AutomationProperties.SetName(this, title);
        AutomationProperties.SetHelpText(this, message);
        DismissButton.Content = action == null ? LocalizationService.Text("Chiudi", "Close")
            : LocalizationService.Text("Annulla", "Cancel");
        AcceptButton.Content = action;
        if (action == null) AcceptButton.Visibility = Visibility.Collapsed;
        if (options != null || action == null)
        {
            Notice.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SurfaceAltBrush");
            Notice.BorderThickness = new Thickness(0);
        }
        if (options != null)
        {
            Options.Visibility = Visibility.Visible;
            Options.ItemsSource = options;
            AcceptButton.IsEnabled = false;
            Options.SelectionChanged += (_, _) => AcceptButton.IsEnabled = Options.SelectedIndex >= 0;
        }
        if (options != null || message.Length > 360) { Width = 650; Height = 510; }
        DialogPresentation.Initialize(this, () => DialogResult = false, () => DismissButton);
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (AcceptButton.IsEnabled && AcceptButton.IsVisible) DialogResult = true;
    }

    internal static bool Ask(Window owner, string title, string message, string acceptLabel) =>
        new DecisionDialog(title, message, acceptLabel) { Owner = owner }.ShowDialog() == true;

    internal static void Inform(Window owner, string title, string message) =>
        new DecisionDialog(title, message, null) { Owner = owner }.ShowDialog();

    internal static int Choose(Window owner, string title, string message, string action, string[] options)
    {
        var dialog = new DecisionDialog(title, message, action, options) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.Options.SelectedIndex : -1;
    }
}
