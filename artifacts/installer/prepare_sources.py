#!/usr/bin/env python3
"""从 dotnet publish 输出重建 MSI/deb 源目录（供 CI 干净构建使用）。

用法:
  python prepare_sources.py --win-pub PATH --linux-pub PATH \
      --win-launcher PATH --linux-launcher PATH
"""

import argparse
import os
import shutil

ROOT = os.path.dirname(os.path.abspath(__file__))
ART = os.path.dirname(ROOT)
APP_DIR = "app-2.1.0"
JUNK = {"Config", "Profiles", "Logs", "Cache", "Backups", "Temp"}


def prepare(root, launcher, pub, entry, package_type):
    if os.path.exists(root):
        shutil.rmtree(root)
    os.makedirs(root)

    # 根目录复制 Launcher 的完整发布输出（apphost 需要同目录的 DLL 才能启动）。
    for name in sorted(os.listdir(launcher)):
        src = os.path.join(launcher, name)
        dst = os.path.join(root, name)
        if os.path.isdir(src):
            shutil.copytree(src, dst, symlinks=True)
        else:
            shutil.copy2(src, dst)

    # CI 可在 Windows runner 上交叉发布 Linux Launcher，不能按宿主系统选入口名。
    candidates = ("ClassIsland.Launcher.exe", "ClassIsland.Launcher")
    apphost = next((n for n in candidates if os.path.isfile(os.path.join(launcher, n))), None)
    if apphost is None:
        raise FileNotFoundError("launcher apphost not found in: " + launcher)
    shutil.copy2(os.path.join(launcher, apphost), os.path.join(root, entry))

    app_dest = os.path.join(root, APP_DIR)
    shutil.copytree(pub, app_dest)
    for junk in JUNK:
        p = os.path.join(app_dest, junk)
        if os.path.isdir(p):
            shutil.rmtree(p)

    with open(os.path.join(app_dest, ".current"), "w", encoding="utf-8") as f:
        f.write(APP_DIR)
    with open(os.path.join(root, "PackageType"), "w", encoding="utf-8") as f:
        f.write(package_type)

    print("prepared:", root, "files:", sum(len(fs) for _, _, fs in os.walk(root)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--win-pub", required=True)
    parser.add_argument("--linux-pub", required=True)
    parser.add_argument("--win-launcher", required=True)
    parser.add_argument("--linux-launcher", required=True)
    args = parser.parse_args()
    prepare(os.path.join(ROOT, "win_app"), args.win_launcher, args.win_pub,
            "classbar.exe", "installer")
    prepare(os.path.join(ROOT, "linux_root"), args.linux_launcher, args.linux_pub,
            "classbar", "deb")
