using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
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
                CheckSingleTarget(lang);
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
                            Assert(buttons.Length == 2 && buttons.All(b => b.IsChecked != true && b.IsEnabled) &&
                                buttons.All(b => !Equals(b.Tag, Unknown)) && !confirm.IsEnabled,
                                "A copy was chosen without explicit input.");
                            var inspect = Descendants<Expander>(dialog).ToArray();
                            Assert(inspect.Length == 3 && inspect.All(b => !b.IsExpanded), "Technical details must start collapsed.");
                            foreach (var expander in inspect) expander.IsExpanded = true;
                            dialog.UpdateLayout();
                            var labels = Descendants<TextBlock>(dialog).Select(t => t.Text).ToArray();
                            foreach (var expected in new[] { "QA.Editor", "QA.User", "QA.Machine", "QA.Unknown", "x86", "x64",
                                "1.2", "1.1 → 2.1", lang == "it" ? "Tutti gli utenti" : "All users", "QA reason" })
                                Assert(labels.Any(t => t.Contains(expected)), $"Missing copy detail '{expected}'.");
                            foreach (var expander in inspect) expander.IsExpanded = false;
                            buttons.Single(b => Equals(b.Tag, User)).IsChecked = true;
                            dialog.UpdateLayout();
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
            Assert(vm.ManagedUpdatesView.Contains(row) && !vm.BlockedUpdatesView.Contains(row) &&
                row.NeedsCopyChoice && !vm.CanUpdate && !row.IsSelected &&
                vm.SelectedCount == 0 && vm.HomeActionableCount == 0 && !vm.CanSelectVisibleStandard,
                "Unresolved but eligible copies must be in the main view without entering the queue.");
            vm.SetVisibleStandardSelected(true);
            Assert(!row.CanInstall && !row.IsSelected && vm.SelectedItems.Count == 0,
                "Select all bypassed the choice.");
            vm.SearchText = "does-not-match";
            Assert(!vm.ManagedUpdatesView.Contains(row) && !vm.BlockedUpdatesView.Contains(row), "Filtered copy leaked.");
            vm.SearchText = "";
            CheckRemovalPicker();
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
            var frame = new DispatcherFrame();
            Exception? failure = null;
            app.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await CheckInstallerInspection(burn: false);
                    await CheckInstallerInspection(burn: true);
                    await CheckRecheckAction();
                    await ScopeRecipeTests.RecheckBlockedOffer(true);
                    await CopyRemovalTests.RunAsync(checkViewModel: true);
                }
                catch (Exception ex) { failure = ex; }
                finally { frame.Continue = false; }
            });
            Dispatcher.PushFrame(frame);
            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
            Console.WriteLine("PASS MSI inspection: local IT/EN controls, separate consent, retry, cancellation, stale evidence and selection preservation.");
            Console.WriteLine("PASS paired packages: separate download consent, accessible IT/EN labels, cancellation and scoped evidence.");
            Console.WriteLine("PASS WinGet recheck: synthetic blocked rows, copy and inspection controls, busy state, IT/EN and both themes. No provider invoked.");
        }
        finally { app.Shutdown(); }
    }

    private static async Task CheckRecheckAction()
    {
        var item = new UpdateItem
        {
            Id = "Example.Editor", Name = "Example Editor", Source = "winget", Kind = UpdateKind.Software,
            InstalledVersion = "1.2.0", AvailableVersion = "1.3.0", WinGetClientVersion = "v1.30.320",
            CanInstall = false, IsSelected = false
        };
        var vm = new MainViewModel(null!);
        vm.Updates.Add(item);
        var window = new MainWindow(null, vm) { ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, Width = 1130, Height = 750 };
        VisualQaSafety.Attach(window);
        void Call(string method, params object?[] args) =>
            typeof(MainWindow).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, args);
        var grid = (DataGrid)window.FindName("BlockedUpdatesGrid");
        Button Action(string name) => Descendants<Button>(grid).Single(b => b.Name == name && b.DataContext == item);
        try
        {
            window.Show();
            Call("ShowPage", window.FindName("UpdatesPage"), "Aggiornamenti");
            vm.IsBlockedUpdatesExpanded = true;
            foreach (var lang in new[] { "it", "en" })
            foreach (var theme in new[] { "Chiaro", "Scuro" })
            {
                LocalizationService.Initialize(lang);
                ThemeService.Apply(theme);
                LocalizationService.ApplyTo(window);
                Call("UpdateNavigationLabels");
                vm.NotifyLanguageChanged();
                item.Status = LocalizationService.Text("Aggiornamento manuale", "Manual update");
                item.ResultDetails = LocalizationService.Text("Nessuna copia aggiornabile in sicurezza.",
                    "No installed copy can be safely updated.");
                item.CopyChoices = [Unknown, Unknown with { LocalId = "QA.Second" }];
                Call("UpdateAppearanceTheme");
                grid.ScrollIntoView(item);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var button = Action("RecheckWinGetButton");
                var label = lang == "it" ? "Ricontrolla" : "Check again";
                var help = AutomationProperties.GetHelpText(button);
                Assert(button.IsVisible && button.IsEnabled && button.IsTabStop && button.Focusable && !button.IsDefault &&
                    Equals(button.Content, label) && AutomationProperties.GetName(button) == $"{label} · {item.Name}" &&
                    button.GetBindingExpression(UIElement.VisibilityProperty)?.ParentBinding.Path.Path == nameof(UpdateItem.CanRecheckWinGet) &&
                    help.Contains("WinGet") && help.Contains(lang == "it" ? "Non installa" : "Nothing is installed") &&
                    help.Contains(lang == "it" ? "altre selezioni" : "other selections") && Equals(button.ToolTip, help),
                    "Blocked row recheck is inaccessible, incorrectly bound or mistranslated.");
                Assert(Action("ChooseCopyButton").IsVisible && !Action("InspectInstallerButton").IsVisible &&
                    button.Command is null && VisualQaSafety.ApplicationHandlers(button, ButtonBase.ClickEvent).Count == 0,
                    "Blocked copy picker hidden or production recheck handler left active.");
                Capture(window, $"recheck-{lang}-{theme}");
            }
            var busy = typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsBusy))!;
            busy.SetValue(vm, true);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert(!Action("RecheckWinGetButton").IsEnabled, "Recheck enabled while busy.");
            busy.SetValue(vm, false);
            var main = (DataGrid)window.FindName("UpdatesGrid");
            item.CopyChoices = [User, Unknown];
            item.Status = LocalizationService.Text("Scelta richiesta", "Choose a copy");
            item.ResultDetails = LocalizationService.Text("Scegli la copia da aggiornare.", "Choose the installation to update.");
            vm.Updates.Add(new UpdateItem { Name = "Standard editor", Kind = UpdateKind.Software, Id = "QA.Other", IsSelected = false });
            vm.Updates.Add(new UpdateItem { Name = "System tools", Kind = UpdateKind.Software, Id = "QA.Risk", RequiresRiskConfirmation = true });
            vm.NotifyCounts();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert(vm.ManagedUpdatesView.Contains(item) && !vm.BlockedUpdatesView.Contains(item) && main.Items.Contains(item) &&
                main.Items.Groups is { Count: 3 } groups && groups[0] is System.Windows.Data.CollectionViewGroup { Name: null } &&
                !item.CanInstall && !vm.CanUpdate, "Copy group is absent, misplaced, or preselected.");
            grid = main;
            grid.ScrollIntoView(item);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert(!Action("RecheckWinGetButton").IsVisible && Action("ChooseCopyButton").IsVisible &&
                AutomationProperties.GetName(Action("ChooseCopyButton")).Contains(item.Name),
                "Recheck overlaps an eligible copy.");
            Assert(((TextBlock)window.FindName("UpdateAvailabilityText")).Text == vm.CompactAvailability &&
                vm.CompactAvailability.Contains("Choose copy 1"), "Stale availability after a copy became eligible.");
            ((ScrollViewer)window.FindName("UpdatesSectionsViewport")).ScrollToHome();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Capture(window, "choice-main");
            LocalizationService.Initialize("it");
            ThemeService.Apply("Chiaro");
            LocalizationService.ApplyTo(window);
            Call("UpdateNavigationLabels");
            vm.NotifyLanguageChanged();
            Call("UpdateAppearanceTheme");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert(Descendants<TextBlock>(grid).Any(t => t.IsVisible && t.Text == "1 copia idonea su 2") &&
                ((TextBlock)window.FindName("UpdateAvailabilityText")).Text == vm.CompactAvailability,
                "Italian copy count or eligibility label was not refreshed.");
            Capture(window, "choice-main-it");
            item.CopyChoices = [];
            grid = (DataGrid)window.FindName("BlockedUpdatesGrid");
            vm.IsBlockedUpdatesExpanded = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            grid.ScrollIntoView(item);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert(Action("RecheckWinGetButton") is { IsVisible: true, IsEnabled: true } && !Action("ChooseCopyButton").IsVisible,
                "Blocked row without copies cannot be rechecked.");
            item.CompanionManifestDigest = new string('A', 64);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert(!Action("RecheckWinGetButton").IsVisible && Action("InspectInstallerButton").IsVisible &&
                !item.IsSelected && !item.CanInstall, "Recheck replaced inspection or authorized installation.");
            vm.Updates.Clear();
            var old = User with { Name = "Example 8.0.5", InstalledVersion = "8.0.5", BlockReason = "Versione precedente" };
            var active = Machine with { Name = "Example 9.0.1", InstalledVersion = "9.0.1", AvailableVersion = "9.0.4" };
            var resolved = new UpdateItem { Id = "QA.Example", Name = active.Name, Source = "winget", Kind = UpdateKind.Software,
                InstalledVersion = active.InstalledVersion, AvailableVersion = active.AvailableVersion,
                CopyChoices = [old, active], SelectedCopy = active, CanInstall = true, IsSelected = false, IsCopyAutoSelected = true };
            var shared = new UpdateItem { Id = "QA.Shared", Name = "Example Editor (User)", Source = "winget", Kind = UpdateKind.Software,
                InstalledVersion = User.InstalledVersion, AvailableVersion = "2.0", CopyChoices = [Unknown with { SharesExecutable = true }, User],
                SelectedCopy = User, CanInstall = true, IsSelected = false, IsCopyAutoSelected = true };
            vm.Updates.Add(resolved);
            vm.Updates.Add(shared);
            vm.NotifyCounts();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            main.ScrollIntoView(resolved);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var labels = Descendants<TextBlock>(main).Where(t => t.Name == "AutoCopySummary" && t.IsVisible).Select(t => t.Text).ToArray();
            Assert(labels.Length == 2 && labels.Any(t => t.Contains("Si aggiorna solo la 9.0.1")) &&
                labels.Any(t => t.Contains("Eseguibile condiviso")) && !vm.BlockedUpdatesView.Contains(resolved) &&
                !vm.BlockedUpdatesView.Contains(shared) && Descendants<Button>(main).Count(b => b.Name == "ChooseCopyButton" &&
                    b.IsVisible && Equals(b.Content, "Gestisci copie")) == 2, "A unique destination requires a visible, non-blocking notice.");
            vm.SetVisibleStandardSelected(true);
            Assert(vm.SelectedCount == 2 && resolved.SelectedCopy == active && shared.SelectedCopy == User,
                "The standard selection must keep the approved destination.");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Capture(window, "auto-main-it");
        }
        finally { window.Close(); }
    }

    private static void CheckSingleTarget(string lang)
    {
        var old = new WinGetCopyChoice("Example 8.0.5", "8.0.5", "machine", "x64", @"ARP\Machine\X64\Example8_is1",
            lang == "it" ? "Versione precedente separata" : "Separate older version");
        var active = old with { Name = "Example 9.0.1", InstalledVersion = "9.0.1", LocalId = @"ARP\Machine\X64\Example9_is1",
            BlockReason = "", AvailableVersion = "9.0.4" };
        var item = new UpdateItem { Name = active.Name, Id = "QA.Example", Source = "winget", Kind = UpdateKind.Software,
            CopyChoices = [old, active], SelectedCopy = active, CanInstall = true, IsSelected = false, IsCopyAutoSelected = true };
        var window = new WinGetCopyWindow(item) { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000, Top = -20000, Width = 670, Height = 470 };
        window.Show();
        try
        {
            window.UpdateLayout();
            Capture(window, "single-" + lang);
            Assert(window.Title == (lang == "it" ? "Gestisci copie" : "Manage copies") &&
                !Descendants<RadioButton>(window).Any() && !((Button)window.FindName("ConfirmButton")).IsVisible &&
                Descendants<TextBlock>(window).Any(t => t.IsVisible &&
                    t.Text == (lang == "it" ? "Scelta automaticamente" : "Chosen automatically")) &&
                Equals(((Button)window.FindName("CancelButton")).Content, lang == "it" ? "Chiudi" : "Close"),
                "A resolved single target cannot require another choice.");
            var expanders = Descendants<Expander>(window).ToArray();
            Assert(expanders.Length == 2 && expanders.All(e => !e.IsExpanded) &&
                AutomationProperties.GetName(expanders[0]).Contains(active.Name), "The selected copy must come first.");
            var check = Descendants<Button>(window).Single(b => b.Name == "CheckRemovalButton" && b.IsVisible);
            Assert(Equals(check.Tag, old) && !check.IsDefault && check.Focus(), "Only the sibling should be removable.");
            expanders[0].IsExpanded = true;
            window.Width = 380;
            window.Height = 300;
            window.UpdateLayout();
            var scroll = (ScrollViewer)window.FindName("CopyScroller");
            Assert(scroll.ScrollableWidth == 0 && scroll.ScrollableHeight > 0 &&
                Descendants<TextBlock>(expanders[0]).Any(t => t.Text.Contains(active.LocalId)) &&
                !item.IsSelected && window.RemovalToCheck is null && window.ConfirmedCopy is null,
                "Expanding the selected copy lost its identity or changed the plan.");
        }
        finally { window.Close(); }
        var legacy = old with { Scope = "user", LocalId = @"ARP\User\X64\ExampleLegacy", SharesExecutable = true,
            Name = "Example Editor 1.0", InstalledVersion = "1.0" };
        var user = active with { Scope = "user", Name = "Example Editor (User)", InstalledVersion = "2.0",
            LocalId = @"ARP\User\X64\ExampleCurrent", AvailableVersion = "2.1" };
        var shared = new UpdateItem { Name = user.Name, Id = "QA.ExampleEditor", Source = "winget", Kind = UpdateKind.Software,
            CopyChoices = [legacy, user], SelectedCopy = user, CanInstall = true, IsCopyAutoSelected = true };
        var sharedWindow = new WinGetCopyWindow(shared) { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000, Top = -20000 };
        sharedWindow.Show();
        try
        {
            sharedWindow.UpdateLayout();
            var notice = (TextBlock)sharedWindow.FindName("SharedText");
            Assert(notice.IsVisible && notice.Text.Contains(lang == "it" ? "stesso eseguibile" : "share an executable") &&
                !Descendants<RadioButton>(sharedWindow).Any() &&
                !Descendants<Button>(sharedWindow).Any(b => b.Name == "CheckRemovalButton" && b.IsVisible),
                "A shared application must show a reason instead of a removal action.");
            Capture(sharedWindow, "shared-" + lang);
        }
        finally { sharedWindow.Close(); }
    }

    private static void CheckRemovalPicker()
    {
        var old = new WinGetCopyChoice("Example 1", "1.0", "machine", "x64", @"ARP\Machine\X64\ExampleOne_is1", "Separate version")
            { AvailableVersion = "2.5" };
        var kept = old with { Name = "Example 2", InstalledVersion = "2.0", LocalId = @"ARP\Machine\X64\ExampleTwo_is1",
            BlockReason = "", AvailableVersion = "2.5" };
        var row = new UpdateItem { Name = "Example", Id = "QA.Example", Source = "winget", Kind = UpdateKind.Software,
            CopyChoices = [old, kept], SelectedCopy = kept, CanInstall = true, IsSelected = true };
        foreach (var lang in new[] { "it", "en" })
        {
            LocalizationService.Initialize(lang);
            ThemeService.Apply(lang == "it" ? "Chiaro" : "Scuro");
            var picker = new WinGetCopyWindow(row) { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000, Top = -20000 };
            Exception? error = null;
            picker.Loaded += (_, _) => picker.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    var check = Descendants<Button>(picker).Single(b => b.Name == "CheckRemovalButton" && b.IsVisible);
                    Assert(check.IsTabStop && !check.IsDefault && Equals(check.Tag, old) && !AutomationProperties.GetName(check).Contains("→") &&
                        AutomationProperties.GetName(check).Contains(old.LocalId) && !((Button)picker.FindName("ConfirmButton")).IsEnabled,
                        "Unsafe removal action or missing target.");
                    Capture(picker, "remove-" + lang);
                    check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }
                catch (Exception ex) { error = ex; picker.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            var ok = picker.ShowDialog();
            if (error is not null) throw error;
            Assert(ok == true && picker.RemovalToCheck == old && picker.ConfirmedCopy is null && row.SelectedCopy == kept && row.IsSelected,
                "An inspection request changed the update.");
            var plan = new CopyRemovalPlan(old, new CopyRemovalFiles(@"C:\Program Files\ExampleOne", "Publisher", "Example", "Signer",
                "example.exe", "unins000.exe", "fixture"), [new(kept, @"C:\Program Files\ExampleTwo", "Other firm")]);
            var dialog = MainWindow.CopyRemovalDialog(plan);
            try
            {
                var terms = ((TextBlock)dialog.FindName("Explanation")).Text;
                Assert(new[] { old.Name, old.LocalId, "Publisher", "Signer", plan.Directory, "unins000.exe", "x64", kept.Name,
                    plan.Keep[0].Directory, lang == "it" ? "firmatari diversi" : "different signers" }.All(terms.Contains) &&
                    !((Button)dialog.FindName("AcceptButton")).IsDefault && ((Button)dialog.FindName("DismissButton")).IsCancel,
                    "Uninstall consent is missing the exact target or is default.");
            }
            finally { dialog.Close(); }
        }
    }

    private static async Task CheckInstallerInspection(bool burn)
    {
        var digest = new string('A', 64);
        var capturePrefix = burn ? "burn" : "inspection";
        var binding = burn
            ? new WinGetScopeBinding("user", "QA.Workbench", "QA", "1.0", digest, "burn", "x64",
                "RemovesPreviousVersion", "elevatesSelf", RegisteredInstallerCategory: "burn",
                BurnChain: new("Example Workbench", "1.0", "2.0", digest, "{05DC4C01-728C-4D18-B229-13D0B3312BAF}",
                    digest, digest, digest, digest, digest))
            : new WinGetScopeBinding("machine", "QA.Workbench", "QA", "1.0", digest, "msi", "x64", "Safe");
        UpdateItem Offer(bool ready = false) => new()
        {
            Id = "Example.Workbench", Name = "Example Workbench", Kind = UpdateKind.Software, Source = "winget",
            InstalledVersion = "1.0", AvailableVersion = "2.0", CanInstall = ready, IsSelected = false,
            CompanionManifestDigest = ready ? "" : digest,
            InspectBurnChain = burn && !ready, RequiresRiskConfirmation = ready && burn,
            WinGetBinding = ready ? binding : null
        };
        var item = Offer();
        var vm = new MainViewModel(null!);
        vm.Updates.Add(item);
        var window = new MainWindow(null, vm) { ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, Width = 1130, Height = 750 };
        VisualQaSafety.Attach(window); // Suppress startup and all real provider/installer handlers.
        void Call(string method, params object?[] args) =>
            typeof(MainWindow).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, args);
        try
        {
            window.Show();
            Call("ShowPage", window.FindName("UpdatesPage"), "Aggiornamenti");
            vm.IsBlockedUpdatesExpanded = true;
            var grid = (DataGrid)window.FindName("BlockedUpdatesGrid");
            foreach (var lang in new[] { "it", "en" })
            {
                LocalizationService.Initialize(lang);
                ThemeService.Apply(lang == "it" ? "Chiaro" : "Scuro");
                LocalizationService.ApplyTo(window);
                Call("UpdateNavigationLabels");
                vm.NotifyLanguageChanged();
                item.Status = LocalizationService.Text("Da verificare", "Check required");
                item.ResultDetails = burn
                    ? LocalizationService.Text("Verifica i due pacchetti per controllare i componenti installati per tutti gli utenti.",
                        "Check both packages to verify the components installed for all users.")
                    : LocalizationService.Text(
                        "Verifica se l’MSI per il computer contiene l’aggiornamento dell’app MSIX installata. Richiede il download del pacchetto.",
                        "Check whether the machine MSI contains the update for the installed MSIX app. This requires a package download.");
                Call("UpdateAppearanceTheme"); // Refresh Fluent styles as well as labels, as the real theme picker does.
                grid.ScrollIntoView(item);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var button = Descendants<Button>(grid).Single(b => b.Name == "InspectInstallerButton" && b.DataContext == item);
                var label = burn ? lang == "it" ? "Verifica pacchetti" : "Check packages" : lang == "it" ? "Verifica MSI" : "Check MSI";
                var limit = burn ? "64 MiB" : "384 MiB";
                Assert(button.IsEnabled && button.IsVisible && button.Focusable && button.IsTabStop &&
                    Equals(button.Content, label) && AutomationProperties.GetName(button) == label &&
                    AutomationProperties.GetHelpText(button).Contains(limit), "Inspection action unavailable or mislabeled.");
                item.CopyChoices = [Unknown];
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert(!item.CanInspectInstaller && button.Visibility == Visibility.Collapsed, "Overlapping copy and MSI actions.");
                item.CopyChoices = [];
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert(button.IsVisible, "Inspection did not return after copy selection cleared.");
                Capture(window, capturePrefix + "-row-" + lang);
                var dialog = MainWindow.InstallerInspectionDialog(item);
                dialog.Owner = window;
                dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                dialog.Left = dialog.Top = -20000;
                var message = ((TextBlock)dialog.FindName("Explanation")).Text;
                Assert(message.Contains(item.Id) && message.Contains(limit) && message.Contains("WinGet") &&
                    message.Contains(lang == "it" ? "conferma separata" : "separate confirmation") &&
                    ((Button)dialog.FindName("DismissButton")).IsCancel && !((Button)dialog.FindName("AcceptButton")).IsDefault,
                    "Missing scope of consent or unsafe keyboard default.");
                if (burn)
                    Assert(message.Contains("32 MiB") && !message.Contains("384 MiB") && message.Contains("PATH") &&
                        message.Contains("UAC") && message.Contains(lang == "it" ? "tutti gli utenti" : "all users") &&
                        message.Contains(lang == "it" ? "senza eseguirli" : "without running them") &&
                        AutomationProperties.GetHelpText(dialog) == message, "Incomplete package verification notice.");
                Exception? failure = null;
                dialog.Loaded += (_, _) => dialog.Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        Capture(dialog, capturePrefix + "-consent-" + lang);
                        ((Button)dialog.FindName("DismissButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    }
                    catch (Exception ex) { failure = ex; dialog.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert(dialog.ShowDialog() == false, "Dismissal authorized verification.");
                if (failure is not null) throw failure;
            }
            var serialized = System.Text.Json.JsonSerializer.Serialize(item);
            Assert(!serialized.Contains(nameof(UpdateItem.CompanionManifestDigest)) &&
                !serialized.Contains(nameof(UpdateItem.InspectBurnChain)) &&
                !serialized.Contains(nameof(UpdateItem.CanInspectInstaller)), "Local hint leaked into the wire format.");
            var other = Row(Machine);
            other.IsSelected = true;
            vm.Updates.Add(other);
            var calls = 0;
            Task<UpdateItem?> Resolve(UpdateItem row, CancellationToken token, bool silent)
            {
                calls++;
                return Task.FromResult<UpdateItem?>(silent && row == item ? Offer(true) : null);
            }
            vm.Settings.SilentSoftwareInstall = false;
            await vm.InspectInstallerAsync(item, digest, Resolve);
            Assert(calls == 0 && !vm.IsBusy, "Silent mode disabled but download started.");
            vm.Settings.SilentSoftwareInstall = true;
            await vm.InspectInstallerAsync(item, digest, (_, _, _) => Task.FromResult<UpdateItem?>(null));
            Assert(item.CanInspectInstaller && vm.BlockedUpdatesView.Contains(item) && !item.IsSelected,
                "Failed verification lost retry or authorized installation.");
            var pending = new TaskCompletionSource<UpdateItem?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var operation = vm.InspectInstallerAsync(item, digest, (_, _, _) => pending.Task);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var cancel = (Button)window.FindName("CancelInspectionButton");
            Assert(vm.IsBusy && vm.IsInspectingInstaller && cancel.IsVisible && cancel.IsEnabled &&
                cancel.Focusable && cancel.IsTabStop && !vm.CanUpdate, "Missing accessible cancellation or busy guard.");
            vm.CancelInstallerInspection();
            await operation.WaitAsync(TimeSpan.FromSeconds(10));
            pending.SetResult(Offer(true));
            Assert(!vm.IsBusy && !vm.IsInspectingInstaller && item.CanInspectInstaller && vm.Updates.Contains(item),
                "Cancelled verification applied a late response.");
            var changed = new TaskCompletionSource<UpdateItem?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stale = vm.InspectInstallerAsync(item, digest, (_, _, _) => changed.Task);
            item.CompanionManifestDigest = new string('B', 64);
            changed.SetResult(Offer(true));
            await stale;
            Assert(vm.Updates.Contains(item), "Applied stale manifest.");
            item.CompanionManifestDigest = digest;
            if (burn)
            {
                var switched = new TaskCompletionSource<UpdateItem?>(TaskCreationOptions.RunContinuationsAsynchronously);
                var pendingCheck = vm.InspectInstallerAsync(item, digest, (_, _, _) => switched.Task);
                item.InspectBurnChain = false;
                switched.SetResult(Offer(true));
                await pendingCheck;
                Assert(vm.Updates.Contains(item), "Verification survived a change of package type.");
                item.InspectBurnChain = true;
                var unsafeResult = Offer(true);
                unsafeResult.RequiresRiskConfirmation = false;
                await vm.InspectInstallerAsync(item, digest, (_, _, _) => Task.FromResult<UpdateItem?>(unsafeResult));
                Assert(vm.Updates.Contains(item), "Verification omitted removal consent.");
                unsafeResult.RequiresRiskConfirmation = true;
                unsafeResult.WinGetBinding = binding with { BurnChain = null };
                await vm.InspectInstallerAsync(item, digest, (_, _, _) => Task.FromResult<UpdateItem?>(unsafeResult));
                Assert(vm.Updates.Contains(item), "Verification accepted unrelated evidence.");
            }
            await vm.InspectInstallerAsync(item, digest, Resolve);
            var resolved = vm.Updates.Single(x => x.Id == item.Id);
            Assert(resolved != item && vm.ManagedUpdatesView.Contains(resolved) && !resolved.CanInspectInstaller &&
                !resolved.IsSelected && resolved.RequiresRiskConfirmation == burn &&
                vm.SelectedItems.SequenceEqual(new[] { other }), "Inspection changed selections.");
        }
        finally { window.Close(); }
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
