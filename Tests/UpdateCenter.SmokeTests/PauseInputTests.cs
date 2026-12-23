using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UpdateCenter;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static RunnerWaitTests;

internal static class PauseInputTests
{
    internal static void Run()
    {
        Check(AppPaths.DataDirectory != AppPaths.ResolveDefaultRoot(), "Production root selected.");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = VisualQaSafety.CreateApplication();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    foreach (var language in new[] { "it", "en" })
                    {
                        LocalizationService.Initialize(language);
                        foreach (var key in new[] { Key.Return, Key.Space }) Verify(key);
                    }
                }
                finally { app.Shutdown(); }
            }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Check(thread.Join(TimeSpan.FromSeconds(15)), "Pause input checks timed out.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void Verify(Key key)
    {
        var vm = new MainViewModel(null!);
        var controller = new UpdatePauseController();
        try
        {
            typeof(MainViewModel).GetField("_activePauseController", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(vm, controller);
            DialogUiFixture.Set(vm, "IsBusy", true);
            var window = new UpdateProgressWindow(vm);
            var button = (Button)window.FindName("PauseButton");
            var close = (Button)window.FindName("HeaderCloseButton");
            var source = new DetachedSource { RootVisual = window };

            void Send(RoutedEvent route, bool repeat = false)
            {
                var input = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = route };
                if (repeat)
                {
                    typeof(KeyEventArgs).GetMethod("SetRepeat", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(input, [true]);
                    Check(input.IsRepeat, "Invalid repeat fixture.");
                }
                button.RaiseEvent(input);
                // RaiseEvent does not pair the preview and bubble routes. Never run the
                // native Space handler here because ButtonBase can capture the real mouse.
                if (!input.Handled && key == Key.Return)
                {
                    input.RoutedEvent = route == Keyboard.PreviewKeyDownEvent ? Keyboard.KeyDownEvent : Keyboard.KeyUpEvent;
                    button.RaiseEvent(input);
                }
                if (key == Key.Space) Check(input.Handled, "Space reached native mouse capture.");
            }

            // A detached visual has no rendering loop to flush pending bindings.
            void Bind()
            {
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                Check(button.GetBindingExpression(UIElement.IsEnabledProperty)?.Status == System.Windows.Data.BindingStatus.Active,
                    "Detached button binding did not attach.");
            }
            Bind();
            var clicks = 0;
            button.Click += (_, _) => clicks++;
            Send(Keyboard.PreviewKeyDownEvent);
            for (var i = 0; i < 4; i++) Send(Keyboard.PreviewKeyDownEvent, repeat: true);
            Send(Keyboard.PreviewKeyUpEvent);
            Check(vm.IsUpdatePauseRequested && clicks == 1, $"{key} did not request pause exactly once.");
            vm.ToggleUpdatePause();
            Check(vm.IsUpdatePauseRequested && !vm.CanPauseUpdates, "Second command withdrew a pending pause.");
            Check(controller.CheckBoundary() == PauseDecision.Paused, "Runner did not confirm the requested pause.");
            vm.ApplyInstallationProgress([], new() { State = "Paused" });
            Bind();
            Check(vm.IsUpdatePaused && button.IsEnabled && (string)button.Content == LocalizationService.Text("Riprendi", "Resume"),
                "Confirmed pause cannot be resumed.");

            // A held key can repeat after the button is re-enabled or receives focus again.
            for (var i = 0; i < 4; i++) Send(Keyboard.PreviewKeyDownEvent, repeat: true);
            Send(Keyboard.PreviewKeyUpEvent);
            Check(vm.IsUpdatePauseRequested, $"Held {key} resumed the queue.");

            Send(Keyboard.PreviewKeyDownEvent);
            button.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, button, close)
                { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            Send(Keyboard.PreviewKeyUpEvent);
            Check(vm.IsUpdatePauseRequested, $"{key} was accepted across a focus change.");

            foreach (var count in new[] { 1, 2 })
            {
                var mouse = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent };
                typeof(MouseButtonEventArgs).GetProperty(nameof(mouse.ClickCount))!.SetValue(mouse, count);
                button.RaiseEvent(mouse);
                Check(mouse.Handled == (count == 2), "Pause button must reject only the second mouse press.");
            }
            Send(Keyboard.PreviewKeyDownEvent);
            Send(Keyboard.PreviewKeyUpEvent);
            Bind();
            Check(!vm.IsUpdatePauseRequested && !button.IsEnabled && clicks == 2, $"Fresh {key} did not resume exactly once.");
            Check(controller.CheckBoundary() == PauseDecision.Resumed, "Fresh input did not reach the runner.");
            vm.ApplyInstallationProgress([], new() { State = "Paused" });
            Bind();
            Check(!button.IsEnabled, "Stale paused snapshot re-enabled the button.");
            vm.ApplyInstallationProgress([], new() { State = "Running" });
            Bind();
            Check(button.IsEnabled && !vm.IsUpdatePaused, "Cannot request pause again after actual resume.");
            Check(!window.IsVisible && PresentationSource.FromVisual(window) is null, "Fixture acquired a native window.");
            Console.WriteLine($"PASS pause input {LocalizationService.Culture.Name} {key}: repeat, focus loss, double click, fresh activation (synthetic only)");
        }
        finally { controller.Cleanup(); }
    }

    // KeyEventArgs requires a source. No HWND, desktop focus or system input.
    private sealed class DetachedSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }
}
