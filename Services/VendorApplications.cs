using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace UpdateCenter.Services;

internal enum VendorApplication { Nvidia, Adrenalin, GHub }

// The UI holds a product identity and a separate official URL, never a command.
// Discovery and the click use the same local-only verifier. Only a click can launch.
internal static class VendorApplications
{
    internal sealed record Identity(string Path, string? Signer, string? Company, string? Product,
        string? OriginalName, string? Description, uint Links, FileAttributes Attributes);
    private static readonly object LaunchLock = new();
    private static readonly Dictionary<VendorApplication,(int Id,long Tick)> Starts = [];

    internal static string Name(VendorApplication app) => app switch
    {
        VendorApplication.Nvidia => "NVIDIA App",
        VendorApplication.Adrenalin => "AMD Adrenalin",
        VendorApplication.GHub => "Logitech G HUB",
        _ => throw new ArgumentOutOfRangeException(nameof(app))
    };

    internal static string? ExpectedPath(VendorApplication app)
    {
        var relative=app switch
        {
            VendorApplication.Nvidia => @"NVIDIA Corporation\NVIDIA app\CEF\NVIDIA App.exe",
            VendorApplication.Adrenalin => @"AMD\CNext\CNext\RadeonSoftware.exe",
            VendorApplication.GHub => @"LGHUB\lghub.exe",
            _ => null
        };
        var root=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (relative==null || root.Length<4 || !char.IsAsciiLetter(root[0]) || root[1]!=':' || root[2]!='\\' ||
            root.AsSpan(2).Contains(':') || Path.GetFullPath(root)!=root ||
            new DriveInfo(root[..3]).DriveType!=DriveType.Fixed) return null;
        return Path.Combine(root,relative);
    }

    private static bool SignedBy(string? subject,params string[] publishers)
    {
        if (subject==null || !OfficialExeTrust.FullSubject(subject)) return false;
        var names=new X500DistinguishedName(subject).EnumerateRelativeDistinguishedNames().ToArray();
        if (names.Any(x=>x.HasMultipleElements)) return false;
        string? Field(string oid) => names.SingleOrDefault(x=>x.GetSingleElementType().Value==oid)?.GetSingleElementValue();
        var cn=Field("2.5.4.3");
        var org=Field("2.5.4.10");
        return publishers.Contains(cn,StringComparer.Ordinal) && publishers.Contains(org,StringComparer.Ordinal);
    }

    internal static bool Matches(VendorApplication app,Identity? file)
    {
        if (file==null || file.Links!=1 || (file.Attributes & (FileAttributes.Directory|FileAttributes.ReparsePoint|
            FileAttributes.Offline|FileAttributes.Device))!=0 || ExpectedPath(app) is not { } expected ||
            !string.Equals(file.Path,expected,StringComparison.Ordinal)) return false;
        return app switch
        {
            VendorApplication.Nvidia => file.Company=="NVIDIA Corporation" && file.Product=="NVIDIA App" &&
                file.Description=="NVIDIA App" && file.OriginalName=="NVIDIA App.exe" &&
                SignedBy(file.Signer,"NVIDIA Corporation"),
            VendorApplication.GHub => file.Company=="Logitech, Inc." && file.Product=="LGHUB" &&
                file.Description=="LGHUB" && file.OriginalName is "lghub" or "lghub.exe" &&
                SignedBy(file.Signer,"Logitech Inc","Logitech, Inc."),
            VendorApplication.Adrenalin => file.Company is "Advanced Micro Devices, Inc." or "Advanced Micro Devices" &&
                file.Product is "AMD Software" or "AMD Software: Adrenalin Edition" or "Radeon Software" &&
                file.OriginalName=="RadeonSoftware.exe" && file.Description is "Radeon Software" or "AMD Software" or "AMD Software: Adrenalin Edition" &&
                SignedBy(file.Signer,"Advanced Micro Devices","Advanced Micro Devices, Inc."),
            _ => false
        };
    }

    internal static HashSet<VendorApplication> Detect()
    {
        var verified=new HashSet<VendorApplication>();
        foreach(var app in Enum.GetValues<VendorApplication>())
            if (WithVerifiedImage(app,null)) verified.Add(app);
        return verified;
    }

    internal static bool TryOpen(VendorApplication app)
    {
        lock (LaunchLock)
            return WithVerifiedImage(app, path=>ActivateOrStart(app,path));
    }

    private static bool WithVerifiedImage(VendorApplication app,Func<string,bool>? action)
    {
        try
        {
            if (ExpectedPath(app) is not { } path || !Environment.UserInteractive) return false;
            using var user=WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)) return false;
            using var directories=new StorageDirectoryPins();
            directories.Pin(Path.GetDirectoryName(path)!,create:false);
            // Open the leaf itself, with no recall, write sharing or delete sharing.
            using var pin=OpenFile(@"\\?\"+path,0x80000000,FileShare.Read,0,FileMode.Open,0x00300000,0);
            if (pin.IsInvalid || !GetFileInformationByHandle(pin,out var data) || data.Links!=1) return false;
            var flags=File.GetAttributes(pin);
            if ((flags & (FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Device))!=0)
                return false;
            using var file=File.OpenRead(path);
            OfficialExeTrust.ValidateImage(file);
            file.Position=0;
            var signer=OfficialExeTrust.VerifiedSubject(file);
            if (signer==null) return false;
            var info=FileVersionInfo.GetVersionInfo(path);
            var identity=new Identity(path,signer,info.CompanyName,info.ProductName,info.OriginalFilename,
                info.FileDescription,data.Links,flags);
            // Keep the entire directory chain and the verified file locked through CreateProcess.
            return Matches(app,identity) && (action==null || action(path));
        }
        catch (Exception) { return false; }
    }

    private static bool ActivateOrStart(VendorApplication app,string path)
    {
        using var self=Process.GetCurrentProcess();
        var existing=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
        bool starting=false;
        try
        {
            foreach(var process in existing)
            {
                if (process.SessionId!=self.SessionId) continue;
                var window=process.MainWindowHandle;
                if (window==0)
                {
                    if (Starts.TryGetValue(app,out var last) && process.Id==last.Id &&
                        Environment.TickCount64-last.Tick<8000 && !process.HasExited &&
                        string.Equals(process.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase)) starting=true;
                    continue;
                }
                if (!string.Equals(process.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase)) continue;
                if (IsIconic(window)) ShowWindowAsync(window,9);
                return SetForegroundWindow(window) || GetForegroundWindow()==window;
            }
        }
        finally { foreach(var process in existing) process.Dispose(); }
        // Give a starting GUI time to create its first window. Tray-only instances
        // receive the normal no-argument invocation, never a new-instance switch.
        if (starting) return true;
        using var started=Process.Start(new ProcessStartInfo
        {
            FileName=path, WorkingDirectory=Path.GetDirectoryName(path)!, UseShellExecute=false
        });
        if (started==null) return false;
        Starts[app]=(started.Id,Environment.TickCount64);
        return true;
    }

    [StructLayout(LayoutKind.Explicit,Size=52)]
    private struct FileInfoHeader { [FieldOffset(40)] internal uint Links; }

    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle OpenFile(string name,uint access,FileShare share,nint security,FileMode mode,uint flags,nint template);
    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInfoHeader data);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window,int command);
}
