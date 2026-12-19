#!/usr/bin/env python3
"""用最新发布目录重建 Windows zip 与 Linux tar.gz。

根目录的 classbar.exe / classbar 必须是 Launcher 的 apphost（官方构建会重命名），
不能直接用 app-2.1.0/ClassIsland.Desktop.exe，否则因根目录缺少对应 DLL 而启动无反应。

用法: python build_packages.py [--win-pub path] [--linux-pub path]
      [--win-launcher path] [--linux-launcher path]
"""

import argparse
import copy
import io
import os
import shutil
import tarfile
import zipfile

ROOT = os.path.dirname(os.path.abspath(__file__))
ART = os.path.dirname(ROOT)
WIN_PUB = os.path.join(ART, "windows", "pub7")
LINUX_PUB = os.path.join(ART, "linux", "pub7")
WIN_LAUNCHER = os.path.join(ART, "windows", "Launcher")
LINUX_LAUNCHER = os.path.join(ART, "linux", "Launcher")
WIN_ZIP = os.path.join(ART, "ClassBar-Windows-x64.zip")
LINUX_TAR = os.path.join(ART, "ClassBar-Linux-x64.tar.gz")
APP_DIR = "app-2.1.0"
APP_CURRENT = b"app-2.1.0"
EXCLUDE = {"Config", "Profiles", "Logs", "Cache", "Backups", "Temp"}


def root_files(root):
    """取安装源目录的根文件（Launcher 发布输出 + classbar 入口），供干净 CI 重建压缩包。"""
    out = []
    if not os.path.isdir(root):
        return out
    for f in sorted(os.listdir(root)):
        full = os.path.join(root, f)
        if os.path.isfile(full):
            out.append((f, full))
    return out


def root_members(root, skip=()):
    """ZipInfo / TarInfo 的通用文件列表，跳过由 rebuild_* 单独写入的入口。"""
    return [(rel, full) for rel, full in root_files(root) if rel not in skip]


def app_files(pub):
    out = []
    for base, dirs, files in os.walk(pub):
        dirs[:] = sorted(d for d in dirs if d not in EXCLUDE)
        for f in sorted(files):
            full = os.path.join(base, f)
            rel = os.path.relpath(full, pub).replace(os.sep, "/")
            out.append((rel, full))
    return out


def linux_mode(rel):
    if rel in ("ClassIsland.Desktop", "createdump"):
        return 0o755
    base = os.path.basename(rel)
    if base.endswith(".so") or ".so." in base:
        return 0o755
    return 0o644


def rebuild_zip():
    files = app_files(WIN_PUB)
    assert os.path.getsize(os.path.join(WIN_PUB, "ClassIsland.dll")) > 1_000_000

    tmp = WIN_ZIP + ".tmp"
    # 根文件直接从 Launcher 发布目录重建，CI 干净 checkout 无需旧压缩包。
    keep = []
    for rel, full in root_members(WIN_LAUNCHER, skip=("classbar.exe", "ClassIsland.exe", "PackageType")):
        with open(full, "rb") as fh:
            data = fh.read()
        info = zipfile.ZipInfo(rel)
        info.compress_type = zipfile.ZIP_DEFLATED
        info.date_time = (2026, 3, 21, 0, 0, 0)
        info.external_attr = 0o100755 << 16 if rel in ("ClassIsland.Launcher.exe", "createdump.exe") else 0o100644 << 16
        keep.append((info, data))

    with zipfile.ZipFile(tmp, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as zout:
        for info, data in keep:
            zout.writestr(info, data)

        # 根目录入口必须是 Launcher 的 apphost，而不是 app 的 apphost
        with open(os.path.join(WIN_LAUNCHER, "ClassIsland.Launcher.exe"), "rb") as fh:
            zout.writestr("classbar.exe", fh.read())

        # 目录条目
        dirs = {APP_DIR}
        for rel, _ in files:
            parts = rel.split("/")[:-1]
            for i in range(1, len(parts) + 1):
                dirs.add(APP_DIR + "/" + "/".join(parts[:i]))
        for d in sorted(dirs):
            zout.writestr(d + "/", b"")

        zout.writestr(APP_DIR + "/.current", APP_CURRENT)
        for rel, full in files:
            with open(full, "rb") as fh:
                zout.writestr(APP_DIR + "/" + rel, fh.read())

    os.replace(tmp, WIN_ZIP)
    with zipfile.ZipFile(WIN_ZIP) as z:
        names = z.namelist()
        print("WIN zip:", len(names), "entries,", round(os.path.getsize(WIN_ZIP) / 1048576, 1), "MB")
        print("  runtimes:", [n for n in names if "/runtimes/" in n])
        print("  dll:", z.getinfo(APP_DIR + "/ClassIsland.dll").file_size)


def rebuild_tar():
    files = app_files(LINUX_PUB)
    assert os.path.getsize(os.path.join(LINUX_PUB, "ClassIsland.dll")) > 1_000_000

    tmp = LINUX_TAR + ".tmp"
    with tarfile.open(tmp, "w:gz", compresslevel=6) as tout:
        # 根文件直接从 Launcher 发布目录重建，CI 干净 checkout 无需旧压缩包。
        for rel, full in root_members(LINUX_LAUNCHER, skip=("classbar", "ClassIsland", "PackageType")):
            with open(full, "rb") as fh:
                data = fh.read()
            ti = tarfile.TarInfo("./" + rel)
            ti.size = len(data)
            mode = 0o755 if rel in ("ClassIsland.Launcher", "createdump") or rel.endswith(".so") else 0o644
            ti.mode = mode
            ti.uid = ti.gid = 0
            ti.uname = ti.gname = "root"
            ti.mtime = 1774100000
            tout.addfile(ti, io.BytesIO(data))

        # 根目录入口必须是 Launcher 的 apphost
        with open(os.path.join(LINUX_LAUNCHER, "ClassIsland.Launcher"), "rb") as fh:
            launcher_data = fh.read()
        ti = tarfile.TarInfo("./classbar")
        ti.size = len(launcher_data)
        ti.mode = 0o755
        ti.uid = ti.gid = 0
        ti.uname = ti.gname = "root"
        ti.mtime = 1774100000
        tout.addfile(ti, io.BytesIO(launcher_data))

        def add_dir(name):
            ti = tarfile.TarInfo("./" + name)
            ti.type = tarfile.DIRTYPE
            ti.mode = 0o755
            ti.uid = ti.gid = 0
            ti.uname = ti.gname = "root"
            ti.mtime = 1774100000
            tout.addfile(ti)

        add_dir(APP_DIR)
        seen = set()
        for rel, _ in files:
            parts = rel.split("/")[:-1]
            for i in range(1, len(parts) + 1):
                d = "/".join(parts[:i])
                if d not in seen:
                    seen.add(d)
                    add_dir(APP_DIR + "/" + d)

        ti = tarfile.TarInfo("./" + APP_DIR + "/.current")
        ti.size = len(APP_CURRENT)
        ti.mode = 0o644
        ti.uid = ti.gid = 0
        ti.uname = ti.gname = "root"
        ti.mtime = 1774100000
        tout.addfile(ti, io.BytesIO(APP_CURRENT))

        for rel, full in files:
            with open(full, "rb") as fh:
                data = fh.read()
            ti = tarfile.TarInfo("./" + APP_DIR + "/" + rel)
            ti.size = len(data)
            ti.mode = linux_mode(rel)
            ti.uid = ti.gid = 0
            ti.uname = ti.gname = "root"
            ti.mtime = 1774100000
            tout.addfile(ti, io.BytesIO(data))

    os.replace(tmp, LINUX_TAR)
    with tarfile.open(LINUX_TAR, "r:gz") as t:
        ms = t.getmembers()
        print("LINUX tar:", len(ms), "entries,", round(os.path.getsize(LINUX_TAR) / 1048576, 1), "MB")
        print("  runtimes:", [(m.name, oct(m.mode)) for m in ms if "/runtimes/" in m.name])
        print("  exe:", [(m.name, oct(m.mode)) for m in ms
                         if m.name in ("./classbar", "./ClassIsland.Launcher", "./app-2.1.0/ClassIsland.Desktop")])


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--win-pub", default=WIN_PUB)
    parser.add_argument("--linux-pub", default=LINUX_PUB)
    parser.add_argument("--win-launcher", default=WIN_LAUNCHER)
    parser.add_argument("--linux-launcher", default=LINUX_LAUNCHER)
    args = parser.parse_args()
    WIN_PUB = args.win_pub
    LINUX_PUB = args.linux_pub
    WIN_LAUNCHER = args.win_launcher
    LINUX_LAUNCHER = args.linux_launcher
    rebuild_zip()
    rebuild_tar()
