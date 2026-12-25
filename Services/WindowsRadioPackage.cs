namespace UpdateCenter.Services;

// This is a Windows component version, not a radio firmware or Bluetooth specification version.
internal static class WindowsRadioPackage
{
    internal const string InfHash = "AF1F6A384ECDE70C6F92E9242B4F73A30413788098113E7D4593E4DD4D2A0877";
    internal const string Catalog = "Microsoft-OneCore-Bluetooth-Package~31bf3856ad364e35~amd64~~10.0.26100.10270.cat";

    internal static bool Verify(string directory, CancellationToken token) =>
        Verify(directory, Path.Combine(Environment.SystemDirectory, "CatRoot",
            "{F750E6C3-38EE-11D1-85E5-00C04FC295EE}"), token);

    internal static bool Verify(string directory, string catalogDirectory, CancellationToken token) =>
        BoardDevicePackage.VerifyInbox(directory, catalogDirectory, token);
}
