#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""ClassBar 一键发布脚本

把「提交代码 → 推送 GitHub → 本地构建安装包 →（可选）打 tag 触发 Actions 发行」
串成一条命令。构建失败会中止，不会推送坏代码。

用法示例：
  python release.py -m "修复提醒恢复逻辑"
      提交 + 推送 + 本地构建四个安装包（不发行 Release）

  python release.py -m "新版本" --release
      上面全部 + 打 tag 推送，触发 GitHub Actions 构建并创建 Release

  python release.py -m "仅同步代码" --no-build
      只提交 + 推送，不本地构建（代码同步 / 交给 Actions 构建）

  python release.py -m "..." --release --tag v2.1.3
      指定 Release 版本号（不给则自动在最大 v* tag 上 +1）

  python release.py -m "..." --dry-run
      只打印将要执行的命令，不实际执行、不询问

  python release.py -m "..." --yes
      跳过交互确认，直接执行

产物（artifacts/ 下）：
  ClassBar-2.1.0-x64.msi          Windows 安装包
  ClassBar-Windows-x64.zip        Windows 便携版
  ClassBar-2.1.0-amd64.deb        Debian/Ubuntu 安装包
  ClassBar-Linux-x64.tar.gz       Linux 便携版
"""

import argparse
import os
import re
import shutil
import subprocess
import sys

REPO = os.path.dirname(os.path.abspath(__file__))
ART = os.path.join(REPO, "artifacts")
INSTALLER = os.path.join(ART, "installer")
PY = sys.executable
SECRETS = os.path.join(REPO, "ClassIsland", "secrets.g.cs")
REMOTE = "classbar"
BRANCH = "master"

SECRETS_CONTENT = """namespace ClassIsland.Services.SpeechService;

public static partial class GptSovitsSecrets
{
#if PublishBuilding
    public const string PrivateKey = "";
    public const string PrivateKeyPassPhrase = "";
    public const bool IsSecretsFilled = false;
#endif
}
"""

DRY = False
STEP = 0


def say(msg=""):
    print(msg, flush=True)


def step(title):
    global STEP
    STEP += 1
    say(f"\n=== [{STEP}] {title} ===")


def fail(msg):
    print(f"\n[失败] {msg}", file=sys.stderr, flush=True)
    raise SystemExit(1)


def run(cmd, cwd=None, env=None, check=True):
    shown = " ".join(str(c) for c in cmd)
    if cwd and os.path.abspath(cwd) != REPO:
        shown = f"(cd {cwd}) {shown}"
    say(f"$ {shown}")
    if DRY:
        return ""
    r = subprocess.run(cmd, cwd=cwd or REPO, env=env)
    if check and r.returncode != 0:
        fail(f"命令退出码 {r.returncode}: {shown}")
    return r


def capture(cmd, cwd=None):
    r = subprocess.run(cmd, cwd=cwd or REPO, capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    return r.stdout


def has_changes():
    return bool(capture(["git", "status", "--porcelain"]).strip())


def next_tag():
    out = capture(["git", "tag", "-l", "v*"])
    best = (0, 0, 0)
    for line in out.splitlines():
        m = re.fullmatch(r"v(\d+)\.(\d+)\.(\d+)", line.strip())
        if m:
            ver = tuple(int(x) for x in m.groups())
            if ver > best:
                best = ver
    return f"v{best[0]}.{best[1]}.{best[2] + 1}"


def check_tools():
    for tool in ("git", "dotnet", "python", "wix"):
        if shutil.which(tool) is None:
            fail(f"找不到工具 {tool}，请确认已加入 PATH")


def normalize_version_tag(hint):
    """版本生成器只接受纯数字 tag，v2.1.0 这类会编译失败。

    构建前临时清掉本地 tag 并造一个纯数字 tag，返回 (原tag快照, 临时tag)。
    """
    if DRY:
        return "", "2.1.0.2"
    snapshot = capture(["git", "for-each-ref", "--format=%(refname:short) %(objectname)", "refs/tags"])
    for line in capture(["git", "tag", "-l"]).splitlines():
        name = line.strip()
        if name:
            subprocess.run(["git", "tag", "-d", name], cwd=REPO, capture_output=True)
    m = re.match(r"v?(\d+)\.(\d+)\.(\d+)", hint or "")
    num_tag = f"{m.group(1)}.{m.group(2)}.{m.group(3)}.2" if m else "2.1.0.2"
    subprocess.run(["git", "tag", num_tag], cwd=REPO, check=True)
    say(f"临时版本 tag: {num_tag}（构建后恢复原 tag）")
    return snapshot, num_tag


def restore_version_tags(snapshot, num_tag):
    if DRY or not num_tag:
        return
    subprocess.run(["git", "tag", "-d", num_tag], cwd=REPO, capture_output=True)
    restored = []
    for line in snapshot.splitlines():
        parts = line.split()
        if len(parts) == 2:
            subprocess.run(["git", "tag", parts[0], parts[1]], cwd=REPO, capture_output=True)
            restored.append(parts[0])
    say(f"已恢复原 tag: {', '.join(restored) if restored else '（无）'}")


def build_local(tag_hint=None):
    """写 secrets 占位 → 双平台发布 → 打包 → 校验；finally 清理 secrets 与临时 tag。"""
    snapshot, num_tag = normalize_version_tag(tag_hint)
    with open(SECRETS, "w", encoding="utf-8") as f:
        f.write(SECRETS_CONTENT)
    try:
        step("发布 Windows 程序集")
        run(["dotnet", "publish", "ClassIsland.Desktop/ClassIsland.Desktop.csproj",
             "-c", "Release", "-r", "win-x64", "--self-contained", "true",
             "-p:PublishBuilding=true", "-p:PublishPlatform=windows",
             "-p:ClassIsland_PlatformTarget=x64", "-m:1",
             "-o", "artifacts/windows/pub-ci", "--nologo"])

        step("发布 Linux 程序集")
        run(["dotnet", "publish", "ClassIsland.Desktop/ClassIsland.Desktop.csproj",
             "-c", "Release", "-r", "linux-x64", "--self-contained", "true",
             "-p:PublishBuilding=true", "-p:PublishPlatform=linux",
             "-p:ClassIsland_PlatformTarget=x64", "-m:1",
             "-o", "artifacts/linux/pub-ci", "--nologo"])

        step("发布 Windows Launcher")
        run(["dotnet", "publish", "ClassIsland.Launcher/ClassIsland.Launcher.csproj",
             "-c", "Release", "-r", "win-x64", "--self-contained", "true",
             "-p:PublishBuilding=true", "-p:PublishPlatform=windows",
             "-p:ClassIsland_PlatformTarget=x64", "-m:1",
             "-o", "artifacts/windows/Launcher-ci", "--nologo"])

        step("发布 Linux Launcher")
        run(["dotnet", "publish", "ClassIsland.Launcher/ClassIsland.Launcher.csproj",
             "-c", "Release", "-r", "linux-x64", "--self-contained", "true",
             "-p:PublishBuilding=true", "-p:PublishPlatform=linux",
             "-p:ClassIsland_PlatformTarget=x64", "-m:1",
             "-o", "artifacts/linux/Launcher-ci", "--nologo"])

        common = ["--win-pub", "artifacts/windows/pub-ci",
                  "--linux-pub", "artifacts/linux/pub-ci",
                  "--win-launcher", "artifacts/windows/Launcher-ci",
                  "--linux-launcher", "artifacts/linux/Launcher-ci"]

        step("准备 MSI/deb 源目录")
        run([PY, "artifacts/installer/prepare_sources.py"] + common)

        step("构建 Windows zip 与 Linux tar.gz")
        run([PY, "artifacts/installer/build_packages.py"] + common)

        step("构建 MSI")
        run(["wix", "build", "ClassBar.wxs", "-o", "ClassBar-2.1.0-x64.msi",
             "-arch", "x64", "-nologo"], cwd=INSTALLER)
        if not DRY:
            shutil.copy2(os.path.join(INSTALLER, "ClassBar-2.1.0-x64.msi"),
                         os.path.join(ART, "ClassBar-2.1.0-x64.msi"))

        step("构建 deb")
        env = os.environ.copy()
        env["DEB_STAGE"] = "deb_stage_local"
        run([PY, "build_deb.py"], cwd=INSTALLER, env=env)

        step("校验四类安装包")
        run([PY, "artifacts/installer/verify_packages.py"])
    finally:
        if not DRY and os.path.exists(SECRETS):
            os.remove(SECRETS)
            say("已清理临时 secrets.g.cs")
        restore_version_tags(snapshot, num_tag)


def show_outputs():
    if DRY:
        return
    say("\n产物：")
    for name in ("ClassBar-2.1.0-x64.msi", "ClassBar-Windows-x64.zip",
                 "ClassBar-2.1.0-amd64.deb", "ClassBar-Linux-x64.tar.gz"):
        p = os.path.join(ART, name)
        if os.path.exists(p):
            say(f"  {name}  {os.path.getsize(p) / 1048576:.1f} MB")
        else:
            say(f"  {name}  (缺失)")


def main():
    global DRY
    ap = argparse.ArgumentParser(
        description="ClassBar 一键发布：提交 + 推送 + 本地构建 +（可选）Actions 发行",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog="详见脚本头部注释中的用法示例。")
    ap.add_argument("-m", "--message", help="提交信息（省略则交互输入）")
    ap.add_argument("--no-build", action="store_true", help="跳过本地构建，只提交推送")
    ap.add_argument("--release", action="store_true", help="打 tag 推送，触发 Actions 构建并创建 Release")
    ap.add_argument("--tag", help="Release 版本号，如 v2.1.3；省略则自动取最大 v* +1")
    ap.add_argument("--dry-run", action="store_true", help="只打印命令，不执行、不询问")
    ap.add_argument("-y", "--yes", action="store_true", help="跳过交互确认")
    args = ap.parse_args()

    DRY = args.dry_run

    if not args.message and not DRY:
        args.message = input("提交信息: ").strip()
    if not args.message:
        fail("必须提供提交信息（-m）")

    tag = None
    if args.release:
        tag = args.tag or (next_tag() if not DRY else "v<auto>")
        if not DRY:
            exists = capture(["git", "tag", "-l", tag]).strip()
            if exists:
                fail(f"tag {tag} 已存在，请用 --tag 指定新版本号")

    say("=== ClassBar 发布计划 ===")
    say(f"  提交信息 : {args.message}")
    say(f"  本地构建 : {'否' if args.no_build else '是'}")
    say(f"  推送      : {REMOTE}/{BRANCH}")
    say(f"  Actions 发行 : {'是 -> ' + tag if args.release else '否'}")
    say("")

    if not DRY and not args.yes:
        ans = input("确认执行？[Y/n] ").strip().lower()
        if ans not in ("", "y", "yes"):
            say("已取消")
            return

    if not DRY:
        check_tools()

    # 1) 提交
    step("提交代码")
    if has_changes() or DRY:
        run(["git", "add", "-A"])
        run(["git", "commit", "-m", args.message])
    else:
        say("工作区干净，跳过提交")

    # 2) 本地构建（失败即中止，不会推送）
    if not args.no_build:
        build_local(tag)
        show_outputs()

    # 3) 推送 master
    step("推送到 GitHub")
    run(["git", "push", REMOTE, BRANCH])

    # 4) 打 tag 触发 Actions 发行
    if args.release:
        step("打 tag 触发 Actions 构建与发行")
        run(["git", "tag", tag])
        run(["git", "push", REMOTE, tag])
        say(f"\n已推送 {tag}，GitHub Actions 将自动构建并创建 Release。")
        say(f"查看：https://github.com/li2012China/ClassBar/actions")

    say("\n完成。")


if __name__ == "__main__":
    main()
