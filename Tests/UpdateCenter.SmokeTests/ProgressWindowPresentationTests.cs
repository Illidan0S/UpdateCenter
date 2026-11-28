using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;
using static DialogUiFixture;

internal static class ProgressWindowPresentationTests
{
    public static void Run()
    {
        Require(GetCursorPos(out var previousPointer), "Cannot read the test desktop cursor");
        try
        {
            foreach (var locale in new[] { "it", "en" })
            foreach (var theme in new[] { "Chiaro", "Scuro" })
            {
                LocalizationService.Initialize(locale);
                ThemeService.Apply(theme);
                VerifyBatch(locale, theme);
            }
        }
        finally { SetCursorPos(previousPointer.X, previousPointer.Y); }
    }

    private static void VerifyBatch(string locale, string theme)
    {
        var owner = new MainWindow { Width = 940, Height = 670, Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        // Disable live startup and commands. Leave only the real recall button connected.
        VisualQaSafety.Sanitize(owner, handler => handler.Method.Name == "ShowProgress_Click");
        var vm = (MainViewModel)owner.DataContext;
        var items = Items(2);
        var pause = new UpdatePauseController();
        typeof(MainViewModel).GetField("_activePauseController", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, pause);
        Set(vm, "IsBusy", true);
        var progress = new UpdateProgressWindow(vm, items);
        try
        {
            owner.Show();
            Call(owner, "ShowPage", owner.FindName("UpdatesPage"), "Aggiornamenti");
            LocalizationService.ApplyTo(owner);
            progress.Owner = owner;
            owner.ShowProgressWindow(progress);
            Pump();
            var button = VisualQaSafety.Nodes(progress).OfType<Button>().Single(b => Equals(b.Content, "—"));
            var recall = Find<Button>(owner, "ShowProgressButton");
            var hwnd = new WindowInteropHelper(progress).Handle;
            if (locale == "it" && theme == "Chiaro")
            {
                var original = Bounds(hwnd);
                Require(progress.ResizeMode == ResizeMode.CanResizeWithGrip, "Manual resize unavailable");
                var grip = new NativePoint(original.Right - 7, original.Bottom - 7);
                var corner = new nint((grip.Y << 16) | (grip.X & 65535));
                var hit = SendMessage(hwnd, 0x84, 0, corner); // WM_NCHITTEST
                Require(hit == 17, $"Bottom-right grip returned native hit test {hit}");
                DragWithin(progress, grip, new NativePoint(grip.X - 42, grip.Y - 24));
                var resized = Bounds(hwnd);
                Require(resized.Right - resized.Left < original.Right - original.Left &&
                    resized.Bottom - resized.Top < original.Bottom - original.Top, "Resize did not change the HWND dimensions");
                var title = Find<TextBlock>(progress, "WindowTitleText");
                ClickScreen(progress, Center(title), twice: true);
                Pump();
                Require(!IsZoomed(hwnd) && Bounds(hwnd) == resized, "Title double-click moved or maximized the dialog");
                Console.WriteLine($"PASS NativeResizeAndTitle: {original} -> {resized}, HTBOTTOMRIGHT={hit}");
            }
            var before = Bounds(hwnd);
            var location = Center(button);
            var routedDowns = 0;
            button.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
                new MouseButtonEventHandler((_, _) => routedDowns++), true);
            ClickScreen(progress, location);
            Pump();
            Console.WriteLine($"Native minus: {locale}/{theme} hwnd={hwnd} before={before} after={Bounds(hwnd)} " +
                $"WPF={progress.WindowState} IsIconic={IsIconic(hwnd)} IsZoomed={IsZoomed(hwnd)} visible={IsWindowVisible(hwnd)} buttonDowns={routedDowns}");
            Require(routedDowns == 1 && !IsIconic(hwnd) && !progress.IsVisible && !IsWindowVisible(hwnd) && progress.WindowState == WindowState.Normal &&
                vm.IsBusy && progress.IsOperationInProgress && recall.IsVisible, "Minus lost the running batch or its recall button");
            Require(AutomationProperties.GetName(button) == LocalizationService.Translate("Nascondi avanzamento"), "Incorrect accessible hide label");
            Require(Equals(recall.Content, LocalizationService.Translate("Mostra avanzamento")), "Recall label has the wrong language");
            ClickScreen(owner, Center(recall));
            Pump();
            Require(progress.IsVisible && !recall.IsVisible && Bounds(hwnd) == before, "Physical recall changed geometry");

            // Both clicks are submitted while the foreground belongs to this test.
            // The second lands on an inert area of the test owner when the first hides the dialog.
            Require(Bounds(new WindowInteropHelper(owner).Handle).Contains(location), "Test owner must cover the second click");
            ClickScreen(progress, location, twice: true);
            Pump();
            Require(!progress.IsVisible && !IsZoomed(hwnd) && owner.WindowState == WindowState.Normal && recall.IsVisible,
                "Double click maximized or lost a window");
            Invoke(recall);

            for (var i = 0; i < (locale == "it" && theme == "Chiaro" ? 20 : 1); i++)
            {
                Invoke(button);
                Require(!progress.IsVisible && !IsIconic(hwnd) && recall.IsVisible, "Repeated hide failed");
                Invoke(recall);
                Require(progress.IsVisible && Bounds(hwnd) == before && !recall.IsVisible &&
                    owner.OwnedWindows.OfType<UpdateProgressWindow>().Single() == progress &&
                    new WindowInteropHelper(progress).Handle == hwnd, "Repeated recall changed window identity or geometry");
            }

            var pauseButton = Find<Button>(progress, "PauseButton");
            Invoke(pauseButton);
            Require(pause.IsPauseRequested && vm.IsUpdatePauseRequested, "Pause request did not reach the batch");
            Invoke(button);
            var status = new UpdateRunStatus { State = "Paused", Total = 2, CurrentIndex = 1, Message = "QA" };
            var processed = Result("success", 1).Results[0];
            processed.Id = items[0].Id;
            processed.Kind = items[0].Kind.ToString();
            status.Results.Add(processed);
            vm.ApplyInstallationProgress(items, status);
            Require(!progress.IsVisible && vm.IsUpdatePaused && Find<ProgressBar>(progress, "InstallationProgressBar").Value == 50,
                "Hidden dialog dropped the batch notification");
            Invoke(recall);
            Invoke(pauseButton);
            vm.ApplyInstallationProgress(items, new UpdateRunStatus { State = "Running", Total = 2, CurrentIndex = 1 });
            Require(!pause.IsPauseRequested && !vm.IsUpdatePaused && !vm.IsUpdatePauseRequested, "Resume did not reach the batch");

            Invoke(button);
            VerifyIntervention(progress, items[0]);
            if (locale == "it" && theme == "Chiaro")
            {
                if (progress.IsVisible) Invoke(button);
                VerifyManualNotice(progress, items[0]);
            }
            if (progress.IsVisible) Invoke(button);
            if (theme == "Chiaro") progress.ShowCompleted(Result("success", 2));
            else progress.ShowFailure("QA error", "QA simulated failure");
            Pump();
            var close = Find<Button>(progress, "CloseButton");
            Require(progress.IsVisible && !progress.IsOperationInProgress && close.IsVisible && !button.IsVisible &&
                !recall.IsVisible && !IsZoomed(hwnd), "Hidden completion or failure produced an unreachable summary");
            Invoke(close);
            Require(!owner.OwnedWindows.OfType<UpdateProgressWindow>().Any() && !recall.IsVisible, "Closed summary remains registered");
            Console.WriteLine($"PASS ProgressBatch {locale}/{theme} hidden status, pause/resume, prompt, summary, close");
        }
        finally
        {
            if (progress.IsLoaded && progress.IsOperationInProgress) progress.ShowFailure("QA cleanup", "");
            if (progress.IsLoaded) progress.Close();
            owner.Close();
            pause.Cleanup();
        }
    }

    private static void VerifyIntervention(UpdateProgressWindow progress, UpdateItem item)
    {
        bool visibleOwner = false, usable = false;
        progress.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var prompt = Application.Current.Windows.OfType<WinGetProcessRecoveryWindow>().Single();
            visibleOwner = prompt.Owner is { IsVisible: true, WindowState: WindowState.Normal };
            usable = prompt.IsVisible && Find<Button>(prompt, "CancelButton").IsEnabled;
            Invoke(Find<Button>(prompt, "CancelButton"));
        }));
        var accepted = new WpfWinGetProcessRecoveryPrompt(progress).ConfirmInteractiveInstaller(item);
        Require(!accepted && usable && visibleOwner, "Intervention must have a visible owner and allow declining");
    }

    private static void Invoke(Button button)
    {
        Require(button.IsVisible && button.IsEnabled, $"Unavailable button {button.Name}");
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!).Invoke();
        Pump();
    }

    private static void VerifyManualNotice(UpdateProgressWindow progress, UpdateItem item)
    {
        var ownerHandle = new WindowInteropHelper(progress).Handle;
        var thread = GetCurrentThreadId();
        var title = LocalizationService.Text("Chiudi manualmente l'app", "Close the app manually");
        bool ownedAndVisible = false;
        var dismiss = Task.Run(() =>
        {
            var deadline = Environment.TickCount64 + 5000;
            while (Environment.TickCount64 < deadline)
            {
                bool found = false;
                EnumThreadWindows(thread, (dialog, _) =>
                {
                    var name = new StringBuilder(64);
                    GetClassName(dialog, name, name.Capacity);
                    if (name.ToString() != "#32770" || !IsWindowVisible(dialog)) return true;
                    GetWindowText(dialog, name, name.Capacity);
                    if (name.ToString() != title) return true;
                    // On Windows the single OK button can use IDCANCEL so Esc also dismisses it.
                    var ok = GetDlgItem(dialog, 1);
                    if (ok == 0) ok = GetDlgItem(dialog, 2);
                    if (ok == 0 || !IsWindowVisible(ok)) return true;
                    ownedAndVisible = GetWindow(dialog, 4) == ownerHandle && IsWindowVisible(ownerHandle);
                    found = PostMessage(ok, 0xF5, 0, 0); // BM_CLICK
                    return false;
                }, 0);
                if (found) return;
                Thread.Sleep(15);
            }
            throw new TimeoutException("The manual-close notice was not observed");
        });
        new WpfWinGetProcessRecoveryPrompt(progress).ShowManualCloseRequired(item, "QA");
        dismiss.GetAwaiter().GetResult();
        Require(ownedAndVisible, "Manual-close notice did not have a visible progress owner");
    }

    private static Point Center(FrameworkElement control) =>
        control.PointToScreen(new Point(control.ActualWidth / 2, control.ActualHeight / 2));

    private static void ClickScreen(Window expected, Point point, bool twice = false)
    {
        var at = new NativePoint((int)point.X, (int)point.Y);
        PositionPointer(expected, at);
        for (var i = 0; i < (twice ? 2 : 1); i++)
        {
            mouse_event(2, 0, 0, 0, 0);
            mouse_event(4, 0, 0, 0, 0);
        }
        Pump();
    }

    private static void DragWithin(Window window, NativePoint start, NativePoint end)
    {
        PositionPointer(window, start);
        var hwnd = new WindowInteropHelper(window).Handle;
        Require(Bounds(hwnd).Contains(new Point(end.X, end.Y)), "Drag destination outside the fixture");
        var input = Task.Run(() =>
        {
            Require(WindowFromPoint(start) == hwnd, "Resize grip lost focus");
            mouse_event(2, 0, 0, 0, 0);
            try
            {
                Thread.Sleep(80);
                SetCursorPos(end.X, end.Y);
                Thread.Sleep(80);
            }
            finally { mouse_event(4, 0, 0, 0, 0); }
        });
        while (!input.IsCompleted) { Pump(); Thread.Sleep(5); }
        input.GetAwaiter().GetResult();
        Pump();
    }

    private static void PositionPointer(Window expected, NativePoint at)
    {
        var hwnd = new WindowInteropHelper(expected).Handle;
        expected.Activate();
        var deadline = Environment.TickCount64 + 2000;
        while (WindowFromPoint(at) != hwnd && Environment.TickCount64 < deadline)
        {
            Pump();
            Thread.Sleep(15);
        }
        Require(WindowFromPoint(at) == hwnd && SetCursorPos(at.X, at.Y),
            $"Unexpected target at {at}: got {WindowFromPoint(at)}, expected {hwnd} within {Bounds(hwnd)}, visible={expected.IsVisible}");
        Pump();
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static NativeRect Bounds(nint hwnd)
    {
        Require(GetWindowRect(hwnd, out var bounds), "Cannot read window bounds");
        return bounds;
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct NativePoint(int X, int Y);
    [StructLayout(LayoutKind.Sequential)] private readonly record struct NativeRect(int Left, int Top, int Right, int Bottom)
    {
        public bool Contains(Point p) => p.X >= Left && p.X < Right && p.Y >= Top && p.Y < Bottom;
    }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint p);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint p);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
    private delegate bool EnumWindow(nint handle, nint context);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumWindow callback, nint context);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern nint GetDlgItem(nint hwnd, int id);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint info);
}
