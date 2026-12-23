using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UpdateCenter;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static RunnerWaitTests;

internal static class CancelInputTests
{
    internal static void Run()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root selected.");
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = VisualQaSafety.CreateApplication();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    foreach (var language in new[] { "it", "en" })
                    foreach (var theme in new[] { "Chiaro", "Scuro" })
                    {
                        LocalizationService.Initialize(language);
                        ThemeService.Apply(theme);
                        Verify(language, theme);
                        VerifyLateConfirmation();
                    }
                }
                finally { app.Shutdown(); }
            }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Check(thread.Join(TimeSpan.FromSeconds(25)), "Cancel input checks timed out.");
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static void Verify(string language, string theme)
    {
        var vm = new MainViewModel(null!);
        using var controller = new UpdatePauseController();
        typeof(MainViewModel).GetField("_activePauseController", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(vm, controller);
        DialogUiFixture.Set(vm, "IsBusy", true);
        var expected = language == "it" ? "Annulla rimanenti" : "Cancel remaining";
        var decisions = new Queue<bool?>([false, null, true]);
        var prompts = 0;
        var items = DialogUiFixture.Items(5);
        Button cancel = null!;
        var window = new UpdateProgressWindow(vm, items, Confirm);
        LocalizationService.ApplyTo(window);
        cancel = window.FindName("CancelRemainingButton") as Button
            ?? throw new InvalidOperationException("No Cancel remaining action in progress window.");
        var pause = (Button)window.FindName("PauseButton");

        bool? Confirm(WinGetProcessRecoveryWindow dialog)
        {
            prompts++;
            Check(!dialog.IsVisible && PresentationSource.FromVisual(dialog) is null, "Prompt acquired a native window.");
            Check(!vm.CanPauseUpdates && !vm.CanCancelRemaining, "Queue controls active during confirmation.");
            LocalizationService.ApplyTo(dialog);
            var keep = (Button)dialog.FindName("CancelButton");
            var accept = (Button)dialog.FindName("ConfirmButton");
            Check(keep.IsDefault && !accept.IsDefault && (string)accept.Content == expected &&
                (string)keep.Content == (language == "it" ? "Mantieni la coda" : "Keep queue"),
                "Confirmation has an unsafe default or ambiguous choices.");
            // At minimum size a new prompt may occupy the original click location.
            var secondPress = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseDownEvent };
            typeof(MouseButtonEventArgs).GetProperty(nameof(secondPress.ClickCount))!.SetValue(secondPress, 2);
            accept.RaiseEvent(secondPress);
            Check(secondPress.Handled, "A double click could also accept the confirmation.");
            var text = ((TextBlock)dialog.FindName("MessageText")).Text;
            Check(text.Contains(language == "it" ? "verificato" : "verified") &&
                text.Contains(language == "it" ? "tentativi" : "retries"), "Confirmation omits verification or retries.");
            if (prompts == 1) Click(cancel); // A nested event must not open another dialog.
            return decisions.Dequeue();
        }

        Bind(window);
        Check(cancel.IsEnabled && cancel.Visibility == Visibility.Visible && cancel.IsTabStop && cancel.Focusable &&
            !cancel.IsDefault && !cancel.IsCancel && (string)cancel.Content == expected &&
            AutomationProperties.GetName(cancel) == expected, "Cancel action is unavailable or not accessible.");
        foreach (var size in new[] { "Media", "Grande" })
        {
            TypographyService.Apply(size);
            foreach (var width in new[] { 480, 720 })
                Layout(window, width, [pause, cancel], $"{language}-{theme}-{size}-{width}");
        }
        Click(cancel);
        Bind(window);
        Check(prompts == 1 && !vm.IsCancelRemainingRequested && cancel.IsEnabled && pause.IsEnabled,
            "Declining cancellation altered the queue or reopened the prompt.");
        vm.ToggleUpdatePause();
        Check(controller.CheckBoundary() == PauseDecision.Paused, "Paused fixture was not confirmed.");
        vm.ApplyInstallationProgress(items, new() { State = "Paused", Total = 5 });
        Bind(window);
        Check(cancel.IsEnabled && pause.IsEnabled, "Cannot cancel from confirmed pause.");
        Click(cancel);
        Bind(window);
        Check(prompts == 2 && !vm.IsCancelRemainingRequested && controller.CheckBoundary() == PauseDecision.Paused,
            "Closing the prompt changed a confirmed pause.");

        var source = new DetachedSource { RootVisual = window };
        var key = language == "it" ? Key.Return : Key.Space;
        void Send(RoutedEvent route)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = route };
            cancel.RaiseEvent(args);
            Check(args.Handled, "Cancel keyboard gesture bypassed input protection.");
        }
        Send(Keyboard.PreviewKeyDownEvent);
        cancel.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, cancel, pause)
            { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        Send(Keyboard.PreviewKeyUpEvent);
        Check(prompts == 2, "Gesture across a focus change opened a confirmation.");
        Send(Keyboard.PreviewKeyDownEvent);
        Send(Keyboard.PreviewKeyUpEvent);
        Bind(window);
        Click(cancel);
        Check(prompts == 3 && vm.IsCancelRemainingRequested && !cancel.IsEnabled && !pause.IsEnabled &&
            (string)cancel.Content == (language == "it" ? "Annullamento richiesto" : "Cancellation requested"),
            "A confirmed request was lost or repeated, or did not disable queue controls.");
        Check(!window.IsVisible && PresentationSource.FromVisual(window) is null, "Progress acquired a native window.");
        Console.WriteLine($"PASS cancel input {language} {theme}, 480/720, medium/large text (detached WPF)");
    }

    private static void VerifyLateConfirmation()
    {
        var vm = new MainViewModel(null!);
        using var original = new UpdatePauseController();
        using var replacement = new UpdatePauseController();
        var active = typeof(MainViewModel).GetField("_activePauseController", BindingFlags.Instance | BindingFlags.NonPublic)!;
        active.SetValue(vm, original);
        DialogUiFixture.Set(vm, "IsBusy", true);
        var prompts = 0;
        var window = new UpdateProgressWindow(vm, DialogUiFixture.Items(5), _ =>
        {
            prompts++;
            // A nested dispatcher frame can finish one session and replace it.
            active.SetValue(vm, replacement);
            return true;
        });
        Bind(window);
        Click((Button)window.FindName("CancelRemainingButton"));
        Check(prompts == 1 && original.CheckBoundary() == PauseDecision.Continue &&
            replacement.CheckBoundary() == PauseDecision.Continue && vm.CanCancelRemaining,
            "Late confirmation cancelled a different session or left controls disabled.");
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed class DetachedSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }

    private static void Bind(Window window) => window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    private static void Layout(Window window, int width, Button[] buttons, string name)
    {
        // Only the real footer is rendered. The Window is never shown or activated.
        var footer = (Border)((Grid)window.FindName("DialogFooter")).Parent;
        var available = width - 2; // The outer border consumes one unit per side.
        // Settle templates, inherited font sizes and content bindings before capture.
        for (var pass = 0; pass < 2; pass++)
        {
            Bind(window);
            footer.Measure(new Size(available, double.PositiveInfinity));
            footer.Arrange(new Rect(0, 0, available, footer.DesiredSize.Height));
            footer.UpdateLayout();
        }
        var bounds = buttons.Select(button => button.TransformToAncestor(footer)
            .TransformBounds(new Rect(button.RenderSize))).ToArray();
        Check(bounds.All(b => b.Width > 0 && b.Height > 0 && b.Left >= 0 && b.Right <= available + 1 &&
            b.Top >= 0 && b.Bottom <= footer.ActualHeight + 1) && !bounds[0].IntersectsWith(bounds[1]),
            $"Clipped or overlapping controls: {name}");
        var image = new RenderTargetBitmap(available, (int)Math.Ceiling(footer.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(footer);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(AppPaths.DataDirectory, "cancel-footer-" + name + ".png"));
        png.Save(file);
    }
}
