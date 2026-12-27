"""Check the real local Portable. A non-installable test PE must fail release validation."""

import sys
from pathlib import Path
from read_packages import check_setup_identity, read_app_assemblies


if __name__ == "__main__":
    pair, smoke = map(Path, sys.argv[1:])
    portable = (pair / "UpdateCenter-v2.1.3-Portable.exe").read_bytes()
    read_app_assemblies(portable, smoke, compare=True, label="OfflinePortable213")
    setup = (pair / "UpdateCenter-Setup-v2.1.3.exe").read_bytes()
    try:
        check_setup_identity(setup, "2.1.3")
    except ValueError as error:
        if "Unexpected product name, version or AppId" not in str(error):
            raise
        print("PASS OfflineFixtureCannotPassReleaseIdentity")
    else:
        raise ValueError("Offline fixture was recognized as a release installer")
