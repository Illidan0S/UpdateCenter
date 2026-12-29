using UpdateCenter.Models;

namespace UpdateCenter.Services;

internal sealed partial class WinGetScopeGuard
{
    // A reviewed update is one indivisible set of pins. Never combine a version
    // from one release with the manifest, URL or payload of another.
    private sealed record CopyRelease(string Version, string Manifest, string Url, string Hash);

    private sealed class ReviewedInnoCopies(string installed, params CopyRelease[] releases)
    {
        private CopyRelease? Find(string digest) =>
            releases.Where(r => r.Manifest == digest).ToArray() is [var match] &&
            releases.Count(r => r.Version == match.Version) == 1 ? match : null;

        public bool KnownVersion(string version) => version == installed || releases.Any(r => r.Version == version);
        public bool KnownManifest(WinGetScopeBinding binding) => Find(binding.ManifestSha256) is not null;

        public bool Matches(UpdateItem item, WinGetScopeBinding binding, CopyDetail detail, string manifest,
            WinGetInstallerVariant[] recipes) =>
            item.InstalledVersion == installed && detail.Identity.Version == installed &&
            Find(binding.ManifestSha256) is { } release && Digest(manifest) == release.Manifest &&
            item.AvailableVersion == release.Version && detail.Offers is [var offer] && offer == release.Version &&
            recipes is [{ Architecture: "x64", Type: "inno", Behavior: "install", HasDependencies: false } recipe] &&
            recipe.Scope == binding.Scope && recipe.Url == release.Url && recipe.Hash == release.Hash;

        public bool Matches(PlanItem item, WinGetScopeBinding binding, InstalledIdentity identity) =>
            item.InstalledVersion == installed && Find(binding.ManifestSha256) is { } release &&
            item.AvailableVersion == release.Version && identity.Version == release.Version;
    }
}
