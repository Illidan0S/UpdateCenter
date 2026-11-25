"""Read the shipped app without running the Portable or the Setup. Python stdlib only."""

import hashlib
import io
import lzma
from pathlib import Path
import re
import struct
import sys


PORTABLE = "UpdateCenter-v2.0.0-Portable.exe"
SETUP = "UpdateCenter-Setup-v2.0.0.exe"
# GitHub release 449257254, after cutover to commit 6588f26 (asset IDs
# 769634561, 769634559, 769634565, 769634563 respectively).
PUBLIC = {
    PORTABLE: "94c1265b2d53887bc537eab66b5c04196d87a1edf013826661a29fda8201298c",
    PORTABLE + ".sha256": "21d010957fea3778608e986a6176afda34cba84888b7092f053391e91778ae7c",
    SETUP: "8aa2b4bb7846fb5ce9ee45e4012b6ad920e05f06ceb64710b14b48b77200860f",
    SETUP + ".sha256": "65edad9f146f2e8bfe95b6a0f3e580e780778d48ce18383ce92f17006a2348a1",
}
BUNDLE_SIGNATURE = bytes.fromhex(
    "8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae"
)


def read_string(reader):
    size = 0
    for shift in range(0, 35, 7):
        value = reader.read(1)[0]
        size |= (value & 127) << shift
        if value < 128:
            if size > 4096:
                raise ValueError("Oversized bundle entry name")
            return reader.read(size).decode("utf-8")
    raise ValueError("Invalid bundle string")


def read_app_assemblies(portable_bytes, directory):
    """Read the v6 .NET HostModel Bundle/Manifest.cs and FileEntry.cs records."""
    signature = portable_bytes.index(BUNDLE_SIGNATURE)
    header, = struct.unpack_from("<q", portable_bytes, signature - 8)
    reader = io.BytesIO(portable_bytes[header:])
    major, minor, count = struct.unpack("<III", reader.read(12))
    if (major, minor) != (6, 0) or not 0 < count <= 4096:
        raise ValueError("Unexpected .NET bundle manifest")
    read_string(reader)
    reader.read(40)  # deps JSON location, runtimeconfig location, flags
    copied = set()
    for _ in range(count):
        offset, length, compressed, kind = struct.unpack("<qqqB", reader.read(25))
        name = read_string(reader)
        if name not in {"UpdateCenter.dll", "UpdateCenter.Core.dll", "UpdateCenter.Contracts.dll"}:
            continue
        if name in copied or kind != 1 or compressed or not 0 < length <= header - offset or offset < 0:
            raise ValueError("Unexpected managed assembly entry")
        data = portable_bytes[offset:offset + length]
        with (directory / name).open("xb") as output:
            output.write(data)
        print(f"Bundle {name} offset={offset} bytes={length} sha256={hashlib.sha256(data).hexdigest()}")
        copied.add(name)
    if "UpdateCenter.dll" not in copied:
        raise ValueError("Missing shipped app assembly")


def check_installed_payload(setup, portable):
    # This release contains a single solid Inno LZMA2 chunk. Its first file
    # is UpdateCenter.exe. Decode only this pinned installer layout.
    marker = b"zlb\x1a"
    if setup.count(marker) != 1:
        raise ValueError("Expected one Inno chunk in the pinned Setup")
    start = setup.index(marker) + len(marker)
    if setup[start] != 28:
        raise ValueError("Unexpected Inno LZMA2 dictionary property")
    decoder = lzma.LZMADecompressor(
        format=lzma.FORMAT_RAW, filters=[{"id": lzma.FILTER_LZMA2, "dict_size": 64 << 20}]
    )
    payload = bytearray(decoder.decompress(setup[start + 1:], max_length=len(portable)))
    if len(payload) != len(portable):
        raise ValueError("Unexpected executable length in Setup")
    # Inno Setup Compression.Base.pas and Setup.FileExtractor.pas use 64 KiB
    # blocks and a cumulative address when decoding their executable filter.
    instruction = re.compile(b"[\xe8\xe9]")
    for block in range(0, len(payload), 65536):
        stop = min(block + 65536, len(payload)) - 4
        position = block
        while match := instruction.search(payload, position, stop):
            address = match.start() + 1
            position = address + 4
            if payload[address + 3] not in (0, 255):
                continue
            absolute = int.from_bytes(payload[address:address + 3], "little")
            relative = (absolute - position) & 0xffffff
            payload[address:address + 3] = relative.to_bytes(3, "little")
            if relative & 0x800000:
                payload[address + 3] ^= 255
    if payload != portable:
        raise ValueError("Shipped Setup payload differs from public Portable")
    print("PASS Public200SetupContainsExactPublicPortable " + hashlib.sha256(payload).hexdigest())


def main(public, output):
    assets = {}
    for name, expected in PUBLIC.items():
        data = (public / name).read_bytes()
        actual = hashlib.sha256(data).hexdigest()
        if actual != expected:
            raise ValueError(f"Public asset {name} has unexpected SHA-256 {actual}")
        assets[name] = data
        print(f"PASS Public200Asset {name} {actual}")
    check_installed_payload(assets[SETUP], assets[PORTABLE])
    read_app_assemblies(assets[PORTABLE], output)


if __name__ == "__main__":
    main(Path(sys.argv[1]), Path(sys.argv[2]))
