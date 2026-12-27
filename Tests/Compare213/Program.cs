global using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UpdateCenter;
using UpdateCenter.Models;
using UpdateCenter.Services;
using UpdateCenter.ViewModels;

static class Compare213
{
    private static readonly string Version = typeof(MainWindow).Assembly.GetName().Version!.ToString(3);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is not [("mock" or "ui" or "readonly" or "os")]) return 2;
        AppPaths.InitializeRoot(Path.Combine(Path.GetTempPath(), "UpdateCenter.SmokeTests", Guid.NewGuid().ToString("N")));
        AppPaths.EnsureCreated();
        if (AppPaths.DataDirectory.Equals(AppPaths.ResolveDefaultRoot(), StringComparison.OrdinalIgnoreCase)) return 3;
        LocalizationService.Initialize("it");
        JsonStorage.SaveSettings(new AppSettings { CheckAppUpdatesAutomatically = false, NotifyWhenUpdatesAreAvailable = false });
        var dispatcher = Dispatcher.CurrentDispatcher;
        var code = 0;
        dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (args[0] == "os")
                {
#if !BASE212
                    var os = await Task.Run(() => WindowsSystemCheck.Search(default));
                    Console.WriteLine(JsonSerializer.Serialize(os));
                    if (os.State is SystemCheckState.Failed) code = 1;
#else
                    code = 2;
#endif
                }
                else if (args[0] == "ui") await Capture();
                else await Measure(args[0] == "readonly");
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); code = 1; }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        });
        Dispatcher.Run();
        return code;
    }

    private static UpdateItem App(string name, string from, string to, bool risk = false) => new()
    {
        Name = name, Id = "Fixture." + name.Replace(" ", ""), Kind = UpdateKind.Software, Source = "winget",
        InstalledVersion = from, AvailableVersion = to, RequiresRiskConfirmation = risk, IsSelected = !risk,
        Status = risk ? "Conferma richiesta" : "Da aggiornare"
    };

    private static ScanServices Fixture(int delay)
    {
        async Task<HardwareScanResult> Devices(CancellationToken ct)
        { await Task.Delay(delay * 6,ct); return new(); }
        async Task<StorageHealthScanResult> Disks(CancellationToken ct)
        { await Task.Delay(delay * 14,ct); return new() { Status = "OK" }; }
        var services = new ScanServices(async (_,_,ct) =>
            {
                await Task.Delay(delay * 24,ct);
                return new[] { App("7-Zip","24.08","24.09"),App("Blender","4.3.1","4.3.2"),
                    App("Futuremark SystemInfo","5.88.1377.0","5.94.1571.0",true) };
            },
            async ct =>
            {
                var h = Devices(ct); var d = Disks(ct);
                await Task.WhenAll(h,d); return new(await h,await d);
            }, Devices, async (ct,_) =>
            {
                await Task.Delay(delay * 36,ct);
                return new DriverScanResult { SourcesChecked = ["fixture"] };
            },
            (_,_) => Task.FromResult(new OfficialDriverCatalogScanResult()),
            _ => Task.FromResult<IReadOnlyList<GameDependencyItem>>([]), Disks);
#if !BASE212
        services = services with { StartInventory = ct =>
            (AsOptional(Devices(ct)), AsOptional(Disks(ct))) };
        static async Task<T?> AsOptional<T>(Task<T> source) where T:class => await source;
#endif
        return services;
    }

    private static async Task Measure(bool native)
    {
        var services = Fixture(10);
        if (native)
        {
            // Read-only discovery. Refuse all effectful verbs and do not accept agreements.
            static Task<ProcessResult> Read(IReadOnlyList<string> args,CancellationToken ct,TimeSpan timeout)
            {
                bool harmless = args is ["--version"] || args.Contains("--help") ||
                    args.Count > 0 && (args[0] is "list" or "show" or "search" ||
                    args[0] == "source" && args.Count > 1 && args[1] is "list" or "export" ||
                    args[0] == "upgrade" && args.Skip(1).All(x=>x is "--include-unknown" or "--disable-interactivity" or "--accept-source-agreements" or "--nowarn"));
                if (!harmless) throw new InvalidOperationException("Command outside read-only benchmark.");
                return WinGetService.ExecuteAsync(args.Where(x=>x!="--accept-source-agreements").ToArray(),ct,timeout);
            }
            var safety = new WinGetManifestSafetyService();
#if !BASE212
            safety = new WinGetManifestSafetyService { DeferSizeLookup = true };
#endif
            services = ScanServices.Create() with { Software = new WinGetService(Read, safety).ScanAsync };
        }
        var vm = new MainViewModel(services);
        var timer = new Stopwatch();
        long first = -1;
        vm.Updates.CollectionChanged += (_,_) => { if (first < 0 && vm.Updates.Count > 0) first = timer.ElapsedMilliseconds; };
        for (int i = native ? 0 : -1; i < (native ? 1 : 21); i++)
        {
            first = -1;
            timer.Restart();
            await vm.ScanAsync();
            timer.Stop();
            if (i < 0) continue;
            var offers = vm.Updates.Select(x => string.Join("|",x.Kind,x.Id,x.InstalledVersion,x.AvailableVersion,x.CanInstall,x.IsSelected))
                .Order(StringComparer.Ordinal).ToArray();
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(string.Join("\n",offers))));
            Console.WriteLine(JsonSerializer.Serialize(new {Version,Native=native,Run=i,
                TotalMs=timer.Elapsed.TotalMilliseconds,FirstMs=first,Count=offers.Length,Eligible=vm.Updates.Count(x=>x.CanInstall),
                Selected=vm.SelectedCount,OfferDigest=digest,Completed=vm.Progress==100,Status=vm.StatusText}));
            if (!native && (offers.Length != 3 || vm.SelectedCount!=2 || vm.Progress!=100))
                throw new Exception("Inconsistent fixture outcome");
        }
    }

    private static async Task Capture()
    {
        var app = VisualQaSafety.CreateApplication();
        ThemeService.Apply("Chiaro"); TypographyService.Apply("Media");
        var vm = new MainViewModel(Fixture(0));
        var window = new MainWindow(null,vm) { Width=1240,Height=790,ShowInTaskbar=false,ShowActivated=false,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-20000,Top=-20000 };
        VisualQaSafety.Attach(window);
        window.Show();
        await vm.ScanAsync();
        var output = Directory.CreateDirectory(Path.Combine("_output","compare-213"));
        foreach (var (page,title) in new[] { ("HomePage","Home"),("UpdatesPage","Aggiornamenti") })
        {
            typeof(MainWindow).GetMethod("ShowPage", BindingFlags.Instance|BindingFlags.NonPublic)!
                .Invoke(window, [window.FindName(page), title]);
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(350);
            window.UpdateLayout();
            var img = new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);
            img.Render((Visual)window.Content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(img));
            using var stream = File.Create(Path.Combine(output.FullName,Version+"-"+page+".png"));
            encoder.Save(stream);
        }
        window.Close();
        app.Shutdown();
    }
}
