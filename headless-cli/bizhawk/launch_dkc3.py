"""Launch the archived native BizHawk test client without Twitch or Lua."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import tempfile
import time
import zipfile

ROOT = Path(__file__).resolve().parents[2]
DEFAULT = Path.home() / ".local/share/jotas-portal/bizhawk-2.9.1"
SOURCE = Path(__file__).with_name("native") / "LaunchTool"
IMAGE = os.environ.get("JOTAS_DKC3_IMAGE", "localhost/jotas-bizhawk:fc45-headless")
CLEAN_SHA256 = "2277a2d8dddb01fe5cb0ae9a0fa225d42b3a11adccaeafa18e3c339b3794a32b"
TOOL = "Dkc3LaunchTool.dll"


def sha(path, algorithm="sha256"):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, algorithm).hexdigest()


def prepare_lua(runtime):
    # The legacy fork initializes its console even when no Lua scripts run.
    # Fedora ships a newer ABI. Use the pinned upstream 5.4 library only in this runtime.
    target = runtime / "dll/liblua5.4.so.0"
    if target.is_file():
        return
    with tempfile.TemporaryDirectory() as d:
        d = Path(d)
        source = d / "lua.tar.gz"
        subprocess.run(["curl", "-fLsS", "--max-time", "30",
                        "https://www.lua.org/ftp/lua-5.4.9.tar.gz", "-o", str(source)], check=True)
        if sha(source) != "2335b6c582a52654f94612bf10d2f4672805d05329aa6568b1d8cd9e5c6fb8e6":
            raise ValueError("Lua runtime source checksum mismatch")
        subprocess.run(["tar", "-xzf", str(source), "-C", str(d)], check=True)
        files = [str(f) for f in sorted((d / "lua-5.4.9/src").glob("*.c"))
                 if f.name not in {"lua.c", "luac.c", "onelua.c"}]
        dest = d / target.name
        subprocess.run(["gcc", "-shared", "-fPIC", "-O2", "-DLUA_USE_LINUX", "-o",
                        str(dest), *files, "-lm", "-ldl"], check=True)
        shutil.copyfile(dest, target)


def prepare(runtime):
    runtime.parent.mkdir(parents=True, exist_ok=True)
    if not (runtime / "EmuHawk.exe").is_file():
        if runtime.exists():
            raise ValueError(f"Incomplete runtime at {runtime}; choose another --runtime path")
        with tempfile.TemporaryDirectory(dir=runtime.parent) as d:
            tmp = Path(d) / "bizhawk"
            tmp.mkdir()
            with zipfile.ZipFile(ROOT / "old/Atrapalhancias.zip") as archive:
                for entry in archive.infolist():
                    name = Path(entry.filename)
                    if name.is_absolute() or ".." in name.parts or stat.S_ISLNK(entry.external_attr >> 16):
                        raise ValueError("Unsafe entry in the BizHawk archive")
                archive.extractall(tmp)
            tmp.rename(runtime)
    prepare_lua(runtime)
    if subprocess.run(["podman", "image", "exists", IMAGE]).returncode != 0:
        subprocess.run(["podman", "build", "-t", IMAGE, "-f", str(SOURCE / "Containerfile"), str(SOURCE)], check=True)
    dotnet = Path.home() / ".local/share/jotas-portal/dotnet/dotnet"
    executable = str(dotnet) if dotnet.is_file() else shutil.which("dotnet")
    if not executable:
        raise ValueError("The .NET SDK is required to build the native launch tool")
    with tempfile.TemporaryDirectory() as d:
        subprocess.run([executable, "build", str(SOURCE / "Dkc3LaunchTool.csproj"),
                        "-c", "Release", "-o", d, f"-p:BizHawkDir={runtime}"], check=True)
        target = runtime / "ExternalTools" / TOOL
        target.parent.mkdir(exist_ok=True)
        shutil.copyfile(Path(d) / TOOL, target)
    print(f"Prepared native BizHawk test runtime: {runtime}")


def launch(o, runtime):
    clean = o.rom.expanduser().resolve(strict=True)
    saved = o.state.expanduser().resolve(strict=True) if o.state else None
    if sha(clean) != CLEAN_SHA256:
        raise ValueError("Expected the clean, unheadered DKC3 USA (En,Fr) ROM; do not use the fatal patch")
    if saved and not zipfile.is_zipfile(saved):
        raise ValueError("Expected a BizHawk .State file, not a RetroArch or libretro state")
    if saved:
        with zipfile.ZipFile(saved) as z:
            if "Core.bin" not in z.namelist():
                raise ValueError("The state does not contain BizHawk core data")
    tool = runtime / "ExternalTools" / TOOL
    if not tool.is_file():
        raise ValueError("Run ./launch-dkc3.sh --prepare before launching")
    display = os.environ.get("DISPLAY")
    xauth = Path(os.environ.get("XAUTHORITY") or Path.home() / ".Xauthority")
    if not o.headless and (not display or not xauth.is_file()):
        raise ValueError("Run from your desktop session with an XWayland display and Xauthority")
    if o.enter_level and o.level is None:
        raise ValueError("--enter-level requires an explicit --level")
    module = o.module.expanduser().resolve()
    if o.effect == "banana-damage" and not module.is_file():
        raise ValueError(f"Native DKC3 module missing: {module}")
    # A fresh profile per launch; trust only this exact, locally compiled tool.
    # Use game-specific config only inside the isolated container.
    with tempfile.TemporaryDirectory(prefix="jotas-dkc3-", dir=runtime) as d:
        profile = Path(d)
        config = {"TrustedExtTools": {
            f"/bizhawk/ExternalTools/{TOOL}": "SHA1:" + sha(tool, "sha1").upper()
        }, "PreferredCores": {"SNES": o.core}}
        if o.headless:
            config.update(ClockThrottle=False, VSyncThrottle=False, SoundThrottle=False)
        (profile / "config.ini").write_text(json.dumps(config), encoding="utf-8")
        result = o.result.expanduser().resolve()
        if not result.parent.is_dir():
            raise ValueError("Result directory does not exist")
        if result.exists():
            raise ValueError(f"Result already exists: {result}")
        cmd = ["podman", "run", "--rm", "--network=none", "--userns=keep-id",
               "--security-opt", "label=disable", "-w", "/bizhawk",
               "-v", f"{runtime}:/bizhawk",
               "-v", f"{clean}:/inputs/game.sfc:ro",
               "-v", f"{result.parent}:/result",
               "-e", "HOME=/tmp", "-e", "LIBGL_ALWAYS_SOFTWARE=1",
               "-e", "BIZHAWK_INT_SYSLIB_PATH=/usr/lib64",
               "-e", "LD_LIBRARY_PATH=/bizhawk/dll:/bizhawk:/usr/lib64",
               "-e", "MONO_CRASH_NOFILE=1", "-e", "MONO_WINFORMS_XIM_STYLE=disabled",
               "-e", f"JOTAS_DKC3_RESULT=/result/{result.name}",
               "-e", f"JOTAS_DKC3_EFFECT={o.effect}",
               "-e", f"JOTAS_DKC3_ENTER={int(o.enter_level)}",
               "-e", f"JOTAS_DKC3_RESET={int(o.from_reset)}"]
        if saved:
            cmd += ["-v", f"{saved}:/inputs/start.State:ro"]
        if not o.headless:
            cmd += ["-v", "/tmp/.X11-unix:/tmp/.X11-unix:ro",
                    "-v", f"{xauth}:/tmp/jotas-xauth:ro",
                    "-e", f"DISPLAY={display}", "-e", "XAUTHORITY=/tmp/jotas-xauth"]
        else:
            cmd += ["--cidfile", str(profile / "container.cid"), "-e", "SDL_AUDIODRIVER=dummy",
                    "-e", "ALSOFT_DRIVERS=null"]
        if os.environ.get("JOTAS_DKC3_TRACE") == "1":
            cmd += ["-e", "MONO_ENV_OPTIONS=--trace=E:all"]
        pulse = Path(os.environ.get("XDG_RUNTIME_DIR", "/nonexistent")) / "pulse/native"
        if not o.headless and pulse.is_socket():
            cmd += ["-v", f"{pulse}:/tmp/jotas-pulse:ro", "-e", "PULSE_SERVER=unix:/tmp/jotas-pulse"]
        if o.level is not None:
            cmd += ["-e", f"JOTAS_DKC3_LEVEL={o.level:x}"]
        if o.effect == "banana-damage":
            cmd += ["-v", f"{module}:/inputs/DonkeyKongCountry3.dll:ro",
                    "-e", "JOTAS_DKC3_MODULE=/inputs/DonkeyKongCountry3.dll"]
        if o.capture:
            capture = o.capture.expanduser().resolve()
            if capture.suffix != ".State" or capture.exists() or not capture.parent.is_dir():
                raise ValueError("Capture must be a new .State file in an existing directory")
            cmd += ["-v", f"{capture.parent}:/capture", "-e", f"JOTAS_DKC3_CAPTURE=/capture/{capture.name}"]
        emulator = ["mono", "./EmuHawk.exe", f"--config=/bizhawk/{profile.name}/config.ini",
                    f"--open-ext-tool-dll={TOOL}"]
        if saved:
            emulator += ["--load-state=/inputs/start.State"]
        emulator += ["/inputs/game.sfc"]
        cmd += [IMAGE]
        if o.headless:
            cmd += ["sh", "-ec", 'Xvfb :93 -screen 0 960x720x24 -nolisten tcp -ac & '
                    'for n in $(seq 1 40); do [ ! -S /tmp/.X11-unix/X93 ] || break; sleep 0.1; done; '
                    'export DISPLAY=:93; exec "$@"', "xvfb"]
        cmd += emulator
        print(f"Starting BizHawk with {saved.name if saved else 'a clean boot'}; status: {result}", flush=True)
        if not o.headless:
            return subprocess.call(cmd)
        process = subprocess.Popen(cmd)
        try:
            until = time.monotonic() + 60
            while process.poll() is None and time.monotonic() < until:
                if result.is_file() and (line := result.read_text().strip()):
                    print(line, flush=True)
                    return 0 if line.startswith("READY ") else 1
                time.sleep(0.25)
            raise ValueError("Offline BizHawk test did not report a ready state")
        finally:
            cid = profile / "container.cid"
            if cid.is_file():
                subprocess.run(["podman", "stop", "--time", "2", cid.read_text().strip()],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            if process.poll() is None:
                process.terminate()
            try:
                process.wait(timeout=4)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--prepare", action="store_true", help="Prepare the isolated runtime and build the external tool")
    p.add_argument("--runtime", type=Path, default=DEFAULT)
    p.add_argument("--rom", type=Path, help="Clean DKC3 USA (En,Fr) ROM")
    start = p.add_mutually_exclusive_group()
    start.add_argument("--state", type=Path, help="BizHawk 2.9.1 .State")
    start.add_argument("--from-reset", action="store_true", help="Capture a new in-level state from a clean boot")
    p.add_argument("--level", type=lambda x: int(x, 0), help="Verify the in-game level ID, e.g. 0x25")
    p.add_argument("--headless", action="store_true", help="Use an isolated virtual display and exit after verification")
    p.add_argument("--enter-level", action="store_true", help="From the archived world-map state, press B until the requested level loads")
    p.add_argument("--capture", type=Path, help="Save a new BizHawk state once the verified level is ready")
    p.add_argument("--effect", choices=("banana-damage", "off"), default="banana-damage")
    p.add_argument("--module", type=Path, default=ROOT / "Atrapalhancias/DonkeyKongCountry3.dll")
    p.add_argument("--result", type=Path, help="Write startup verification to a new file")
    p.add_argument("--core", choices=("BSNESv115+", "Snes9x", "Faust", "BSNES"), default="BSNESv115+")
    o = p.parse_args()
    runtime = o.runtime.expanduser().resolve()
    try:
        if o.prepare:
            prepare(runtime)
            if not o.rom and not o.state and not o.from_reset:
                return 0
        if not o.rom or not (o.state or o.from_reset):
            p.error("--rom and either --state or --from-reset are required")
        if o.from_reset and not (o.enter_level and o.capture and o.level == 0x25):
            p.error("--from-reset requires --enter-level --level 0x25 and --capture")
        if o.result is None:
            o.result = runtime / f"dkc3-launch-{os.getpid()}.result"
        return launch(o, runtime)
    except (OSError, ValueError, subprocess.CalledProcessError) as e:
        p.exit(1, f"DKC3 launch: {e}\n")


if __name__ == "__main__":
    raise SystemExit(main())
