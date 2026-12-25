using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace UpdateCenter.Services;

internal static class OfficialExeTrust
{
    internal static bool FullSubject(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject) || subject.Length > 1024 || subject.Any(char.IsControl)) return false;
        try
        {
            var names = new X500DistinguishedName(subject).EnumerateRelativeDistinguishedNames()
                .Where(rdn => !rdn.HasMultipleElements && !string.IsNullOrWhiteSpace(rdn.GetSingleElementValue()))
                .Select(rdn => rdn.GetSingleElementType().Value).ToArray();
            return names.Count(name => name == "2.5.4.3") == 1 && names.Count(name => name == "2.5.4.10") == 1;
        }
        catch (CryptographicException) { return false; }
    }

    internal static void ValidateImage(FileStream stream)
    {
        try
        {
            using var image = new PEReader(stream, PEStreamOptions.LeaveOpen);
            var headers = image.PEHeaders;
            var flags = headers.CoffHeader.Characteristics;
            if ((flags & (Characteristics.ExecutableImage | Characteristics.Dll | Characteristics.System)) !=
                    Characteristics.ExecutableImage ||
                headers.PEHeader is not { } pe ||
                (headers.CoffHeader.Machine, pe.Magic) is not ((Machine.I386, PEMagic.PE32) or (Machine.Amd64, PEMagic.PE32Plus)) ||
                pe.Subsystem is not (Subsystem.WindowsCui or Subsystem.WindowsGui) ||
                headers.SectionHeaders.IsEmpty || headers.SectionHeaders.Any(section =>
                    section.PointerToRawData < 0 || section.SizeOfRawData < 0 ||
                    (long)section.PointerToRawData + section.SizeOfRawData > stream.Length)) throw InvalidImage();
        }
        catch (BadImageFormatException) { throw InvalidImage(); }
    }

    private static InvalidDataException InvalidImage() => new(LocalizationService.Text(
        "Il file non è un programma Windows compatibile.", "The file is not a compatible Windows application."));

    internal static string? VerifiedSubject(FileStream file)
    {
        var info = new TrustFile
        {
            Size = (uint)Marshal.SizeOf<TrustFile>(),
            Path = file.Name,
            Handle = file.SafeFileHandle.DangerousGetHandle()
        };
        try { return DriverInfTrust.Verify(info, 1); } // WTD_CHOICE_FILE
        finally { GC.KeepAlive(file); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrustFile
    {
        internal uint Size;
        internal string Path;
        internal nint Handle, KnownSubject;
    }
}
