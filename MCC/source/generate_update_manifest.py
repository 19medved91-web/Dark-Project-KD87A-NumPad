from pathlib import Path
import hashlib
import json
import re
import sys


def main():
    project = Path(__file__).resolve().parent.parent
    source = project / "source"
    release = project / "release"
    match = re.search(r'AssemblyFileVersion\("(\d+\.\d+\.\d+)\.0"\)',
                      (source / "Program.cs").read_text(encoding="utf-8-sig"))
    if not match:
        raise ValueError("Application version is missing")
    version = match.group(1)
    executable = "MEDVED_CONTROL_CENTER_" + version + ".exe"
    resources_only = len(sys.argv) == 3 and sys.argv[1] == "--resource-list"
    paths = [release / "WEBVIEW2_LICENSE.txt"]
    if not resources_only:
        paths.insert(0, release / executable)
    paths.extend(sorted((release / "Resources").rglob("*")))
    files = []
    names = set()
    for path in paths:
        if path.is_symlink():
            raise ValueError("Redirected release paths are not allowed")
        if path.is_dir():
            continue
        if not path.is_file():
            raise ValueError("Release file is missing: " + str(path))
        relative = path.relative_to(release).as_posix()
        if relative.casefold() in names:
            raise ValueError("Duplicate release path: " + relative)
        names.add(relative.casefold())
        data = path.read_bytes()
        if len(data) > 256 * 1024 * 1024:
            raise ValueError("Release file exceeds updater limit: " + relative)
        files.append({"path": relative, "bytes": len(data),
                      "sha256": hashlib.sha256(data).hexdigest()})
    if len(files) > 256 or sum(f["bytes"] for f in files) > 512 * 1024 * 1024:
        raise ValueError("Release exceeds updater limits")
    if resources_only:
        Path(sys.argv[2]).write_text(json.dumps(files, ensure_ascii=False), encoding="utf-8")
        return
    manifest = {"schema": 1, "product": "MEDVED_CONTROL_CENTER", "version": version,
                "executable": executable, "files": files}
    temporary = release / "update.json.tmp"
    temporary.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    temporary.replace(release / "update.json")
    print("Update metadata: version " + version + ", " + str(len(files)) + " files")


if __name__ == "__main__":
    main()
