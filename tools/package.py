"""--rid 在当前平台构建 Native AOT 更新包。省略时从各平台已发布的原生目录生成 ZIP。

本地验证示例
    python tools/package.py --rid win-x64

正式发布
    修改 MsgAgentBridge.csproj 的 Version，提交后推送同版本的 vX.Y.Z 标签。
    .github/workflows/release.yml 统一发布四个渠道。手工发布时需同时上传各渠道的
    releases.<rid>.json 和对应的完整 .nupkg，仅上传安装包无法让已有客户端更新。

客户端
    旧 ZIP 用户需先换用 Velopack 安装包或便携版。启动时和每 6 小时检查一次，
    下载后在下次启动时安装。Windows 需从托盘退出，关闭主窗口仅隐藏应用。
    默认从公开仓库获取更新，无需配置 GitHub 令牌。
"""
from pathlib import Path
import json
import plistlib
import zipfile
import hashlib
import argparse
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parents[1]
artifacts = root / "artifacts"
rids = ("win-x64", "linux-x64", "osx-x64", "osx-arm64")
parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
parser.add_argument("--rid", choices=rids, help="执行 Native AOT 发布并生成 Velopack 更新渠道")
parser.add_argument("--aot", action="store_true", help=argparse.SUPPRESS)
parser.add_argument("--tag", help="校验 GitHub 标签必须等于 v 加项目版本号")
parser.add_argument("--source", type=Path, default=artifacts, help="包含四个平台发布目录的暂存目录")
parser.add_argument("--windows-only", action="store_true", help="仅更新 Windows，在校验其他平台的现有包后重新计算校验和")
options = parser.parse_args()
if options.aot and not options.rid:
    parser.error("--aot 需要指定 --rid")
staging = options.source
project = root / "src/MsgAgentBridge/MsgAgentBridge.csproj"
config = ET.parse(project)
version = config.findtext("PropertyGroup/Version")
if options.tag and options.tag != f"v{version}":
    parser.error(f"标签与项目版本不一致，预期 v{version}")
info = dict(CFBundleExecutable="MsgAgentBridge", CFBundleName="MsgAgentBridge", CFBundleVersion=version,
            CFBundleShortVersionString=version, CFBundleIdentifier="app.msgagentbridge.desktop",
            CFBundlePackageType="APPL", NSHighResolutionCapable=True,
            NSAppleEventsUsageDescription="用于定位微信多选转发按钮。")


def atom_license(obj=project.parent / "obj"):
    assets = json.loads((obj / "project.assets.json").read_text(encoding="utf-8-sig"))
    atom = next(key for key in assets["libraries"] if key.startswith("AtomUI.Desktop.Controls/"))
    return next(path for folder in assets["packageFolders"]
                if (path := Path(folder) / assets["libraries"][atom]["path"] / "LICENSE").exists())


def verify_windows_icon(path):
    # Windows 快捷方式读取 EXE 的图标资源，无法使用 Avalonia 的窗口图标。
    import ctypes
    count = ctypes.windll.shell32.ExtractIconExW
    count.restype = ctypes.c_uint
    if count(str(path), -1, None, None, 0) in (0, 0xffffffff):
        raise ValueError(f"无法读取 Windows 图标 {path}")


def verify_native(source, exe):
    # 原生主程序不依赖同名托管程序集，拒绝旧目录或混合输出。
    if not (source / exe).is_file() or (source / "MsgAgentBridge.dll").exists():
        raise ValueError(f"需要干净的 Native AOT 发布目录 {source}")


def pack_release(rid, source):
    build = artifacts / "aot-build" / rid
    command = ["dotnet", "publish", project, "-c", "Release", "-r", rid, "--self-contained", "-o", source]
    # 各平台使用独立的 AOT 构建目录，避免混入日常调试文件。
    command.extend(["-p:PublishAot=true", "--artifacts-path", build, "-m:1"])
    subprocess.run(command, cwd=root, check=True)
    exe = "MsgAgentBridge.exe" if rid.startswith("win") else "MsgAgentBridge"
    verify_native(source, exe)
    # 调试符号保留在构建目录中，不放入分发包。
    for item in source.iterdir():
        if item.is_file() and item.suffix in (".pdb", ".dbg"):
            item.unlink()
        elif item.is_dir() and item.name == "MsgAgentBridge.dSYM":
            shutil.rmtree(item)
    for name in ("Capture/Native/toolbar.py", "Capture/Native/toolbar.js"):
        if not (source / name).is_file():
            raise FileNotFoundError(source / name)
    obj = build / "obj" / project.stem
    shutil.copyfile(atom_license(obj), source / "AtomUI-LICENSE.txt")
    vpk_version = config.find("ItemGroup/PackageReference[@Include='Velopack']").get("Version")
    tools = artifacts / "tools" / vpk_version
    vpk = tools / ("vpk.exe" if rid.startswith("win") else "vpk")
    if not vpk.exists():
        subprocess.run(["dotnet", "tool", "install", "vpk", "--version", vpk_version,
                        "--tool-path", tools], cwd=root, check=True)

    # 每次在空目录生成完整包，避免旧渠道或中断的构建混入新版本。
    with tempfile.TemporaryDirectory(dir=artifacts) as temp:
        output = Path(temp) / "release"
        command = [vpk, "pack", "--packId", "MsgAgentBridge", "--packVersion", version,
                   "--runtime", rid, "--channel", rid, "--packDir", source, "--mainExe", exe,
                   "--outputDir", output]
        if rid.startswith("osx"):
            plist = Path(temp) / "Info.plist"
            plist.write_bytes(plistlib.dumps(info))
            command.extend(["--plist", plist])
        if rid.startswith("win"):
            verify_windows_icon(source / exe)
            command.extend(["--icon", project.parent / "Assets/Bridge.ico"])
        elif rid.startswith("linux"):
            command.extend(["--icon", project.parent / "Assets/Bridge.png"])
        subprocess.run(command, cwd=root, check=True)
        if rid.startswith("win"):
            verify_windows_icon(output / "MsgAgentBridge-win-x64-Setup.exe")
        feed = output / f"releases.{rid}.json"
        release, = json.loads(feed.read_text(encoding="utf-8-sig"))["Assets"]
        package = output / release["FileName"]
        if (release["Version"] != version or release["PackageId"] != "MsgAgentBridge"
                or release["Type"] != "Full"
                or hashlib.sha256(package.read_bytes()).hexdigest() != release["SHA256"].lower()):
            raise ValueError(f"无效更新清单 {feed}")
        destination = artifacts / "aot-releases" / version / rid
        destination.mkdir(parents=True, exist_ok=True)
        for file in output.iterdir():
            if file.is_file():
                shutil.copy2(file, destination)
        print("Verified", destination)


if options.rid:
    if options.windows_only or staging != artifacts:
        parser.error("--rid 不能与旧 ZIP 打包选项组合使用")
    artifacts.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=artifacts) as source:
        pack_release(options.rid, Path(source))
    raise SystemExit

license_file = atom_license()
checksums = []
for rid in rids:
    source = staging / rid
    exe = "MsgAgentBridge.exe" if rid.startswith("win") else "MsgAgentBridge"
    verify_native(source, exe)
    mac = rid.startswith("osx")
    base = "MsgAgentBridge.app/Contents/MacOS/" if mac else "MsgAgentBridge/"
    target = artifacts / ("MsgAgentBridge-" + rid + ".zip")
    if options.windows_only and rid != "win-x64":
        with zipfile.ZipFile(target) as previous:
            assert previous.read(base + exe) == (source / exe).read_bytes()
        checksums.append(hashlib.sha256(target.read_bytes()).hexdigest() + "  " + target.name)
        continue
    with zipfile.ZipFile(target, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=5) as out:
        if mac:
            out.writestr("MsgAgentBridge.app/Contents/Info.plist", plistlib.dumps(info))
        for path in sorted(source.rglob("*")):
            if not path.is_file() or path.suffix in (".pdb", ".dbg") or "MsgAgentBridge.dSYM" in path.parts:
                continue
            entry = zipfile.ZipInfo.from_file(path, base + path.relative_to(source).as_posix())
            entry.create_system = 3
            entry.external_attr = (0o100755 if path.name == exe else 0o100644) << 16
            out.writestr(entry, path.read_bytes(), compress_type=zipfile.ZIP_DEFLATED)
        out.write(license_file, "AtomUI-LICENSE.txt")
    with zipfile.ZipFile(target) as package:
        assert package.testzip() is None
        assert package.read(base + exe) == (source / exe).read_bytes()
        assert package.getinfo(base + exe).external_attr >> 16 & 0o111
        assert package.read(base + "Capture/Native/toolbar.py")
        assert package.read(base + "Capture/Native/toolbar.js")
    checksums.append(hashlib.sha256(target.read_bytes()).hexdigest() + "  " + target.name)
    print("Verified", target.name)
(artifacts / "SHA256SUMS.txt").write_text("\n".join(checksums) + "\n", encoding="ascii")
