"""Build the offline package from KevinM's release. Run from the repository root."""
import hashlib
import subprocess
import tempfile
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

VERSION = "2.2.0"
SHA256 = "6d84bf8429bd08cd121f9cacb755c4f59b1c5205f1b2ac0b5f702af0bf685c25"


def adapt(path, data):
    # Quasar's in-memory filesystem keeps double slashes and cannot resolve
    # consecutive parent directories. Keep the graphics loader one level closer.
    if path == "library/retry.asm":
        data = data.replace(b'("",', b'(".",').replace(b"incsrc(code/include,gfx)", b"incsrc(code,gfx)")
    elif path == "retry_config/code/include/gfx.asm":
        path = "retry_config/code/gfx.asm"
        data = data.replace(b"../../gfx/", b"../gfx/")
    elif path == "retry_config/code/check_incompatibilities.asm":
        # A prepared Pipe Dream base has the LM screen and midway routines
        # without the editor's version string. Leave the other checks intact.
        data = data.replace(b"read1($0FF0A0) != $FF",
                            b"read1($0FF0A0) != $FF || and(equal(read1($03BCDC),$5C),equal(read1($05D9E3),$22))")
    return path, data


def pack(archive):
    if hashlib.sha256(archive.read_bytes()).hexdigest() != SHA256:
        raise ValueError("Unexpected Retry System release checksum")
    with ZipFile(archive) as source, ZipFile("src/data/uberpacks/retry-system.zip", "w") as dest:
        for name in sorted(source.namelist()):
            if name.endswith("/") or not name.startswith(("src/library/", "src/gamemode/", "src/retry_config/")):
                continue
            path, data = adapt(name.removeprefix("src/"), source.read(name))
            dest.writestr(ZipInfo(path), data, compress_type=ZIP_DEFLATED)
        Path("assets/licenses/Retry-System-UNLICENSE.txt").write_bytes(source.read("UNLICENSE"))


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as folder:
        archive = Path(folder) / f"retry-system_v{VERSION}.zip"
        subprocess.run(["gh", "release", "download", f"v{VERSION}", "--repo", "kkevinm/retry-system",
                        "--pattern", archive.name, "--dir", folder], check=True)
        pack(archive)
