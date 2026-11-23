using UpdateCenter.Services;

internal static class WinGetMergedManifestTests
{
    internal static void Run()
    {
        const string source = """
            Description: A description continued on
              a second line.
            Installers:
            - Architecture: x64
              InstallerSha256: AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
              InstallerUrl: https://example.test/tool.zip
              NestedInstallerFiles:
              - PortableCommandAlias: tool
                RelativeFilePath: bin\command.exe
            ManifestType: merged
            ManifestVersion: 1.12.0
            NestedInstallerType: portable
            PackageIdentifier: Vendor.Tool
            PackageVersion: 2.0
            InstallerType: zip
            RestrictedCapabilities:
            - packagedServices
            Scope: machine
            UpgradeBehavior: deny
            """;
        string? Read(string input) => WinGetMergedManifest.ForInspection(input, "Vendor.Tool", "2.0");
        var projection = Read(source);
        if (projection is null || WinGetInstallerMetadata.Parse(projection)?.Installers is not [var recipe] ||
            recipe is not { Architecture: "x64", Scope: "machine", Behavior: "deny", Type: "zip",
                Portable: { RelativePath: @"bin\command.exe", Alias: "tool.exe" } } ||
            !recipe.RestrictedCapabilities.SequenceEqual(["packagedServices"]))
            throw new InvalidOperationException("Merged installer lost its scope, restrictions, behavior or portable path.");

        var dependencies = source + "\nDependencies:\n  PackageDependencies:\n  - MinimumVersion: 3.0\n    PackageIdentifier: Vendor.Dependency";
        if (Read(dependencies) is not { } withDependency ||
            WinGetInstallerMetadata.Parse(withDependency)?.Installers[0].Dependencies is not [{ Id: "Vendor.Dependency", MinimumVersion: "3.0" }])
            throw new InvalidOperationException("Merged dependency or its minimum version was lost.");

        const string additionalFields = """
            InstallerAbortsTerminal: true
            Markets:
              ExcludedMarkets:
              - DE
            UnsupportedArguments:
            - location
            InstallationMetadata:
              Files:
              - FileType: launch
                InvocationParameter: --start
                RelativeFilePath: bin\command.exe
            """;
        if (Read(source + "\n" + additionalFields) is not { } extended ||
            !extended.Contains(additionalFields.ReplaceLineEndings("\n"), StringComparison.Ordinal) ||
            WinGetInstallerMetadata.Parse(extended)?.Installers[0].Behavior != "deny" ||
            Read(source + "\nUnknownFutureInstallerRule: true") is not null)
            throw new InvalidOperationException("Official installer fields or the existing upgrade restriction changed.");

        foreach (var invalid in new[]
        {
            source.Replace("Vendor.Tool", "Other.Tool"), source.Replace("PackageVersion: 2.0", "PackageVersion: 2.1"),
            source.Replace("ManifestType: merged", "ManifestType: installer"), source + "\nScope: user",
            source.Replace("  InstallerUrl:", "  Scope: user\n  Scope: machine\n  InstallerUrl:"),
            source.Replace("Scope: machine", "'Scope': machine"), source.Replace("Scope: machine", "Scope: *inherited"),
            source.Replace("Description: A description continued on", "Description: &anchor"),
            source.Replace("  InstallerUrl:", "  <<: *defaults\n  InstallerUrl:"),
            source.Replace("Installers:", "Installers: &all"), source + "\n---\nScope: user"
        })
            if (Read(invalid) is not null) throw new InvalidOperationException("Ambiguous merged manifest accepted.");
    }
}
