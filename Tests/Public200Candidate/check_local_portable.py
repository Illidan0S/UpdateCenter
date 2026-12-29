"""Check the real local Portable. A non-installable test PE must fail release validation."""

import sys
from pathlib import Path
from read_packages import check_setup_identity, read_app_assemblies


if __name__ == "__main__":
    if len(sys.argv) not in (3, 4):
        raise ValueError("Expected fixture and smoke directories with an optional version")
    pair, smoke = map(Path, sys.argv[1:3])
    version = sys.argv[3] if len(sys.argv) > 3 else "2.1.3"
    if version not in ("2.1.3", "2.1.4"):
        raise ValueError("Unexpected offline migration version")
    portable = (pair / f"UpdateCenter-v{version}-Portable.exe").read_bytes()
    read_app_assemblies(portable, smoke, compare=True, label="OfflinePortable" + version.replace(".", ""))
    setup = (pair / f"UpdateCenter-Setup-v{version}.exe").read_bytes()
    try:
        check_setup_identity(setup, version)
    except ValueError as error:
        if "Unexpected product name, version or AppId" not in str(error):
            raise
        print("PASS OfflineFixtureCannotPassReleaseIdentity")
    else:
        raise ValueError("Offline fixture was recognized as a release installer")
