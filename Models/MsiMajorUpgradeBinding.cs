namespace UpdateCenter.Models;

public sealed record MsiMajorUpgradeBinding(string PayloadSha256, string TargetProductCode, string UpgradeCode,
    string TargetPackageCode = "", string TargetLanguage = "", string OtherRemovalFamily = "", bool PinMachineContext = false);
