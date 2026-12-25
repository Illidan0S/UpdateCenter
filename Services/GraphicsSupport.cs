using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using UpdateCenter.Models;
using static UpdateCenter.Services.OfficialDriverPolicy;

namespace UpdateCenter.Services;

internal static class GraphicsSupport
{
    // The local parent path never crosses the HTTP boundary.
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint CM_Locate_DevNodeW(out uint node,string id,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true)]
    private static extern uint CM_Get_Parent(out uint parent,uint node,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint CM_Get_Device_IDW(uint node,StringBuilder id,uint length,uint flags);

    internal static string ReadParent(string id)
    {
        if (id.Length==0 || CM_Locate_DevNodeW(out var node,id,0)!=0 || CM_Get_Parent(out var parent,node,0)!=0) return "";
        var buffer = new StringBuilder(201);
        return CM_Get_Device_IDW(parent,buffer,201,0)==0 ? buffer.ToString() : "";
    }

    internal static bool NeedsParent(DriverInventoryItem d) =>
        d.DeviceClass.ToUpperInvariant() is "SOFTWARECOMPONENT" or "DISPLAY" or "MEDIA" || Same(d.DriverService,"HDAudBus");

    private static string Vendor(DriverInventoryItem device)
    {
        if (device.ConflictingIdentity || device.IsUnbound) return "";
        var ids = device.HardwareIds.Select(x=>Regex.Match(x,@"\APCI\\VEN_(?<v>[\dA-F]{4})&DEV_[\dA-F]{4}(?:&|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).Where(m=>m.Success)
            .Select(m=>m.Groups["v"].Value.ToUpperInvariant()).Distinct().ToArray();
        return ids is [var vendor] && device.DeviceId.StartsWith(@"PCI\VEN_"+vendor+"&",StringComparison.OrdinalIgnoreCase)
            ? vendor : "";
    }

    internal static string? Route(HardwareScanResult scan,DriverInventoryItem row)
    {
        if (row.ConflictingIdentity || row.IsUnbound) return null;
        var kind = row.DeviceClass.ToUpperInvariant();
        if (kind is not ("DISPLAY" or "MEDIA" or "SYSTEM" or "SOFTWARECOMPONENT")) return null;
        if (kind=="SYSTEM" && !Same(row.DriverService,"HDAudBus")) return null;
        var parent = row.ParentId.Length==0 ? null : scan.Drivers.FirstOrDefault(x=>Same(x.DeviceId,row.ParentId));
        DriverInventoryItem? gpu = null;
        if (kind=="DISPLAY") gpu=row;
        else if (kind=="SOFTWARECOMPONENT" && parent != null && Same(parent.DeviceClass,"Display") &&
                 Vendor(parent)=="1002" && row.Provider.StartsWith("Advanced Micro Devices",StringComparison.OrdinalIgnoreCase) &&
                 row.HardwareIds.Any(x=>Regex.IsMatch(x,@"\ASWC\\AMD(OCL|WIN|FDANS)-[0-9.]+\z",RegexOptions.IgnoreCase)))
            gpu=parent;
        else if (kind is "MEDIA" or "SYSTEM")
        {
            var bus=kind=="MEDIA" ? parent : row;
            if (bus==null || !Same(bus.DriverService,"HDAudBus") || !Same(bus.DeviceClass,"System") ||
                Vendor(bus) is not ("1002" or "10DE") || bus.ParentId.Length==0) return null;
            var vendor=Vendor(bus);
            // An inbox Windows bus can establish topology for a vendor codec.
            // It is not itself a component of the manufacturer's package.
            if (!row.IsSigned || !Regex.IsMatch(row.InfName,@"\Aoem[0-9]+\.inf\z",RegexOptions.IgnoreCase) ||
                !(vendor=="1002" ? Same(row.Provider,"AMD") ||
                    row.Provider.StartsWith("Advanced Micro Devices",StringComparison.OrdinalIgnoreCase) :
                    Same(row.Provider,"NVIDIA") || Same(row.Provider,"NVIDIA Corporation"))) return null;
            if (kind=="MEDIA" && !Same(row.DriverService,vendor=="1002" ? "AtiHDAudioService" : "NVHDA")) return null;
            if (kind=="MEDIA" && !row.HardwareIds.Any(x=>x.StartsWith(@"HDAUDIO\FUNC_01&VEN_"+vendor+"&DEV_",
                    StringComparison.OrdinalIgnoreCase))) return null;
            // Bind the controller to its sibling GPU on the same PCI bridge and board.
            var subsystem = Regex.Match(bus.DeviceId,@"&SUBSYS_([a-f0-9]{8})(?:&|\\)",RegexOptions.IgnoreCase);
            if (!subsystem.Success) return null;
            var matches=scan.Drivers.Where(d=>Same(d.DeviceClass,"Display") && Same(d.ParentId,bus.ParentId) &&
                Vendor(d)==vendor && d.DeviceId.Contains("&SUBSYS_"+subsystem.Groups[1].Value,StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches is [var display]) gpu=display;
        }
        if (gpu==null) return null;
        var (tool,url) = Vendor(gpu) switch
        {
            "1002" when gpu.DeviceName.Contains("Radeon",StringComparison.OrdinalIgnoreCase) =>
                ("AMD Adrenalin","https://www.amd.com/en/products/software/adrenalin.html"),
            "10DE" when gpu.DeviceName.Contains("GeForce",StringComparison.OrdinalIgnoreCase) =>
                ("NVIDIA App","https://www.nvidia.com/en-us/software/nvidia-app/"),
            "10DE" => ("NVIDIA","https://www.nvidia.com/en-us/drivers/"),
            "8086" => ("Intel DSA","https://www.intel.com/content/www/us/en/support/detect.html"),
            _ => ("","")
        };
        if (tool.Length==0) return null;
        var app=gpu.SupportLinks.FirstOrDefault(l=>l.IsInstalledApplication);
        if (app!=null && tool=="NVIDIA App")
        {
            if (!row.SupportLinks.Contains(app)) row.SupportLinks.Insert(0,app);
        }
        else DiscoveryEvidence.Link(row,tool,url);
        return tool;
    }
}
