using UpdateCenter.Models;
using UpdateCenter.Services;
using static RunnerWaitTests;

internal static class VendorApplicationsTests
{
    internal static void Run()
    {
        LocalizationService.Initialize("it");
        var forged = new VendorSupportItem { ApplicationPath=@"C:\User\fake.exe",
            Url="https://www.nvidia.com/en-us/geforce/drivers/" };
        var route=DriverSupportPolicy.Advanced(forged);
        Check(route!=null && route.LaunchTarget==DriverSupportPolicy.NvidiaApp &&
            route.ActionLabel.StartsWith("Pagina ufficiale") && !route.IsInstalledApplication,
            "An absent or unverified app must offer an explicit official web page");
        Console.WriteLine("PASS VendorApplicationsTests.WebOnly");
        var gpu=VendorApplication.Nvidia;
        var path=VendorApplications.ExpectedPath(gpu)!;
        var image=new VendorApplications.Identity(path,"CN=NVIDIA Corporation, O=NVIDIA Corporation",
            "NVIDIA Corporation","NVIDIA App","NVIDIA App.exe","NVIDIA App",1,FileAttributes.Archive);
        Check(VendorApplications.Matches(gpu,image),"Valid signed GUI fixture");
        foreach(var bad in new VendorApplications.Identity?[] {
            null, image with { Signer=null }, image with { Signer="CN=NVIDIA Corporation, O=Fake" },
            image with { Signer="CN=NVIDIA Corporation impostor, O=NVIDIA Corporation" },
            image with { Signer="CN=NVIDIA Corporation, CN=NVIDIA Corporation, O=NVIDIA Corporation" },
            image with { Links=2 }, image with { Attributes=FileAttributes.ReparsePoint },
            image with { Attributes=FileAttributes.Offline },image with { Product="NVIDIA Updater" },
            image with { OriginalName="Uninstall.exe" },image with { Company="Other" },
            image with { Description="NVIDIA Service" },image with { Path=@"\\host\share\NVIDIA App.exe" },
            image with { Path=@"C:\User\NVIDIA App.exe" },image with { Path=path+".exe" },
            image with { Path=path+":other" },image with { Path=path+" --update" },
            image with { Path="NVIDIA App.exe" },image with { Path=Path.Combine(path,"..","NVIDIA App.exe") } })
            Check(!VendorApplications.Matches(gpu,bad),"Untrusted GUI identity");
        Check(VendorApplications.ExpectedPath((VendorApplication)99)==null &&
            !VendorApplications.Matches((VendorApplication)99,image) &&
            !VendorApplications.Matches(VendorApplication.Adrenalin,image),"Unknown product or cross-vendor identity");
        var amd=new VendorApplications.Identity(VendorApplications.ExpectedPath(VendorApplication.Adrenalin)!,
            "CN=Advanced Micro Devices, O=Advanced Micro Devices","Advanced Micro Devices, Inc.",
            "AMD Software","RadeonSoftware.exe","AMD Software",1,FileAttributes.Archive);
        var logi=new VendorApplications.Identity(VendorApplications.ExpectedPath(VendorApplication.GHub)!,
            "CN=Logitech Inc, O=Logitech Inc","Logitech, Inc.","LGHUB","lghub","LGHUB",1,FileAttributes.Archive);
        Check(VendorApplications.Matches(VendorApplication.Adrenalin,amd) &&
            !VendorApplications.Matches(VendorApplication.Adrenalin,amd with { OriginalName="AMDInstallManager.exe" }) &&
            VendorApplications.Matches(VendorApplication.GHub,logi) &&
            !VendorApplications.Matches(VendorApplication.GHub,logi with { OriginalName="lghub_agent.exe" }),
            "AMD or Logitech application/helper guard");
        Console.WriteLine("PASS VendorApplicationsTests.Identity · synthetic signer, original file, product, reparse, hardlink, path, unknown");

        var apps=Enum.GetValues<VendorApplication>().ToHashSet();
        foreach(var (url,app) in new[]{ (DriverSupportPolicy.NvidiaApp,gpu),
            (DriverSupportPolicy.AdrenalinPage,VendorApplication.Adrenalin),(DriverSupportPolicy.GHubPage,VendorApplication.GHub) })
        {
            var active=DriverSupportPolicy.Advanced(new() { Url=url },apps)!;
            var absent=DriverSupportPolicy.Advanced(new() { Url=url },[])!;
            Check(active.LocalApplication==app && absent.LocalApplication==null &&
                active.LaunchTarget==url && active.ActionLabel.StartsWith("Apri ") &&
                absent.ActionLabel.StartsWith("Pagina ufficiale") && active.ApplicationPath.Length==0 &&
                !active.ActionHint.Contains(path) && !active.Description.Contains("PRIVATE"),"App or web label/privacy");
            Check(DriverSupportPolicy.Advanced(new() { Url=url+"?action=update" },apps)==null,"Untrusted target");
        }
        foreach(var url in new[]{DriverSupportPolicy.MsiBoard,DriverSupportPolicy.WifiReference,AmdBundleGate.Notes,
            "https://www.nvidia.com/en-us/drivers/","https://support.logi.com/hc/it",
            "https://www.amd.com/en/support/download/drivers.html"})
            Check(DriverSupportPolicy.Advanced(new(){Url=url},apps) is {LocalApplication:null} item && item.Url==url,
                "Driver-only support must remain a web link");
        Check(DriverSupportPolicy.Advanced(new(){Url="file:///C:/bad.exe"},apps)==null &&
            DriverSupportPolicy.Advanced(new(){Url=DriverSupportPolicy.NvidiaApp,ApplicationPath=path},apps)==null,
            "Presentation data must not supply a launch command");
        Console.WriteLine("PASS VendorApplicationsTests.Destinations · verified, absent, three products, HTTPS-only fallback, no path or arguments");
    }

    internal static void DetectOnly()
    {
        var apps=VendorApplications.Detect();
        foreach(var app in Enum.GetValues<VendorApplication>())
            Console.WriteLine($"{VendorApplications.Name(app)} · {(apps.Contains(app) ? "Verified" : "Website only")}");
        Check(apps.Contains(VendorApplication.Nvidia),"No trusted NVIDIA App available for the authorized click");
        Console.WriteLine("PASS VendorApplicationsTests.DetectOnly · actual pinned files, version metadata and cached WinVerifyTrust, no launch");
    }
}
