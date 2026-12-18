using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using UpdateCenter.Models;
using UpdateCenter.Services;

internal static class M8EWpfTests
{
    // Dedicated smoke process. Observe only its synthetic consent window, never a system prompt.
    internal static void Run()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root selected.");
        Check(Application.Current is null && WpfRunnerConsent.HasInteractiveSession(),
            "An interactive Windows session without an application host is required.");
        var id = Guid.NewGuid().ToString();
        RunnerPlanSnapshot[] plans =
        [
            RunnerPlanSnapshot.Create(new UpdatePlan { Items = [new PlanItem {
                Id = "Contoso.Tool", Name = "Synthetic software", Kind = "Software", Source = "winget",
                InstalledVersion = "1.0", AvailableVersion = "2.0" }] }, false),
            RunnerPlanSnapshot.Create(new UpdatePlan { CreateRestorePoint = true, Items = [new PlanItem {
                Id = id, Name = "Synthetic driver", Kind = "Driver", Source = "Windows Update",
                InstalledVersion = "1", AvailableVersion = "2", DriverInstallMode = DriverInstallModes.WindowsUpdate,
                WindowsUpdateId = id, WindowsUpdateRevision = 1, WindowsUpdateServerSelection = 2 }] }, true)
        ];
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var shown = 0;
        var closed = 0;
        Exception? error = null;
        EventManager.RegisterClassHandler(typeof(RunnerConfirmationWindow), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) =>
            {
                var window = (RunnerConfirmationWindow)sender;
                window.Closed += (_, _) => closed++;
                window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    try
                    {
                        shown++;
                        Check(window.IsVisible && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA,
                            "Missing interactive STA dialog.");
                        var panel = (DockPanel)window.Content;
                        var details = panel.Children.OfType<TextBox>().Single();
                        Check(details.IsReadOnly && plans.All(plan => details.Text.Contains(RunnerConsentPresentation.Describe(plan))),
                            "The summary did not show both immutable batches and their risks.");
                        var footer = panel.Children.OfType<StackPanel>().Single();
                        var ack = footer.Children.OfType<CheckBox>().Single();
                        var buttons = footer.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
                        var approve = buttons.Single(button => !button.IsCancel);
                        Check(buttons.Single(button => button.IsCancel).IsEnabled && !approve.IsDefault &&
                            !approve.IsEnabled && ack.IsChecked == false, "Unsafe initial confirmation state.");
                        ack.IsChecked = true;
                        Check(approve.IsEnabled, "Acknowledgement never enables confirmation.");
                        ack.IsChecked = false;
                        Check(!approve.IsEnabled, "Unchecking the acknowledgement retained authorization.");
                    }
                    catch (Exception ex) { error = ex; }
                    finally { cancel.Cancel(); }
                }));
            }));

        var granted = WpfRunnerConsent.ConfirmSession(plans, cancel.Token);
        if (error is not null) throw new InvalidOperationException("Consent window inspection failed.", error);
        Check(shown == 1 && closed == 1 && !granted && cancel.IsCancellationRequested,
            $"Expected one cancelled summary. Shown={shown}, closed={closed}, granted={granted}.");
        Console.WriteLine("PASS M8E one STA dialog, both frozen batches, explicit acknowledgement, cancelled without approval.");
    }

    // This dedicated process launches only the smoke harness's simulated runners.
    internal static bool ConfirmSyntheticBatch(IReadOnlyList<RunnerPlanSnapshot> plans, CancellationToken token)
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot() && plans.Count == 2 &&
            plans[0].Items.Single().Id == "Contoso.Tool" && plans[1].Items.Single().Kind == "Driver", "Not the fixture");
        var invoked = false;
        Exception? error = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        EventManager.RegisterClassHandler(typeof(RunnerConfirmationWindow), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) =>
            {
                var window = (RunnerConfirmationWindow)sender;
                window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    try
                    {
                        var panel = (DockPanel)window.Content;
                        var text = panel.Children.OfType<TextBox>().Single().Text;
                        Check(!invoked && plans.All(plan => text.Contains(RunnerConsentPresentation.Describe(plan))),
                            "Wrong synthetic plan");
                        var footer = panel.Children.OfType<StackPanel>().Single();
                        var approve = footer.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => !b.IsCancel);
                        Check(!approve.IsEnabled, "Confirmation was already enabled");
                        footer.Children.OfType<CheckBox>().Single().IsChecked = true;
                        Check(approve.IsEnabled, "Acknowledgement failed");
                        invoked = true;
                        approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch (Exception ex) { error = ex; deadline.Cancel(); }
                }));
            }));
        var result = WpfRunnerConsent.ConfirmSession(plans, deadline.Token);
        if (error is not null) throw error;
        Check(invoked && result, "The synthetic WPF click did not confirm both plans");
        return result;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
