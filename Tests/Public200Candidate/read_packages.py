"""Read the shipped app without running the Portable or the Setup. Python stdlib only."""

import argparse
import hashlib
import io
import lzma
from pathlib import Path
import re
import struct
import zlib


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
PUBLIC_202 = {
    "UpdateCenter-v2.0.2-Portable.exe": "3a7484bf9e8acde5f89230b5bcbfb195ee81fe12a45fbd63df02b7d532488191",
    "UpdateCenter-Setup-v2.0.2.exe": "04818d3958e975f8177c293b24452c7205706460908eaf605cab6d8d473f2aa3",
    "UpdateCenter-v2.0.2-Portable.exe.sha256": "c03a2564ec58817b80a449e1aa5800bb23ab825170a0cb285591a7b7a0876ec6",
    "UpdateCenter-Setup-v2.0.2.exe.sha256": "b9379436aef719ed3adf5c737dd71a3ba98c656ed2d328d5d01fa72e5e24aaf7",
    "UpdateCenter-v2.0.2-update.json": "333e670eae0fafa935efa1353f197e0d58e3d20fe4ecfac38abf9660ef0374ae",
}
PUBLIC_210 = {
    "UpdateCenter-v2.1.0-Portable.exe": "1bfbe3de40dd171208262729eabfa006daaa682a6bb61d348cb8374dff52c483",
    "UpdateCenter-Setup-v2.1.0.exe": "a37f4c2161c70fb508052330f90184b21088d46d2e7a7048a4cf3732b734174a",
    "UpdateCenter-v2.1.0-Portable.exe.sha256": "b712ad7b79c20eefa8888c3886891c2a7eb6759bf48c79a0283d6f592abd5bbb",
    "UpdateCenter-Setup-v2.1.0.exe.sha256": "8df01912e95d2a20b62064aa0e2a30e208b07e08383b85ab00f60ff0504ee192",
    "UpdateCenter-v2.1.0-update.json": "dc0080a787984791e10f130461279cd438d91d890c5bd62c2e37b7d5063a5b96",
}
PUBLIC_211 = {
    "UpdateCenter-Setup-v2.1.1.exe": "a02585ca9ee3c241e3e92b489e3a9753024cb7ccc066de9fb09f8e5d5e7a7e72",
    "UpdateCenter-Setup-v2.1.1.exe.sha256": "6a69c60f9c97d88c0cfe3184c5d16204a9d02076eea2c5b004ee2169dfa4be09",
    "UpdateCenter-v2.1.1-Portable.exe": "772fc7e7d39deafc4d7bd058c4c79963c861c2e520d000113b4d3fc2115fd105",
    "UpdateCenter-v2.1.1-Portable.exe.sha256": "aedf0e6de6eadbf3bad8961853329caa6d34989473a6743090028ca23af071ca",
    "UpdateCenter-v2.1.1-update.json": "faed9d28e678dd5fcb0890976614afca81bc0e81fd604d34da8b805be2f087be",
}
PUBLIC_212 = {
    "UpdateCenter-Setup-v2.1.2.exe": "e99d7ac895228ff5970ec2b7c04b29044fd8578d34a3e8c8ad37d2fb39eef2c6",
    "UpdateCenter-Setup-v2.1.2.exe.sha256": "b12188a05f904a33a6ad1fad20c9f27be5acc384c5b2561ba1a7088a99555c7e",
    "UpdateCenter-v2.1.2-Portable.exe": "0dd7fef28b69d899904c652b000d2bb64676d05199cd7f255c35e5fe07c3e74c",
    "UpdateCenter-v2.1.2-Portable.exe.sha256": "47a6402070ed2f7c0b71bc2958d9ff38dcfa7a47eb8c7387aa1cdf60d4374c3f",
    "UpdateCenter-v2.1.2-update.json": "18fb55a78b67fa755f363609bbfe245831e7fa50ec9aa8f9ff62c7fd37f10be3",
}
# GitHub release 500030926. Validate all five assets before loading any assemblies.
PUBLIC_213 = {
    "UpdateCenter-Setup-v2.1.3.exe": "71e8fa53e3ad3d8bac8974ab741def124356240fe94562580e2eb31a0feac5a0",
    "UpdateCenter-Setup-v2.1.3.exe.sha256": "98c80d80a06f0306b3ce40e5e29b36732761bebb5ce4789d50537fcac86ea2c2",
    "UpdateCenter-v2.1.3-Portable.exe": "f75e9940883ffe00b30d63c5038ec38cab533f6b450e3dc5cfa324d50d07531b",
    "UpdateCenter-v2.1.3-Portable.exe.sha256": "c2e922a48b3bc470bde3b2822e7ca085f47d5e5c7eecad422de52d3df9ec7f2a",
    "UpdateCenter-v2.1.3-update.json": "374feee4de48002c44ba6c17bbedd0cc466d75e5ea4def207383f798c2af6a7c",
}
PUBLISHED = {"2.0.0": PUBLIC, "2.0.2": PUBLIC_202, "2.1.0": PUBLIC_210, "2.1.1": PUBLIC_211, "2.1.2": PUBLIC_212, "2.1.3": PUBLIC_213}
PREDECESSORS = {
    "2.0.0": (),
    "2.0.2": ("2.0.0",),
    "2.1.0": ("2.0.0", "2.0.2"),
    "2.1.1": ("2.0.0", "2.0.2", "2.1.0"),
    "2.1.2": ("2.0.2", "2.1.0", "2.1.1"),
    "2.1.3": ("2.0.0", "2.0.2", "2.1.0", "2.1.1", "2.1.2"),
    "2.1.4": ("2.0.0", "2.0.2", "2.1.0", "2.1.1", "2.1.2", "2.1.3"),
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


def read_app_assemblies(portable_bytes, directory, *, compare=False, label="Candidate210"):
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
        if name not in {"UpdateCenter.dll", "UpdateCenter.Core.dll", "UpdateCenter.Contracts.dll",
                        "UpdateCenter.RemoteClient.dll", "System.Security.Cryptography.ProtectedData.dll"}:
            continue
        if name in copied or kind != 1 or compressed or not 0 < length <= header - offset or offset < 0:
            raise ValueError("Unexpected managed assembly entry")
        data = portable_bytes[offset:offset + length]
        if compare:
            if (directory / name).read_bytes() != data:
                raise ValueError(f"Smoke harness DLL differs from shipped candidate: {name}")
        else:
            with (directory / name).open("xb") as output:
                output.write(data)
        print(f"Bundle {name} offset={offset} bytes={length} sha256={hashlib.sha256(data).hexdigest()}")
        copied.add(name)
    if "UpdateCenter.dll" not in copied:
        raise ValueError("Missing shipped app assembly")
    if compare:
        if len(copied) != 5:
            raise ValueError("Missing migration assembly in candidate")
        print(f"PASS {label}SmokeAssembliesMatchPackagedBytes")


def check_installed_payload(setup, portable, label="Public200"):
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
    print(f"PASS {label}SetupContainsExactPublicPortable " + hashlib.sha256(payload).hexdigest())


def check_setup_identity(setup, version):
    """Read only the pinned Inno 7.1.1 layout used by both packages, without launching Setup."""
    header = setup.rindex(b"Inno Setup Setup Data (7.1.1)") + 64 + 53
    crc, size, compressed = struct.unpack_from("<IQB", setup, header)
    if crc != zlib.crc32(setup[header + 4:header + 13]) or not 1 <= size <= 1 << 20 or compressed != 1:
        raise ValueError("Invalid Inno setup header")
    pos = header + 13
    end = pos + size
    stream = bytearray()
    while pos < end:
        checksum, = struct.unpack_from("<I", setup, pos)
        block = setup[pos + 4:min(pos + 4 + 4096, end)]
        if not block or zlib.crc32(block) != checksum:
            raise ValueError("Invalid Inno header block")
        stream.extend(block)
        pos += 4 + len(block)
    if stream[:5] != b"\x5d\x00\x00\x20\x00":
        raise ValueError("Unexpected Inno header compression")
    decoder = lzma.LZMADecompressor(
        format=lzma.FORMAT_RAW, filters=[{"id": lzma.FILTER_LZMA1, "dict_size": 2 << 20}]
    )
    data = decoder.decompress(stream[5:], max_length=4 << 20)
    if not decoder.eof or decoder.unused_data:
        raise ValueError("Incomplete or unexpected Inno setup metadata")
    # AppName, AppVerName and the escaped AppId are the first three length-prefixed strings.
    app_id = "{{AA563914-ED53-47F0-A8E6-92232F72D06C}"
    offset = 0
    for text in ("Update Center", "Update Center v" + version, app_id):
        expected = text.encode("utf-16le")
        if data[offset:offset + 4 + len(expected)] != struct.pack("<I", len(expected)) + expected:
            raise ValueError("Unexpected product name, version or AppId in compiled Setup")
        offset += 4 + len(expected)
    required = [r"{localappdata}\Programs\UpdateCenter", "/SELFUPDATE"]
    # The compiled script shares constants with older branches. The 5.1
    # predicate tests additionally check rejection of excluded predecessors.
    for previous in PREDECESSORS[version]:
        required.append(PUBLISHED[previous][f"UpdateCenter-v{previous}-Portable.exe"].upper())
    if any(value.encode("utf-16le") not in data for value in required):
        raise ValueError("Missing destination, self-update switch or predecessor pin in compiled Setup")
    print(f"PASS CompiledSetupIdentity {version} AppId={app_id[1:]} default={required[0]} pins={len(required)-2}")


def verify_public(public, version):
    assets = {}
    label = "Public" + version.replace(".", "")
    for name, expected in PUBLISHED[version].items():
        data = (public / name).read_bytes()
        actual = hashlib.sha256(data).hexdigest()
        if actual != expected:
            raise ValueError(f"Public asset {name} has unexpected SHA-256 {actual}")
        assets[name] = data
        print(f"PASS {label}Asset {name} {actual}")
    return assets


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("public", type=Path)
    parser.add_argument("--version", required=True, choices=PUBLISHED)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--target", choices=("2.1.0", "2.1.1", "2.1.2", "2.1.3", "2.1.4"))
    parser.add_argument("--candidate", type=Path)
    parser.add_argument("--smoke", type=Path)
    args = parser.parse_args()
    version = args.version
    if args.target and version not in PREDECESSORS[args.target]:
        parser.error(f"Unsupported migration from {version} to {args.target}")
    assets = verify_public(args.public, version)
    if not args.output:
        if args.target or args.candidate or args.smoke:
            parser.error("Candidate comparison requires public assembly extraction")
        return
    portable = assets[f"UpdateCenter-v{version}-Portable.exe"]
    setup = assets[f"UpdateCenter-Setup-v{version}.exe"]
    check_installed_payload(setup, portable, "Public" + version.replace(".", ""))
    read_app_assemblies(portable, args.output)
    check_setup_identity(setup, version)
    if args.target or args.candidate or args.smoke:
        if not (args.target and args.candidate and args.smoke):
            parser.error("Expected target version, candidate and smoke directories")
        label = "Candidate" + args.target.replace(".", "")
        setup = (args.candidate / f"UpdateCenter-Setup-v{args.target}.exe").read_bytes()
        check_setup_identity(setup, args.target)
        target = (args.candidate / f"UpdateCenter-v{args.target}-Portable.exe").read_bytes()
        check_installed_payload(setup, target, label)
        read_app_assemblies(target, args.smoke, compare=True, label=label)


if __name__ == "__main__":
    main()
