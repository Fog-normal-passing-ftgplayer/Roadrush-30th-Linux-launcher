"""ROADRUSH-LINUX-LAUNCHER —— 核心逻辑（探测 / 配置 / 音乐切换 / 启动）

不依赖 GUI，可单独用：
    python3 core.py --detect        列出探测到的 wine / Proton / 游戏目录
    python3 core.py --status        当前配置
"""
from __future__ import annotations

import json
import os
import shutil
import subprocess
import sys
import time
from dataclasses import dataclass, field, asdict
from pathlib import Path

CONFIG_DIR = Path(os.environ.get("XDG_CONFIG_HOME", Path.home() / ".config")) / "roadrush-launcher"
CONFIG_PATH = CONFIG_DIR / "config.json"

GAME_EXE = "RoadRash95.exe"
DEFAULT_PROTON_PREFIX = Path.home() / ".local/share/road-rash-30th"
MENU_LOCK_SLOT = "HB_TRIP"          # 前端锁定的原版曲（Jukebox 里锁定 HB_Trip）
REPLACEMENT_DIR = "Replacement"   # 用户自备音频目录（"真·原版音乐"模式）
CARS_DIR = "DATA/CARS"             # 车辆资源目录（改名即可禁用，游戏不刷新路上车流）
CARS_DISABLED = "DATA/CARS.disabled"
CLASSIC_TRACKS = ("GRUNGE1", "GRUNGE2", "GRUNGE3", "GRUNGE4", "GRUNGE5")

# v2.0 强化补丁（适配版，见 docs/ENHANCEMENT.md）
ENHANCEMENT_PRESETS = ("off", "hd", "enhanced", "classic", "zh", "full", "custom")
ENHANCEMENT_LABELS = {
    "off": "关闭（保持当前原版/宽屏）",
    "hd": "高清 HD（窗口自适应宽屏）",
    "enhanced": "增强玩法（推荐：HD + 快开 + 跳片头 + 无限氮气 + 防僵直 + 防追尾）",
    "classic": "经典对手名 + HD",
    "zh": "汉化 + HD",
    "full": "全开（汉化 + 经典对手名 + 增强玩法）",
    "custom": "自定义…（打开高级选项面板逐项设置）",
}
HERE = Path(__file__).resolve().parent
RRPATCH_SH = HERE / "tools" / "rrpatch" / "rrpatch.sh"
RRPATCH_RES = HERE / "tools" / "rrpatch" / "resources"

# --- v2.0 完整自定义选项 schema（键名与 C# Options 属性一一对应）---
# kind: bool | int | decimal | choice | str
# choice 的 choices 为 [(显示文本, 值), ...]；nullable=True 表示带勾选开关、未勾选时为 None
def _f(key, label, kind, group, *, choices=None, lo=None, hi=None, step=1,
       suffix="", default=None, nullable=False):
    return dict(key=key, label=label, kind=kind, group=group, choices=choices,
                lo=lo, hi=hi, step=step, suffix=suffix, default=default,
                nullable=nullable)


_MILEAGE_MODES = [("原版", 0), ("不清零", 1), ("倒数", 2)]
_WIDTH_MODES = [("按里程", 0), ("按排名比例", 1)]
_COMBAT_MODES = [("原版战斗动作", 0), ("另类模式 1 · 加强肘击和勾拳", 1),
                 ("另类模式 2 · 额外调整脚踢", 2)]
_REAR_PROTECT = [("关闭", 0), ("追尾保护", 1), ("追尾保护（不减速）", 2),
                 ("全向保护（不减速）", 3)]
_START_POS = [("左", 0), ("中", 1), ("右", 2)]
_RECOVERY_PACING = [("原版（随难度）", 0), ("不额外降速（保留100%）", 1),
                    ("轻度降速（保留75%）", 2), ("中度降速（保留50%）", 3),
                    ("大幅降速（保留25%）", 4)]
_PLAYER_WEAPONS = [("空手", 0), ("棍子", 1), ("铁链", 2)]


def _bike_choices():
    """从内嵌 bike-catalogue.txt 读取 [('破旧摩托-125cc 猎犬 小峰', 4), ...]"""
    out = []
    f = RRPATCH_RES / "bike-catalogue.txt"
    if f.is_file():
        for line in f.read_text(encoding="utf-8").splitlines():
            parts = line.strip().split("\t")
            if len(parts) >= 3:
                out.append((parts[2], int(parts[0])))
    # 按价格/名称排序展示（原文件已按价格升序）
    return out


def _skin_choices():
    out = [("原车外观", 0), ("警用摩托", 15)]
    out += [(f"汽车-赛道款式 {i + 1:02d}", 100 + i) for i in range(15)]
    return out


ENHANCEMENT_GROUPS = (
    "画面与语言", "玩家与载具", "单人赛", "道路与车流",
    "玩家保护", "战斗与对手", "战斗与摔车倍率（玩家 / 对手）",
)

ENHANCEMENT_SCHEMA = [
    # 画面与语言
    _f("Chinese", "简体中文汉化", "bool", "画面与语言", default=False),
    _f("HD", "原生高清与宽屏", "bool", "画面与语言", default=False),
    _f("ClassicOpponentNames", "经典译名（车手和赛道）", "bool", "画面与语言", default=False),
    _f("SkipCutscenes", "跳过过场动画", "bool", "画面与语言", default=False),

    # 玩家与载具
    _f("ForcePlayerName", "指定姓名", "bool", "玩家与载具", default=False),
    _f("PlayerName", "玩家姓名", "str", "玩家与载具", default="刘沛松"),
    _f("ForcePlayerWeapon", "指定武器", "bool", "玩家与载具", default=False),
    _f("PlayerWeaponId", "武器", "choice", "玩家与载具", choices=_PLAYER_WEAPONS, default=1),
    _f("ForcePlayerBike", "指定摩托", "bool", "玩家与载具", default=False),
    _f("PlayerBikeId", "摩托车型", "choice", "玩家与载具", choices=_bike_choices(), default=7),
    _f("PlayerSkinId", "载具皮肤", "choice", "玩家与载具", choices=_skin_choices(), default=0),
    _f("BikeTheft", "抢骑附近摩托", "bool", "玩家与载具", default=False),
    _f("PlayerHealthMultiplier", "血量（倍）", "int", "玩家与载具", lo=1, hi=20, suffix="倍", default=1),
    _f("PlayerDurabilityMultiplier", "车辆耐久（倍）", "int", "玩家与载具", lo=1, hi=20, suffix="倍", default=1),
    _f("UnlimitedNitro", "无限氮气", "bool", "玩家与载具", default=False),

    # 单人赛
    _f("Racers", "参赛人数（含玩家）", "int", "单人赛", lo=4, hi=100000, default=15),
    _f("FrameRate", "帧率上限（FPS）", "int", "单人赛", lo=60, hi=300, suffix="FPS", default=60),
    _f("PlayerStartPosition", "起步位置", "choice", "单人赛", choices=_START_POS, default=1),
    _f("LargeRaceOptimization", "大规模比赛优化", "bool", "单人赛", default=False),
    _f("MileageDisplayMode", "里程显示", "choice", "单人赛", choices=_MILEAGE_MODES, default=0),
    _f("CustomRaceKilometers", "自定义比赛里程", "int", "单人赛", lo=1, hi=100,
       suffix="公里", default=10, nullable=True),

    # 道路与车流（赛道宽度由 EnableRoadWidth 总开关门控，关闭时保持原版宽度）
    _f("EnableRoadWidth", "启用赛道宽度修改", "bool", "道路与车流", default=False),
    _f("RoadWidthLeft", "起始路宽（黄线左侧）", "decimal", "道路与车流", lo=0, hi=400, step=0.5, suffix="倍", default=8.0),
    _f("RoadWidthLeftEnd", "路宽变化（黄线左侧）", "decimal", "道路与车流", lo=0, hi=400, step=0.5, suffix="倍", default=2.0),
    _f("RoadWidthLeftMode", "路宽变化依据（左）", "choice", "道路与车流", choices=_WIDTH_MODES, default=0),
    _f("RoadWidthRight", "起始路宽（黄线右侧）", "decimal", "道路与车流", lo=0.5, hi=400, step=0.5, suffix="倍", default=8.0),
    _f("RoadWidthRightEnd", "路宽变化（黄线右侧）", "decimal", "道路与车流", lo=0.5, hi=400, step=0.5, suffix="倍", default=2.0),
    _f("RoadWidthRightMode", "路宽变化依据（右）", "choice", "道路与车流", choices=_WIDTH_MODES, default=0),
    _f("TrafficSpeedMultiplierLeft", "汽车速度（黄线左侧）", "decimal", "道路与车流", lo=0.5, hi=10, step=0.1, suffix="倍", default=1.0),
    _f("TrafficSpeedMultiplierRight", "汽车速度（黄线右侧）", "decimal", "道路与车流", lo=0.5, hi=10, step=0.1, suffix="倍", default=1.0),
    _f("TrafficMultiplierLeft", "汽车数量（黄线左侧）", "int", "道路与车流", lo=0, hi=100, suffix="倍", default=1),
    _f("TrafficMultiplierRight", "汽车数量（黄线右侧）", "int", "道路与车流", lo=0, hi=100, suffix="倍", default=1),
    _f("PoliceMultiplier", "警车（倍）", "int", "道路与车流", lo=0, hi=1000, suffix="倍", default=1),
    _f("TrafficPursuit", "同向汽车追逐", "bool", "道路与车流", default=False),
    _f("TrafficPloughThrough", "汽车撞人持续行驶", "bool", "道路与车流", default=False),

    # 玩家保护
    _f("RearEndProtectionMode", "碰撞保护", "choice", "玩家保护", choices=_REAR_PROTECT, default=0),
    _f("RecoveryProtection", "捡车保护（仅玩家）", "bool", "玩家保护", default=False),
    _f("NoArrestWhenDown", "免于抓捕（玩家）", "bool", "玩家保护", default=False),
    _f("NoStun", "取消被击中后的硬直", "bool", "玩家保护", default=False),
    _f("WeaponTheftProtection", "武器防抢", "bool", "玩家保护", default=False),

    # 战斗与对手
    _f("Combat", "战斗规则", "choice", "战斗与对手", choices=_COMBAT_MODES, default=0),
    _f("OpponentAggression", "对手攻击倾向", "int", "战斗与对手", lo=0, hi=10, default=1),
    _f("OpponentWandering", "对手偏离路线", "int", "战斗与对手", lo=0, hi=10, default=2),
    _f("RecoveryPacing", "捡车时对手降速", "choice", "战斗与对手", choices=_RECOVERY_PACING, default=0),
    _f("AutoAttack", "自动攻击（仅玩家）", "bool", "战斗与对手", default=False),
    _f("AreaAttack", "范围群攻（仅玩家）", "bool", "战斗与对手", default=False),

    # 战斗与摔车倍率（玩家 / 对手）
    _f("PlayerAttackMultiplier", "攻击力（玩家）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=20, suffix="倍", default=1),
    _f("OpponentAttackMultiplier", "攻击力（对手）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=20, suffix="倍", default=1),
    _f("PlayerWeaponLengthMultiplier", "武器长度（玩家）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=20, suffix="倍", default=1),
    _f("OpponentWeaponLengthMultiplier", "武器长度（对手）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=20, suffix="倍", default=1),
    _f("PlayerWeaponWidthMultiplier", "武器横向范围（玩家）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=50, suffix="倍", default=1),
    _f("OpponentWeaponWidthMultiplier", "武器横向范围（对手）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=50, suffix="倍", default=1),
    _f("PlayerStrikeLaunchMultiplier", "拳头／武器击飞（玩家）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=30, suffix="倍", default=1),
    _f("OpponentStrikeLaunchMultiplier", "拳头／武器击飞（对手）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=30, suffix="倍", default=1),
    _f("PlayerKickLaunchMultiplier", "踢击击飞（玩家）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=30, suffix="倍", default=1),
    _f("OpponentKickLaunchMultiplier", "踢击击飞（对手）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=30, suffix="倍", default=1),
    _f("PlayerFlightHeight", "摔车飞行高度（玩家）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=20, suffix="倍", default=1),
    _f("OpponentFlightHeight", "摔车飞行高度（对手）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=20, suffix="倍", default=1),
    _f("PlayerFlightDistance", "摔车飞行距离（玩家）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=20, suffix="倍", default=1),
    _f("OpponentFlightDistance", "摔车飞行距离（对手）", "int", "战斗与摔车倍率（玩家 / 对手）", lo=1, hi=20, suffix="倍", default=1),
]
ENHANCEMENT_FIELDS = {f["key"]: f for f in ENHANCEMENT_SCHEMA}

PROTON_GLOBS = [
    "~/.local/share/Steam/compatibilitytools.d/*/proton",
    "~/.steam/steam/compatibilitytools.d/*/proton",
    "~/.local/share/Steam/steamapps/common/Proton*/proton",
    "~/.steam/steam/steamapps/common/Proton*/proton",
]


# ---------------------------------------------------------------- 配置 ----
@dataclass
class Config:
    game_dir: str = ""
    runner_type: str = ""          # "proton" | "wine"
    runner_path: str = ""          # proton 可执行文件 / wine 可执行文件
    virtual_desktop: bool = True  # 虚拟桌面（解决 Alt+Tab 才恢复/黑屏）
    hypr_fullscreen: bool = False # Hyprland 大窗口：虚拟桌面跟随当前显示器分辨率，启动后自动全屏
    midi_synth: bool = True       # 起 fluidsynth + ALSA 桥（Game music 用）
    music_mode: str = "classic"   # "classic" | "original"
    cars: bool = True             # 车辆（DATA/CARS 是否启用）
    enhancement: str = "off"      # 强化补丁预设：见 ENHANCEMENT_PRESETS，或 "custom"
    enhancement_options: dict = field(default_factory=dict)  # custom 模式的完整 Options
    reg_done: bool = False

    @classmethod
    def load(cls) -> "Config":
        try:
            raw = json.loads(CONFIG_PATH.read_text())
            known = {f for f in cls.__dataclass_fields__}
            return cls(**{k: v for k, v in raw.items() if k in known})
        except Exception:
            return cls()

    def save(self) -> None:
        CONFIG_DIR.mkdir(parents=True, exist_ok=True)
        CONFIG_PATH.write_text(json.dumps(asdict(self), indent=2, ensure_ascii=False))


# ---------------------------------------------------------------- 探测 ----
@dataclass
class Runner:
    kind: str          # "wine" | "proton"
    path: str
    label: str


def _wine_version(path: str) -> str:
    try:
        out = subprocess.run([path, "--version"], capture_output=True, text=True, timeout=10)
        return (out.stdout or out.stderr).strip()
    except Exception:
        return "unknown"


def detect_wine() -> list[Runner]:
    runners: list[Runner] = []
    seen = set()
    for name in ("wine", "wine64", "wine-stable", "wine-staging", "wine64-stable"):
        p = shutil.which(name)
        if not p or os.path.realpath(p) in seen:
            continue
        seen.add(os.path.realpath(p))
        runners.append(Runner("wine", p, f"系统 Wine — {_wine_version(p)} ({p})"))
    for cand in ("/opt/wine-stable/bin/wine", "/opt/wine-staging/bin/wine", "/opt/proton-ge-custom/proton"):
        if os.path.isfile(cand) and os.access(cand, os.X_OK) and os.path.realpath(cand) not in seen:
            seen.add(os.path.realpath(cand))
            runners.append(Runner("proton" if cand.endswith("proton") else "wine", cand, cand))
    return runners


def detect_proton() -> list[Runner]:
    runners: list[Runner] = []
    seen = set()
    for pattern in PROTON_GLOBS:
        for p in sorted(Path.home().glob(pattern.replace("~/", ""))):
            rp = os.path.realpath(p)
            if rp in seen or not os.access(p, os.X_OK):
                continue
            seen.add(rp)
            ver = p.parent.name
            runners.append(Runner("proton", str(p), f"{ver}  ({p})"))
    # 按名字里的版本号粗略排序，新的靠后
    runners.sort(key=lambda r: r.label)
    return runners


def detect_all_runners() -> list[Runner]:
    return detect_proton() + detect_wine()


def _looks_like_game(d: Path) -> bool:
    try:
        return d.is_dir() and (d / GAME_EXE).is_file()
    except OSError:
        return False


def detect_game_dirs() -> list[Path]:
    """在常见位置浅层搜索 RoadRash95.exe"""
    roots = [Path.home(), Path.home() / "Games", Path.home() / "下载",
             Path.home() / "游戏", Path("/media"), Path("/mnt"), Path("/run/media")]
    found: list[Path] = []
    seen = set()
    for root in roots:
        if not root.exists():
            continue
        try:
            for depth in range(0, 4):
                pattern = "/".join(["*"] * depth) + ("/" if depth else "") + "RoadRash95.exe"
                for exe in root.glob(pattern):
                    d = exe.parent
                    if os.path.realpath(d) not in seen:
                        seen.add(os.path.realpath(d))
                        found.append(d)
                if len(found) > 8:
                    return found
        except OSError:
            continue
    return found


# ------------------------------------------------------------ 音乐切换 ----
# ------------------------------------------------------------ 车辆开关 ----
def get_cars_enabled(game_dir: Path) -> bool:
    return (game_dir / CARS_DIR).is_dir()


def set_cars(game_dir: Path, enabled: bool, log=print) -> bool:
    """有车 / 无车：单纯把 DATA/CARS 目录改名（不改任何游戏文件内容）"""
    on = game_dir / CARS_DIR
    off = game_dir / CARS_DISABLED
    try:
        if enabled:
            if on.is_dir():
                return True
            if off.is_dir():
                off.rename(on)
                log(">> 车辆已启用（DATA/CARS.disabled → DATA/CARS）")
                return True
            log(f"!! 既没有 {CARS_DIR} 也没有 {CARS_DISABLED}")
            return False
        if off.is_dir():
            return True
        if on.is_dir():
            on.rename(off)
            log(">> 车辆已禁用（DATA/CARS → DATA/CARS.disabled）")
            return True
        log(f"!! 找不到 {CARS_DIR}")
        return False
    except OSError as e:                          # noqa: BLE001
        log(f"!! 改名失败: {e}")
        return False


# -------------------------------------------------------- 经典曲源文件 ----
def classic_src_dir() -> Path:
    """经典曲 FLAC 的来源目录（SRC 环境变量可覆盖）"""
    env = os.environ.get("SRC")
    return Path(env) if env else (Path.home() / "Music/roadrush-classic")


def replacement_audio_files(game_dir: Path) -> list[Path]:
    """<游戏目录>/Replacement 下的音频文件（不递归）"""
    d = game_dir / REPLACEMENT_DIR
    if not d.is_dir():
        return []
    exts = {".mp3", ".flac", ".ogg", ".wav", ".m4a", ".aac", ".wma", ".opus"}
    return sorted(p for p in d.iterdir() if p.is_file() and p.suffix.lower() in exts)


def replacement_preview(game_dir: Path) -> list[tuple[str, str]]:
    """返回 [(槽位, 文件名)]，由 replacement_install.py --list 解析而来"""
    script = _tool_script("replacement_install.py")
    if not script:
        return []
    try:
        p = subprocess.run([sys.executable, str(script), "--game", str(game_dir), "--list"],
                           capture_output=True, text=True, timeout=60)
        out = []
        for line in (p.stdout or "").splitlines():
            line = line.strip()
            if "←" in line:
                left, right = line.split("←", 1)
                out.append((left.strip().replace(".RRA", ""), right.strip()))
        return out
    except Exception:                             # noqa: BLE001
        return []


def classic_sources_missing(src_dir: Path | None = None) -> list[str]:
    d = src_dir or classic_src_dir()
    return [t for t in CLASSIC_TRACKS if not (d / f"{t}.flac").is_file()]


def music_mode_script(game_dir: Path) -> Path:
    """游戏目录里优先；也支持系统安装位置 / 源码树里的 tools/"""
    here = Path(__file__).resolve().parent
    # 优先用随程序发布的版本（游戏目录里可能是旧拷贝）
    for cand in (here / "music-mode.sh",
                 here / "tools" / "music-mode.sh",
                 Path("/usr/share/roadrush-launcher/tools/music-mode.sh"),
                 game_dir / "music-mode.sh"):
        if cand.is_file():
            return cand
    return game_dir / "music-mode.sh"


def _tool_script(name: str) -> Path | None:
    here = Path(__file__).resolve().parent
    for cand in (here / name, here / "tools" / name,
                 Path("/usr/share/roadrush-launcher/tools") / name):
        if cand.is_file():
            return cand
    return None


def generate_classic_music(game_dir: Path, log=print, out_dir: Path | None = None) -> bool:
    """从用户自己的游戏文件一键生成经典 MIDI 曲并装入游戏（约 30 秒）"""
    script = _tool_script("make-classic-music.sh")
    if not script:
        log("!! 找不到 make-classic-music.sh")
        return False
    out = out_dir or (Path.home() / "Music/roadrush-classic")
    cmd = ["bash", str(script), "--game", str(game_dir), "--out", str(out), "--install"]
    log(">> 开始生成经典曲（解码 MIDS → 渲染 → 装入游戏）…")
    try:
        env = dict(os.environ, GAME_DIR=str(game_dir), SRC=str(out))
        p = subprocess.run(cmd, capture_output=True, text=True, timeout=900, env=env)
        for line in (p.stdout or "").splitlines():
            log("  " + line)
        if p.returncode != 0:
            for line in (p.stderr or "").splitlines()[-8:]:
                log("  ! " + line)
            log(f"!! 生成失败（退出码 {p.returncode}）")
            return False
        log(">> 生成并装入完成")
        return True
    except Exception as e:                       # noqa: BLE001
        log(f"!! 生成失败: {e}")
        return False


def get_music_status(game_dir: Path) -> dict:
    """返回 {'classic': n, 'original': n, 'menu': slot}"""
    music = game_dir / "AUDIO/MUSIC"
    backup = game_dir / "AUDIO/MUSIC._orig"
    classic = original = 0
    if music.is_dir() and backup.is_dir():
        for f in music.glob("*.RRA"):
            o = backup / f.name
            try:
                if o.is_file() and abs(f.stat().st_size - o.stat().st_size) < 1024:
                    original += 1
                else:
                    classic += 1
            except OSError:
                pass
    return {"classic": classic, "original": original}


def apply_music_mode(game_dir: Path, mode: str, log=print) -> bool:
    if mode == "replacement":
        files = replacement_audio_files(game_dir)
        if not files:
            log(f"!! {game_dir / REPLACEMENT_DIR} 里还没有音频文件")
            log("   把 mp3/flac/ogg/wav 放进去再来（命名规则见该目录下的 README.txt）")
            return False
    if mode == "classic":
        missing = classic_sources_missing()
        if missing:
            log(f"!! 缺少经典曲源文件（{classic_src_dir()}）：{', '.join(missing)}")
            log("   → 先点「生成经典曲（从游戏文件，约 30 秒）」，或设置 SRC 指向已有目录")
            return False
    script = music_mode_script(game_dir)
    if not script.is_file():
        log(f"!! 找不到 {script}")
        return False
    script.chmod(0o755)
    try:
        env = dict(os.environ, GAME_DIR=str(game_dir), SRC=str(classic_src_dir()))
        p = subprocess.run([str(script), mode], cwd=str(game_dir), env=env, capture_output=True,
                           text=True, timeout=300)
        for line in (p.stdout or "").splitlines():
            log("  " + line)
        if p.returncode != 0:
            log(f"!! music-mode.sh 退出码 {p.returncode}")
            return False
        return True
    except Exception as e:                       # noqa: BLE001
        log(f"!! 切换失败: {e}")
        return False


# -------------------------------------------------------- 强化补丁（v2.0） ----
def enhancement_available() -> bool:
    """适配版补丁引擎是否可用（需要 dotnet 运行时）"""
    return RRPATCH_SH.is_file() and shutil.which("dotnet") is not None


def _rrpatch(*args: str, timeout: int = 180) -> tuple[int, str]:
    if not enhancement_available():
        return 127, "!! 找不到 tools/rrpatch/rrpatch.sh 或 dotnet 运行时"
    try:
        p = subprocess.run([str(RRPATCH_SH), *args], capture_output=True,
                           text=True, timeout=timeout)
        return p.returncode, (p.stdout or "") + (p.stderr or "")
    except Exception as e:                                # noqa: BLE001
        return 1, str(e)


def enhancement_status(game_dir: Path) -> dict:
    """返回当前生效的强化补丁选项（失败返回 {}）"""
    rc, out = _rrpatch(str(game_dir), "status")
    if rc != 0:
        return {}
    try:
        text = out[out.index("{"):]
        return json.loads(text)
    except Exception:                                     # noqa: BLE001
        return {}


def enhancement_enabled(game_dir: Path) -> bool:
    """是否已应用任意强化项"""
    st = enhancement_status(game_dir)
    if not st:
        return False
    for key, f in ENHANCEMENT_FIELDS.items():
        if key not in st:
            continue
        v, d = st[key], f["default"]
        if f["kind"] == "bool":
            if v and not d:
                return True
        elif f["kind"] == "choice":
            if v != (d if not f["nullable"] else None) and v is not None:
                # 路宽/里程显示等"默认 0"但其它自定义字段也算启用
                return True
        elif f["kind"] in ("int", "decimal"):
            if v is not None and v != d:
                # 未打补丁时 Racers=0 / FrameRate=0 / RoadWidth*=1 视为"非启用"
                if key in ("Racers", "FrameRate") and v == 0:
                    continue
                if key.startswith("RoadWidth") and v == 1:
                    continue
                return True
        elif f["kind"] == "str" and v and v != d:
            return True
    return False


# C# new Options() 的精确基线（对应 status 输出的可写字段默认值）
# EnableRoadWidth 是启动器侧门控开关，不是 C# Options 字段，不进基线
BASE_OPTIONS = {f["key"]: f["default"] for f in ENHANCEMENT_SCHEMA
                if f["key"] not in ("CustomRaceKilometers", "PlayerStartPosition", "EnableRoadWidth")}
BASE_OPTIONS.update({
    "CustomRaceKilometers": None,
    "PlayerStartPosition": None,
    "QuickStart": False,
    "Racers": 0,
    "FrameRate": 0,
    "RoadWidth": 1,
    "RoadWidthMode": 0,
    "RoadWidthEnd": 1,
    "RoadWidthLeft": 1,
    "RoadWidthRight": 1,
    "RoadWidthLeftEnd": 1,
    "RoadWidthRightEnd": 1,
    "RoadWidthLeftMode": 0,
    "RoadWidthRightMode": 0,
    "TrafficMultiplier": 1,
    "TrafficSpeedMultiplier": 1,
    "TrafficMultiplierLeft": 1,
    "TrafficMultiplierRight": 1,
    "TrafficSpeedMultiplierLeft": 1,
    "TrafficSpeedMultiplierRight": 1,
    "WeaponLengthMultiplier": 1,
})

_PRESET_OVERRIDES = {
    "hd": {"HD": True},
    "enhanced": {"HD": True, "QuickStart": True, "SkipCutscenes": True,
                 "UnlimitedNitro": True, "NoStun": True, "RearEndProtectionMode": 1},
    "classic": {"HD": True, "ClassicOpponentNames": True},
    "zh": {"HD": True, "Chinese": True},
    "full": {"HD": True, "Chinese": True, "ClassicOpponentNames": True,
             "QuickStart": True, "SkipCutscenes": True, "UnlimitedNitro": True,
             "NoStun": True, "RearEndProtectionMode": 1},
}


def preset_to_options(preset: str) -> dict:
    """把预设名展开成完整 Options 字典（基于 C# 默认值）"""
    o = dict(BASE_OPTIONS)
    o.update(_PRESET_OVERRIDES.get(preset, {}))
    return o


def gui_defaults() -> dict:
    """高级面板首次打开的显示值（与 v2.0 官方 GUI 一致）"""
    return {f["key"]: f["default"] for f in ENHANCEMENT_SCHEMA}


def status_to_gui(st: dict) -> dict:
    """把 status 的 Options 回填成高级面板可编辑值（复刻官方 GUI 的载入逻辑）"""
    g = gui_defaults()
    if not st:
        return g
    for key in g:
        if key in st and st[key] is not None:
            g[key] = st[key]
    g["Racers"] = 15 if not st.get("Racers") else st["Racers"]
    g["FrameRate"] = 60 if not st.get("FrameRate") else st["FrameRate"]
    if st.get("PlayerStartPosition") is None:
        g["PlayerStartPosition"] = 1
    if not st.get("HasLeftWidthEnd"):
        g["RoadWidthLeft"], g["RoadWidthLeftEnd"] = 8.0, 2.0
    if not st.get("HasRightWidthEnd"):
        g["RoadWidthRight"], g["RoadWidthRightEnd"] = 8.0, 2.0
    # 赛道宽度开关状态由 status 里路宽是否非基线推断（开关本身不存入 exe）
    rw_keys = ("RoadWidthLeft", "RoadWidthRight", "RoadWidthLeftEnd", "RoadWidthRightEnd")
    g["EnableRoadWidth"] = any(st.get(k) not in (None, 1, 1.0) for k in rw_keys)
    g["CustomRaceKilometers"] = st.get("CustomRaceKilometers")  # None=未勾选，数值框仍显示默认 10
    return g


def gui_to_options(g: dict) -> dict:
    """把高级面板的值转成要提交给 rrpatch 的完整 Options 字典"""
    o = dict(BASE_OPTIONS)
    for key in ENHANCEMENT_FIELDS:
        if key in g:
            o[key] = g[key]
    o.pop("EnableRoadWidth", None)  # 启动器侧门控，不是 C# Options 字段
    o["CustomRaceKilometers"] = g.get("CustomRaceKilometers")  # None 表示未勾选
    o["QuickStart"] = True  # 与官方 GUI「应用选项」一致
    # 赛道宽度仅在开关打开时生效；关闭时强制回基线（1 倍 / 模式 0），引擎不改路宽
    if g.get("EnableRoadWidth", False):
        o["RoadWidthLeft"] = g.get("RoadWidthLeft", 8.0)
        o["RoadWidthRight"] = g.get("RoadWidthRight", 8.0)
        o["RoadWidthLeftEnd"] = g.get("RoadWidthLeftEnd", 2.0)
        o["RoadWidthRightEnd"] = g.get("RoadWidthRightEnd", 2.0)
        o["RoadWidthLeftMode"] = g.get("RoadWidthLeftMode", 0)
        o["RoadWidthRightMode"] = g.get("RoadWidthRightMode", 0)
    else:
        o["RoadWidthLeft"] = 1
        o["RoadWidthRight"] = 1
        o["RoadWidthLeftEnd"] = 1
        o["RoadWidthRightEnd"] = 1
        o["RoadWidthLeftMode"] = 0
        o["RoadWidthRightMode"] = 0
    o["TrafficMultiplierLeft"] = g.get("TrafficMultiplierLeft", 1)
    o["TrafficMultiplierRight"] = g.get("TrafficMultiplierRight", 1)
    o["TrafficSpeedMultiplierLeft"] = g.get("TrafficSpeedMultiplierLeft", 1.0)
    o["TrafficSpeedMultiplierRight"] = g.get("TrafficSpeedMultiplierRight", 1.0)
    return o


def apply_enhancement_options(game_dir: Path, options: dict, log=print) -> bool:
    """应用一份完整 Options 字典（走 --options，支持所有自定义项）"""
    import tempfile
    if not enhancement_available():
        log("!! 强化补丁引擎不可用（需要 .NET / dotnet 运行时）")
        return False
    tf = None
    try:
        with tempfile.NamedTemporaryFile("w", suffix=".json", delete=False,
                                         encoding="utf-8") as fp:
            json.dump(options, fp, ensure_ascii=False)
            tf = fp.name
        rc, out = _rrpatch(str(game_dir), "apply", "--options", tf)
        for line in out.splitlines():
            log("  " + line)
        if rc != 0:
            log(f"!! 强化补丁失败（退出码 {rc}）")
            return False
        log(">> 强化补丁已生效")
        return True
    finally:
        if tf:
            try:
                os.unlink(tf)
            except OSError:
                pass


def apply_enhancement(game_dir: Path, preset: str, log=print) -> bool:
    """应用/还原 v2.0 强化补丁预设。preset='off' 表示还原到基线。"""
    if preset not in ENHANCEMENT_PRESETS:
        log(f"!! 未知强化补丁预设: {preset}")
        return False
    if not enhancement_available():
        log("!! 强化补丁引擎不可用（需要 .NET / dotnet 运行时）")
        return False
    if preset == "off":
        if not enhancement_enabled(game_dir):
            log(">> 强化补丁：当前已是未强化状态")
            return True
        log(">> 强化补丁：还原到基线 …")
        rc, out = _rrpatch(str(game_dir), "restore")
        for line in out.splitlines():
            log("  " + line)
        if rc != 0:
            log(f"!! 强化补丁还原失败（退出码 {rc}）")
            return False
        log(">> 强化补丁已还原")
        return True
    if preset == "custom":
        log("!! 自定义模式请调用 apply_enhancement_options()")
        return False
    log(">> 强化补丁：" + ENHANCEMENT_LABELS[preset] + " …")
    return apply_enhancement_options(game_dir, preset_to_options(preset), log)


# -------------------------------------------------------------- 启动 ----
def _reg_add(prefix: Path, wine_bin: str | None, key: str, name: str, value: str) -> None:
    """补安装检测用的注册表键（32 位视图 Wow6432Node）"""
    env = dict(os.environ, WINEPREFIX=str(prefix))
    if wine_bin and Path(wine_bin).is_file():
        cmd = [wine_bin, "reg", "add", key, "/v", name, "/t", "REG_SZ", "/d", value, "/f"]
        subprocess.run(cmd, env=env, capture_output=True, timeout=60)
    elif shutil.which("wine"):
        cmd = ["wine", "reg", "add", key, "/v", name, "/t", "REG_SZ", "/d", value, "/f"]
        subprocess.run(cmd, env=env, capture_output=True, timeout=60)


def ensure_registry(cfg: Config, log=print) -> None:
    game_dir = Path(cfg.game_dir)
    winpath = "Z:" + str(game_dir).replace("/", "\\") + "\\"
    key = r"HKLM\Software\Wow6432Node\Electronic Arts\RoadRash 95"
    if cfg.runner_type == "proton":
        pfx = Path(os.environ.get("STEAM_COMPAT_DATA_PATH", DEFAULT_PROTON_PREFIX)) / "pfx"
        wine_bin = str(Path(cfg.runner_path).parent / "files/bin/wine")
    else:
        pfx = Path.home() / ".wine"
        wine_bin = cfg.runner_path
    if not pfx.is_dir():
        log(">> 前缀还不存在，首次启动时会自动创建并写注册表")
        return
    _reg_add(pfx, wine_bin, key, "path", winpath)
    _reg_add(pfx, wine_bin, key, "language", "English")
    log(">> 注册表检查完成")


def _merge_dll_overrides(env: dict, entries: list[str]) -> None:
    """把若干 DLL override 合并进 WINEDLLOVERRIDES：同名以 entries 为准，去重，保留其余用户项。"""
    parts = [p for p in env.get("WINEDLLOVERRIDES", "").split(";") if p]
    names = {e.split("=", 1)[0].lower() for e in entries}
    kept = [p for p in parts if p.split("=", 1)[0].lower() not in names]
    env["WINEDLLOVERRIDES"] = ";".join([e.lower() for e in entries] + kept)


# ---------------------------------------------------- Hyprland 大窗口全屏 ----
def _hyprctl(*args: str, timeout: float = 3.0) -> str:
    """调用 hyprctl，成功时返回 stdout，否则返回空串。"""
    if not shutil.which("hyprctl"):
        return ""
    try:
        r = subprocess.run(["hyprctl", *args], capture_output=True, text=True, timeout=timeout)
        return r.stdout if r.returncode == 0 else ""
    except Exception:                            # noqa: BLE001
        return ""


def hyprland_available() -> bool:
    """当前会话是否在 Hyprland 下且 hyprctl 可用。"""
    if not shutil.which("hyprctl"):
        return False
    return bool(os.environ.get("HYPRLAND_INSTANCE_SIGNATURE")) or bool(_hyprctl("monitors", "-j"))


def hypr_monitor_size() -> str | None:
    """当前聚焦显示器的逻辑分辨率（“宽x高”，如 1920x1080）；拿不到返回 None。"""
    try:
        mons = json.loads(_hyprctl("monitors", "-j") or "[]")
    except Exception:                            # noqa: BLE001
        return None
    if not isinstance(mons, list) or not mons:
        return None
    mon = next((m for m in mons if m.get("focused")), mons[0])
    try:
        scale = float(mon.get("scale") or 1) or 1.0
        w = int(round(float(mon["width"]) / scale))
        h = int(round(float(mon["height"]) / scale))
        return f"{w}x{h}" if w > 0 and h > 0 else None
    except Exception:                            # noqa: BLE001
        return None


def hypr_clients() -> list[dict]:
    try:
        data = json.loads(_hyprctl("clients", "-j") or "[]")
        return data if isinstance(data, list) else []
    except Exception:                            # noqa: BLE001
        return []


def _is_vd_window(c: dict) -> bool:
    """是否是 Wine 虚拟桌面窗口（class 随 runner 可能是 steam_proton / explorer.exe / wine）。"""
    cls = (c.get("class") or "").lower()
    title = (c.get("title") or "").lower()
    if cls in ("steam_proton", "explorer.exe", "wine", "wine64"):
        return True
    return any(k in title for k in ("roadrash", "road rush", "wine 桌面", "wine desktop"))


def _hypr_set_fullscreen(addr: str) -> bool:
    """把指定窗口设为全屏，并确认 Hyprland 里 fullscreen 状态确实变成非 0。"""
    lua = ("hl.dispatch(hl.dsp.window.fullscreen({ mode = 'fullscreen', "
           f"window = 'address:{addr}' }}))")
    attempts = [
        ["eval", lua],                                        # Hyprland 0.5x（Lua 配置）
        ["dispatch", "fullscreenstate", "2", "2", "address:" + addr],   # 旧版回退
        ["dispatch", "fullscreenstate", "2", "2,address:" + addr],
    ]
    for args in attempts:
        _hyprctl(*args)
        for _ in range(4):
            time.sleep(0.15)
            cur = next((c for c in hypr_clients() if c.get("address") == addr), None)
            if cur is None:
                return False
            if (cur.get("fullscreen") or 0) > 0:
                return True
    return False


def hypr_watch_fullscreen(before: set[str], timeout: float = 45.0) -> bool:
    """等 Wine 虚拟桌面窗口出现，然后把它设为全屏（由后台子进程调用）。"""
    deadline = time.time() + timeout
    while time.time() < deadline:
        for c in hypr_clients():
            addr = c.get("address") or ""
            if not addr or addr in before or not _is_vd_window(c):
                continue
            return _hypr_set_fullscreen(addr)
        time.sleep(0.25)
    return False


def start_hypr_fullscreen_watch(before: set[str], log=print) -> None:
    """起一个脱离会话的后台进程，避免 GUI 退出 / 主进程结束影响全屏操作。"""
    try:
        subprocess.Popen(
            [sys.executable, str(Path(__file__).resolve()), "--hypr-watch-fullscreen",
             ",".join(sorted(before))],
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, stdin=subprocess.DEVNULL,
            start_new_session=True)
    except Exception as e:                       # noqa: BLE001
        log(f"!! Hyprland 自动全屏未启动: {e}")


def launch(cfg: Config, log=print) -> subprocess.Popen | None:
    game_dir = Path(cfg.game_dir)
    if not _looks_like_game(game_dir):
        log(f"!! {game_dir} 里没有 {GAME_EXE}")
        return None

    # 启动前把强化补丁同步到用户选中的预设/自定义（"off" 则还原，不改动未打补丁的安装）
    if cfg.enhancement == "custom":
        opts = cfg.enhancement_options or gui_to_options(status_to_gui(enhancement_status(game_dir)))
        apply_enhancement_options(game_dir, opts, log)
    elif cfg.enhancement in ENHANCEMENT_PRESETS:
        apply_enhancement(game_dir, cfg.enhancement, log)

    env = dict(os.environ)
    # dxva2=d 规避片头视频崩溃；游戏目录存在真宽屏 ddraw.dll 代理时必须 ddraw=n,b，
    # 否则 Wine/GE-Proton 会用内置 ddraw.dll，代理不加载 -> 菜单不居中（GE-Proton 尤其明显）。
    overrides = ["dxva2=d"]
    if (game_dir / "ddraw.dll").is_file():
        overrides.append("ddraw=n,b")
        log(">> 检测到真宽屏 ddraw.dll 代理，已启用 ddraw=n,b（GE-Proton/Wine 菜单居中）")
    _merge_dll_overrides(env, overrides)
    # 去掉输入法尾巴，避免全屏 DD 游戏丢焦点
    for k in ("XMODIFIERS", "XIM", "XIM_PROGRAM", "XIM_ARGS"):
        env.pop(k, None)
    env.update(GTK_IM_MODULE="none", QT_IM_MODULE="none", SDL_IM_MODULE="none")

    ensure_registry(cfg, log)

    # Hyprland 大窗口全屏：虚拟桌面尺寸跟随当前显示器，启动后自动把虚拟桌面窗口设为全屏
    use_vd = cfg.virtual_desktop or cfg.hypr_fullscreen
    vd_res = "1920x1080"
    hypr_before: set[str] = set()
    if cfg.hypr_fullscreen:
        vd_res = hypr_monitor_size() or vd_res
        hypr_before = {c.get("address", "") for c in hypr_clients() if c.get("address")}
        log(f">> Hyprland 大窗口全屏：虚拟桌面 {vd_res}，窗口出现后自动全屏")

    if cfg.runner_type == "proton":
        proton = cfg.runner_path
        env["STEAM_COMPAT_DATA_PATH"] = str(Path(os.environ.get("STEAM_COMPAT_DATA_PATH", DEFAULT_PROTON_PREFIX)))
        env["STEAM_COMPAT_CLIENT_INSTALL_PATH"] = str(Path.home() / ".steam/steam")
        Path(env["STEAM_COMPAT_DATA_PATH"]).mkdir(parents=True, exist_ok=True)
        if cfg.midi_synth:
            start_midi_synth(log)
        if use_vd:
            win_exe = "Z:" + str(game_dir).replace("/", "\\") + "\\" + GAME_EXE
            cmd = [proton, "run", "explorer", f"/desktop=RoadRash,{vd_res}", win_exe]
        else:
            cmd = [proton, "run", GAME_EXE]
    else:
        wine = cfg.runner_path or "wine"
        env.setdefault("WINEPREFIX", str(Path.home() / ".wine"))
        if use_vd:
            cmd = [wine, "explorer", f"/desktop=RoadRash,{vd_res}", GAME_EXE]
        else:
            cmd = [wine, GAME_EXE]

    log(">> " + " ".join(cmd))
    try:
        proc = subprocess.Popen(cmd, cwd=str(game_dir), env=env,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                text=True, bufsize=1, start_new_session=True)
    except Exception as e:                       # noqa: BLE001
        log(f"!! 启动失败: {e}")
        return None
    if cfg.hypr_fullscreen:
        start_hypr_fullscreen_watch(hypr_before, log)
    return proc


def start_midi_synth(log=print) -> None:
    bridge = Path.home() / ".local/share/road-rash-30th/bin/seq-connect"
    sf = "/usr/share/soundfonts/FluidR3_GM.sf2"
    if not shutil.which("fluidsynth") or not Path(sf).is_file():
        log(">> [MIDI] 缺 fluidsynth 或音色库，跳过")
        return
    try:
        if not subprocess.run(["pgrep", "-x", "fluidsynth"], capture_output=True).returncode == 0:
            subprocess.Popen(
                ["bash", "-c", f"tail -f /dev/null | exec fluidsynth -a pulseaudio -m alsa_seq -g 1.0 '{sf}'"],
                stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)
            log(">> [MIDI] fluidsynth 已启动")
        if bridge.is_file() and subprocess.run(["pgrep", "-x", "seq-connect"], capture_output=True).returncode != 0:
            subprocess.Popen([str(bridge)], stdout=subprocess.DEVNULL,
                             stderr=subprocess.DEVNULL, start_new_session=True)
            log(">> [MIDI] ALSA 桥已启动")
    except Exception as e:                       # noqa: BLE001
        log(f">> [MIDI] 启动失败: {e}")


def stop_game() -> None:
    subprocess.run(["pkill", "-x", "RoadRash95.exe"], capture_output=True)


# -------------------------------------------------------------- CLI ----
def _cli() -> int:
    if "--hypr-size" in sys.argv:
        size = hypr_monitor_size()
        if size:
            print(size)
            return 0
        return 1
    if "--hypr-clients" in sys.argv:
        print(",".join(c.get("address", "") for c in hypr_clients() if c.get("address")))
        return 0
    if "--hypr-watch-fullscreen" in sys.argv:
        i = sys.argv.index("--hypr-watch-fullscreen")
        raw = sys.argv[i + 1] if i + 1 < len(sys.argv) else ""
        skip = {x for x in raw.split(",") if x}
        return 0 if hypr_watch_fullscreen(skip) else 1
    if "--detect" in sys.argv:
        print("== Proton ==")
        for r in detect_proton():
            print("  ", r.label)
        print("== Wine ==")
        for r in detect_wine():
            print("  ", r.label)
        print("== 游戏目录 ==")
        for d in detect_game_dirs():
            print("  ", d)
        return 0
    if "--status" in sys.argv:
        cfg = Config.load()
        print(json.dumps(asdict(cfg), indent=2, ensure_ascii=False))
        if cfg.game_dir:
            print("音乐:", get_music_status(Path(cfg.game_dir)))
        return 0
    print(__doc__)
    return 1


if __name__ == "__main__":
    sys.exit(_cli())
