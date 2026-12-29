namespace UpdateCenter.Services;

// Diagnostics only. Each concurrent scan row sees just the reads performed by
// its own guard. No observation is a receipt or part of the execution plan.
internal sealed class MsiInspectionObservation : IDisposable
{
    internal enum Block { None, Chainer, ImmediateAction }

    private static readonly AsyncLocal<MsiInspectionObservation?> Active = new();
    private readonly MsiInspectionObservation? _previous = Active.Value;
    private string? _differentRegistration;
    private (string Hash, Block Reason)? _package;

    internal MsiInspectionObservation() => Active.Value = this;
    public void Dispose() => Active.Value = _previous;

    internal static void RegistrationMismatch(string product)
    {
        if (Active.Value is { } current) current._differentRegistration = product;
    }

    internal static void PackageBlocked(string hash, Block reason)
    {
        if (Active.Value is { } current && reason != Block.None) current._package = (hash, reason);
    }

    internal string? Explain(WinGetScopeGuard.InstalledIdentity identity, WinGetInstallerVariant target)
    {
        if (identity.InstallerType is not ("msi" or "wix") || target.Type is not ("msi" or "wix")) return null;
        if (_differentRegistration is { } code && MsiPackageFacts.IsCode(code) &&
            identity.LocalId.EndsWith("\\" + code, StringComparison.OrdinalIgnoreCase))
            return LocalizationService.Text(
                "Il codice prodotto o la lingua dell’MSI locale differisce dalla registrazione di Windows. Non è possibile verificare quale copia verrà sostituita.",
                "The local MSI product code or language differs from the Windows registration. The installation to be replaced could not be verified.");
        if (_package is not { } package || package.Hash.Length != 64 ||
            !package.Hash.Equals(target.Hash, StringComparison.OrdinalIgnoreCase)) return null;
        return package.Reason switch
        {
            Block.Chainer => LocalizationService.Text(
                "L’MSI contiene un programma di installazione collegato. Non è possibile verificare quali altri componenti potrebbe modificare.",
                "The MSI contains a chained installer. Changes it could make to other components cannot be verified."),
            Block.ImmediateAction => LocalizationService.Text(
                "Un’azione dell’MSI può modificare i parametri prima della rimozione. Non è possibile verificare quale copia verrà sostituita.",
                "An MSI action can change parameters before removal. The installation to be replaced could not be verified."),
            _ => null
        };
    }
}
