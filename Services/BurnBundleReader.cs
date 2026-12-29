using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Xml;
using System.Xml.Linq;

namespace UpdateCenter.Services;

// The caller authenticates and locks the bundle. Read only the Burn v3 UX manifest,
// including on cached engines without the attached application payloads.
internal static class BurnBundleReader
{
    private const int Block = 32 * 1024;
    private const int MaxCab = 4 * 1024 * 1024;
    private const int MaxXml = 256 * 1024;

    internal static XElement? Read(Stream stream, string productCode)
    {
        try
        {
            if (!stream.CanSeek || !stream.CanRead || !Guid.TryParse(productCode, out var id) || id == Guid.Empty)
                return null;
            stream.Position = 0;
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            var headers = pe.PEHeaders;
            var sections = headers.SectionHeaders;
            if (headers.PEHeader is not { } image || headers.CorHeader is not null ||
                (headers.CoffHeader.Characteristics & (Characteristics.ExecutableImage | Characteristics.Dll))
                    != Characteristics.ExecutableImage ||
                sections.Length is 0 or > 96 ||
                sections.Where(s => s.Name == ".wixburn").ToArray() is not [var burn] ||
                burn.SizeOfRawData < 52 || burn.VirtualSize < 52 || burn.PointerToRawData < image.SizeOfHeaders)
                return null;

            stream.Position = burn.PointerToRawData;
            Span<byte> header = stackalloc byte[52];
            stream.ReadExactly(header);
            int stub = I32(header, 24), containers = I32(header, 44), length = I32(header, 48);
            if (I32(header, 0) != 0x00F14300 || I32(header, 4) != 2 || new Guid(header[8..24]) != id ||
                I32(header, 40) != 1 || containers is < 1 or > 64 ||
                48 + 4 * containers > Math.Min(burn.SizeOfRawData, burn.VirtualSize) ||
                stub <= 0 || length is < 62 or > MaxCab || stub > stream.Length - length ||
                sections.Any(s => s.SizeOfRawData < 0 || s.SizeOfRawData > 0 &&
                    (s.PointerToRawData < image.SizeOfHeaders || s.PointerToRawData > stub - s.SizeOfRawData)))
                return null;
            stream.Position = stub;
            byte[] cabinet = new byte[length];
            stream.ReadExactly(cabinet);
            if (Manifest(cabinet) is not { } xml) return null;
            using var input = new MemoryStream(xml, writable: false);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxXml
            });
            var root = XElement.Load(reader);
            XNamespace ns = "http://schemas.microsoft.com/wix/2008/Burn";
            return root.Name == ns + "BurnManifest" && root.Elements(ns + "Registration").ToArray() is [var registration] &&
                Guid.TryParseExact((string?)registration.Attribute("Id"), "B", out var registered) && registered == id
                ? root : null;
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or InvalidDataException or
            InvalidOperationException or ArgumentException or OverflowException or NotSupportedException or XmlException)
        { return null; }
    }

    private static int I32(ReadOnlySpan<byte> b, int p) => BinaryPrimitives.ReadInt32LittleEndian(b[p..]);
    private static int U16(ReadOnlySpan<byte> b, int p) => BinaryPrimitives.ReadUInt16LittleEndian(b[p..]);

    private static byte[]? Manifest(ReadOnlySpan<byte> cab)
    {
        // CAB 1.3, no split, reserve or continuation fields, one MSZIP folder.
        int files = U16(cab, 28), data = I32(cab, 36), blocks = U16(cab, 40), size = I32(cab, 44);
        if (!cab[..4].SequenceEqual("MSCF"u8) || I32(cab, 4) != 0 || I32(cab, 8) != cab.Length ||
            I32(cab, 12) != 0 || I32(cab, 16) != 44 || I32(cab, 20) != 0 ||
            U16(cab, 24) != 0x0103 || U16(cab, 26) != 1 || U16(cab, 30) != 0 || U16(cab, 34) != 0 ||
            U16(cab, 42) != 1 || files is 0 or > 1024 || blocks == 0 || data < 62 || data >= cab.Length ||
            size is <= 0 or > MaxXml || cab[60] != '0' || cab[61] != 0)
            return null;

        // Ensure the manifest token is unique and the file ranges are contiguous.
        int pos = 44, total = 0;
        for (int i = 0; i < files; i++)
        {
            if (pos > data - 18 || I32(cab, pos) < 0 || I32(cab, pos + 4) != total || U16(cab, pos + 8) != 0)
                return null;
            total = checked(total + I32(cab, pos));
            int name = pos + 16;
            int n = cab[name..data].IndexOf((byte)0);
            if (n is <= 0 or > 255 || i != 0 && n == 1 && cab[name] == '0') return null;
            pos = name + n + 1;
        }
        if (pos != data || total <= (blocks - 1) * Block || total > blocks * Block) return null;

        var xml = new byte[size];
        var buffer = new byte[Block];
        for (int i = 0; i < blocks; i++)
        {
            if (pos > cab.Length - 10) return null;
            int compressed = U16(cab, pos + 4), plain = U16(cab, pos + 6);
            if (compressed is < 3 or > Block + 12 || compressed > cab.Length - pos - 8 ||
                plain != Math.Min(Block, total - i * Block) || U16(cab, pos + 8) != 0x4B43) return null;
            int checksum = I32(cab, pos);
            if (checksum != 0 && checksum != Checksum(cab.Slice(pos + 4, compressed + 4))) return null;

            int offset = i * Block;
            if (offset < size)
            {
                var history = i == 0 ? ReadOnlySpan<byte>.Empty : xml.AsSpan(offset - Block, Block);
                if (!Inflate(cab.Slice(pos + 10, compressed - 2), history, buffer.AsSpan(0, plain))) return null;
                buffer.AsSpan(0, Math.Min(size - offset, plain)).CopyTo(xml.AsSpan(offset));
            }
            pos += 8 + compressed;
        }
        return pos == cab.Length ? xml : null;
    }

    private static int Checksum(ReadOnlySpan<byte> bytes)
    {
        int value = 0, tail = 0;
        while (bytes.Length >= 4)
        {
            value ^= I32(bytes, 0);
            bytes = bytes[4..];
        }
        foreach (byte b in bytes) tail = (tail << 8) | b;
        return value ^ tail;
    }

    // DeflateStream may report EOF even if the last marker is missing. A complete
    // stream must finish without asking its input for data past the block boundary.
    private sealed class BlockStream : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            count > 0 && Position == Length ? throw new EndOfStreamException() : base.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) =>
            !buffer.IsEmpty && Position == Length ? throw new EndOfStreamException() : base.Read(buffer);
    }

    private static bool Inflate(ReadOnlySpan<byte> deflate, ReadOnlySpan<byte> history, Span<byte> output)
    {
        using var source = new BlockStream();
        if (!history.IsEmpty)
        {
            // MSZIP retains the preceding 32 KiB dictionary. Supply it as a
            // non-final stored DEFLATE block, then discard its decoded bytes.
            Span<byte> header = stackalloc byte[5];
            header[0] = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(header[1..], (ushort)history.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(header[3..], (ushort)(ushort.MaxValue - history.Length));
            source.Write(header);
            source.Write(history);
        }
        source.Write(deflate);
        source.Position = 0;
        using var inflater = new DeflateStream(source, CompressionMode.Decompress, leaveOpen: true);
        if (!history.IsEmpty) inflater.ReadExactly(new byte[history.Length]);
        inflater.ReadExactly(output);
        return inflater.ReadByte() == -1 && source.Position == source.Length;
    }
}
