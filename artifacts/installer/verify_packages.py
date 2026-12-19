#!/usr/bin/env python3
"""校验四类安装包：入口、DLL、软链与可执行位。供 CI 和本地使用。"""

import hashlib
import io
import os
import tarfile
import zipfile

ROOT = os.path.dirname(os.path.abspath(__file__))
ART = os.path.dirname(ROOT)


def md5(b):
    return hashlib.md5(b).hexdigest()


def md5f(p):
    with open(p, "rb") as f:
        return hashlib.md5(f.read()).hexdigest()


def main():
    win_launcher = md5f(os.path.join(ART, "windows", "Launcher-ci", "ClassIsland.Launcher.exe"))
    lin_launcher = md5f(os.path.join(ART, "linux", "Launcher-ci", "ClassIsland.Launcher"))
    win_dll = md5f(os.path.join(ART, "windows", "pub-ci", "ClassIsland.dll"))
    lin_dll = md5f(os.path.join(ART, "linux", "pub-ci", "ClassIsland.dll"))

    with zipfile.ZipFile(os.path.join(ART, "ClassBar-Windows-x64.zip")) as z:
        names = z.namelist()
        assert "classbar.exe" in names
        assert "ClassIsland.exe" not in names
        assert md5(z.read("classbar.exe")) == win_launcher
        assert md5(z.read("app-2.1.0/ClassIsland.dll")) == win_dll

    with tarfile.open(os.path.join(ART, "ClassBar-Linux-x64.tar.gz"), "r:gz") as t:
        assert md5(t.extractfile("./classbar").read()) == lin_launcher
        assert md5(t.extractfile("./app-2.1.0/ClassIsland.dll").read()) == lin_dll
        assert next(m for m in t.getmembers()
                    if m.name.endswith("libminiaudio.so")).mode & 0o111

    raw = open(os.path.join(ART, "ClassBar-2.1.0-amd64.deb"), "rb").read()
    pos, members = 8, {}
    while pos < len(raw):
        h = raw[pos:pos + 60]
        name = h[:16].decode().strip().rstrip("/")
        size = int(h[48:58].decode())
        members[name] = raw[pos + 60:pos + 60 + size]
        pos += 60 + size + size % 2
    d = tarfile.open(fileobj=io.BytesIO(members["data.tar.gz"]), mode="r:gz")
    assert md5(d.extractfile("./opt/classbar/classbar").read()) == lin_launcher
    assert md5(d.extractfile("./opt/classbar/app-2.1.0/ClassIsland.dll").read()) == lin_dll
    assert next(m for m in d.getmembers()
                if m.name == "./usr/bin/classbar").linkname == "/opt/classbar/classbar"

    assert os.path.getsize(os.path.join(ART, "ClassBar-2.1.0-x64.msi")) > 50 * 1024 * 1024
    print("all packages verified")


if __name__ == "__main__":
    main()
