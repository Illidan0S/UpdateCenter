using UpdateCenter.Services;

internal static class MsiManifestSwitchTests
{
    internal static void Run()
    {
        static WinGetInstallerVariant[] Parse(string common, string local = "") =>
            WinGetInstallerMetadata.Parse("PackageIdentifier: Example.App\nPackageVersion: 2.0\n" + common +
                "Installers:\n- Architecture: x64\n  InstallerType: msi\n" + local +
                "- Architecture: x86\n  InstallerType: exe\n  InstallerSwitches:\n    Silent: /S\n")!.Installers.ToArray();

        if (Parse("")[0].HasExecutionSwitches || !Parse("")[1].HasExecutionSwitches)
            throw new Exception("Installer switches leaked between variants.");
        foreach (var declaration in new[] { "InstallerSwitches:\n  Custom: TRANSFORMS=test.mst\n",
            "InstallerSwitches: {Silent: /quiet}\n", "InstallerSwitches:\n  Unexpected: true\n",
            "InstallerSwitches:\n  Log: /log <LOGPATH> TRANSFORMS=test.mst\n",
            "InstallerSwitches:\n    Silent: /quiet\n" })
            if (!Parse(declaration)[0].HasExecutionSwitches)
                throw new Exception("An execution switch was ignored.");
        if (!Parse("InstallerSwitches:\n  Upgrade: CUSTOM=1\n",
            "  InstallerSwitches:\n    InstallLocation: INSTALLDIR=<INSTALLPATH>\n")[0].HasExecutionSwitches)
            throw new Exception("Local options erased inherited upgrade switches.");
        Console.WriteLine("PASS MSI installer switches are isolated and inherited by recipe.");
    }
}
