using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

internal static class CopyChoiceUiTests
{
    private static readonly WinGetCopyChoice User = new("QA Editor", "1.2", "user", "x64", "QA.User", "");
    private static readonly WinGetCopyChoice Machine = new("QA Editor", "1.1", "machine", "x86", "QA.Machine", "") { AvailableVersion = "2.1" };
    private static readonly WinGetCopyChoice Unknown = new("QA Editor", "1.0", "", "", "QA.Unknown", "QA reason");

    internal static void Run()
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { Verify(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        Console.WriteLine("PASS explicit copy selection: IT/EN modal, scope, identity, ineligible copies, cancellation, stale rows and selection counts.");
    }

    private static UpdateItem Row(WinGetCopyChoice? selected = null) => new()
    {
        Id = "QA.Editor", Name = "QA Editor", Kind = UpdateKind.Software, CanInstall = selected is not null,
        CopyChoices = [User, Machine, Unknown], SelectedCopy = selected
    };

    private static void Verify()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // Load only resources. App.OnStartup would perform the user's configured scan.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "App.xaml"))) dir = dir.Parent;
        var root = XDocument.Load(Path.Combine(dir!.FullName, "App.xaml")).Root!;
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var resources = new XElement(ns + "ResourceDictionary", root.Attributes().Where(a => a.IsNamespaceDeclaration),
            root.Element(ns + "Application.Resources")!.Nodes());
        app.Resources = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(resources.ToString());
        try
        {
            foreach (var lang in new[] { "it", "en" })
            {
                LocalizationService.Initialize(lang);
                ThemeService.Apply(lang == "it" ? "Chiaro" : "Scuro");
                TypographyService.Apply("Grande");
                foreach (var accept in new[] { true, false })
                {
                    var dialog = new WinGetCopyWindow(Row(Machine)) { ShowInTaskbar = false,
                        WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000,
                        Width = accept ? 610 : 520, Height = accept ? 490 : 340 };
                    var text = lang == "it" ? "Scegli copia" : "Choose copy";
                    Assert(dialog.Title == text, "Picker title is not localized.");
                    Exception? modalFailure = null;
                    dialog.Loaded += (_, _) => dialog.Dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            var buttons = Descendants<RadioButton>(dialog).ToArray();
                            var confirm = (Button)dialog.FindName("ConfirmButton");
                            Assert(buttons.Length == 3 && buttons.All(b => b.IsChecked != true) && !confirm.IsEnabled,
                                "A copy was chosen without explicit input.");
                            Assert(!buttons[2].IsEnabled, "Unresolvable copy is selectable.");
                            var labels = Descendants<TextBlock>(dialog).Select(t => t.Text).ToArray();
                            foreach (var expected in new[] { "QA.Editor", "QA.User", "QA.Machine", "QA.Unknown", "x86", "x64",
                                "1.2", "1.1 → 2.1", lang == "it" ? "Tutti gli utenti" : "All users", "QA reason" })
                                Assert(labels.Any(t => t.Contains(expected)), $"Missing copy detail '{expected}'.");
                            buttons[0].IsChecked = true;
                            Assert(confirm.IsEnabled && !confirm.IsDefault, "Explicit selection didn't enable confirmation.");
                            if (accept) Capture(dialog, lang);
                            var finish = accept ? confirm : (Button)dialog.FindName("CancelButton");
                            finish.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        }
                        catch (Exception ex) { modalFailure = ex; dialog.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    var result = dialog.ShowDialog();
                    if (modalFailure is not null) throw modalFailure;
                    Assert(result == accept && dialog.ConfirmedCopy == (accept ? User : null), "Wrong copy or cancellation result.");
                }
            }
            var blocked = new WinGetCopyWindow(new UpdateItem {
                Name = "QA Editor", Id = "QA.Editor", Kind = UpdateKind.Software,
                CopyChoices = Enumerable.Range(0, 8).Select(n => Unknown with { LocalId = "QA." + n }).ToArray()
            }) { Width = 460, Height = 310, Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual };
            blocked.Show();
            try
            {
                blocked.UpdateLayout();
                var scroll = (ScrollViewer)blocked.FindName("CopyScroller");
                Assert(scroll.Focusable && scroll.IsTabStop && scroll.ScrollableHeight > 0 && scroll.Focus(),
                    "A keyboard user cannot reach the reasons for blocked copies.");
                scroll.PageDown();
                blocked.UpdateLayout();
                Assert(scroll.VerticalOffset > 0, "The blocked copies cannot be scrolled.");
            }
            finally { blocked.Close(); }
            var vm = new MainViewModel(ScanServices.Create());
            var row = Row();
            vm.Updates.Add(row);
            var selected = Row(Machine);
            Assert(vm.ApplyCopyResolution(row, selected), "Explicit selection was lost.");
            Assert(vm.ManagedUpdatesView.Contains(selected) && !vm.BlockedUpdatesView.Contains(selected) &&
                !selected.IsSelected && !vm.CanUpdate, "Copy bypassed install selection or stayed blocked.");
            selected.IsSelected = true;
            Assert(vm.CanUpdate, "The chosen copy could not be added to the installation plan.");
            Assert(!vm.ApplyCopyResolution(row, Row(User)) && ReferenceEquals(vm.Updates.Single(), selected),
                "Older scan/row replaced a newer decision.");
            vm.ApplyCopyResolution(selected, null);
            Assert(!vm.CanUpdate && vm.BlockedUpdatesView.Contains(selected) && selected.SelectedCopy is null &&
                !selected.HasCopyChoices, "Invalidated target remained actionable.");
        }
        finally { app.Shutdown(); }
    }

    private static void Capture(Window window, string language)
    {
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth,
            (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        var directory = Directory.CreateDirectory("_output/copy-choice-ui");
        using var file = File.Create(Path.Combine(directory.FullName, $"copy-choice-{language}.png"));
        png.Save(file);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Assert(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
