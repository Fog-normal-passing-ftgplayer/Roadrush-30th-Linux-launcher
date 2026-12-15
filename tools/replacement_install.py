#!/usr/bin/env python3
"""把 <游戏目录>/Replacement/ 里的音频装成游戏的音乐槽位（"真·原版音乐"模式）

用法:
    replacement-install.py --game /path/to/game [--list] [--restore]
    BITS=16 replacement-install.py --game /path/to/game      # 试 16bit

命名规则（任选其一）:
  1) 文件名直接等于槽位名:      SG_KICKS.mp3 / T_AUTO.flac
  2) Replacement/map.txt 手动映射:  我的音乐.mp3 = SG_KICKS
  3) 关卡关键词自动映射:       城市街道→MM_DINO  城镇街道→P_PANSY
                               内华达→SG_RUSTY  山丘→P_BRIDGE  沿海→P_JESSIE
  4) 其余槽位（HB_TRIP 菜单锁定曲除外）用上面的曲目循环填满
"""
from __future__ import annotations
import argparse
import os
import shutil
import subprocess
import sys
from pathlib import Path

SLOTS = ["HB_PASS", "MM_DINO", "P_BRIDGE", "P_JESSIE", "P_PANSY", "SD_DUEL",
         "SD_TRAIN", "SG_KICKS", "SG_OUTSH", "SG_RUSTY", "SG_SUPER", "T_AUTO", "T_TEETH"]
AUDIO_EXT = {".mp3", ".flac", ".ogg", ".wav", ".m4a", ".aac", ".wma", ".opus"}
MENU_SLOT = "HB_TRIP"          # 前端锁定曲，默认不动

KEYWORDS = [
    (("城市街道", "city street", "citystreets"), "MM_DINO"),
    (("城镇街道", "城镇", "town"), "P_PANSY"),
    (("内华达", "sierra", "nevada"), "SG_RUSTY"),
    (("山丘", "hill"), "P_BRIDGE"),
    (("沿海", "coast", "beach"), "P_JESSIE"),
]

README = """Replacement/ 说明
================
把你想用的音频（mp3 / flac / ogg / wav / m4a …）直接丢进这个文件夹，
然后启动器里点「应用：真·原版音乐」即可（会自动备份原版到 AUDIO/MUSIC._orig）。

文件名怎么起（任选其一）：
  1) 直接写成槽位名：SG_KICKS.mp3、T_AUTO.flac（大小写不敏感）
  2) 用 map.txt 手动指定：每行  "文件名 = 槽位名"，例如
         我的BGM.mp3 = SG_KICKS
  3) 用关卡名：文件名里包含 城市街道/城镇街道/内华达/山丘/沿海 会自动对应到槽位
  4) 其余槽位（HB_TRIP 菜单锁定曲除外）会用已映射的曲目循环填满

可用槽位（比赛内是随机播放，改几个都行）：
  HB_PASS  MM_DINO  P_BRIDGE  P_JESSIE  P_PANSY  SD_DUEL  SD_TRAIN
  SG_KICKS  SG_OUTSH  SG_RUSTY  SG_SUPER  T_AUTO  T_TEETH
（HB_TRIP 是前端锁定曲，默认不替换；想换的话在 map.txt 里显式写 HB_TRIP）

格式会被自动转成游戏要求的 8-bit / 22050Hz / 立体声 PCM；BITS=16 可试 16bit。
"""


def load_map(d: Path) -> dict[str, str]:
    m: dict[str, str] = {}
    f = d / "map.txt"
    if not f.is_file():
        return m
    for line in f.read_text(errors="ignore").splitlines():
        line = line.strip()
        if not line or line.startswith("#"):
            continue
        for sep in ("=", "->", "→"):
            if sep in line:
                src, slot = line.split(sep, 1)
                m[src.strip()] = slot.strip().upper().replace(".RRA", "")
                break
    return m


def resolve(d: Path) -> list[tuple[Path, str]]:
    files = [p for p in sorted(d.iterdir()) if p.is_file() and p.suffix.lower() in AUDIO_EXT
             and p.name.lower() != "map.txt"]
    manual = load_map(d)
    used: set[str] = set()
    out: list[tuple[Path, str]] = []

    for p in files:                                  # 1) map.txt
        slot = manual.get(p.name)
        if slot and slot not in used:
            out.append((p, slot)); used.add(slot)

    for p in files:                                  # 2) 文件名就是槽位名
        if any(p == q for q, _ in out):
            continue
        stem = p.stem.upper()
        for s in SLOTS + [MENU_SLOT]:
            if stem == s and s not in used:
                out.append((p, s)); used.add(s); break

    for p in files:                                  # 3) 关卡关键词
        if any(p == q for q, _ in out):
            continue
        low = p.stem.lower()
        for keys, slot in KEYWORDS:
            if slot in used:
                continue
            if any(k in low for k in keys):
                out.append((p, slot)); used.add(slot); break

    # 4) 其余槽位（HB_TRIP 除外）用已映射的曲目循环填满，
    #    这样"除了主界面音乐全换" —— 比赛内随机播放不会漏回原版/经典曲
    pool = [p for p, _ in out] or files
    if pool:
        free = [s for s in SLOTS if s not in used]  # 不含 HB_TRIP
        for i, slot in enumerate(free):
            out.append((pool[i % len(pool)], slot)); used.add(slot)
    return out


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--game", required=True)
    ap.add_argument("--list", action="store_true", help="只显示映射，不写入")
    ap.add_argument("--restore", action="store_true", help="从备份还原全部槽位")
    a = ap.parse_args()

    game = Path(a.game)
    music = game / "AUDIO/MUSIC"
    backup = game / "AUDIO/MUSIC._orig"
    repl = game / "Replacement"
    if not (game / "RoadRash95.exe").is_file():
        print(f"!! {game} 里没有 RoadRash95.exe", file=sys.stderr); return 1
    backup.mkdir(parents=True, exist_ok=True)

    if a.restore:
        n = 0
        for f in backup.glob("*.RRA"):
            shutil.copy2(f, music / f.name); n += 1
        print(f">> 已从备份还原 {n} 个槽位"); return 0

    if not repl.is_dir():
        repl.mkdir(parents=True)
        (repl / "README.txt").write_text(README, encoding="utf-8")
        print(f">> 已创建 {repl}（附 README.txt），把音频放进去再来")
        return 0
    if not (repl / "README.txt").is_file():
        (repl / "README.txt").write_text(README, encoding="utf-8")

    pairs = resolve(repl)
    if not pairs:
        print(f"!! {repl} 里没有可用的音频文件（支持 {', '.join(sorted(AUDIO_EXT))}）")
        return 2
    if a.list:
        for src, slot in pairs:
            print(f"   {slot}.RRA  ←  {src.name}")
        return 0

    bits = os.environ.get("BITS", "8")
    codec = "pcm_s16le" if bits == "16" else "pcm_u8"
    for src, slot in pairs:
        dst = music / f"{slot}.RRA"
        bak = backup / f"{slot}.RRA"
        if not bak.is_file() and dst.is_file():
            shutil.copy2(dst, bak)
        r = subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", str(src), "-ac", "2",
                            "-ar", "22050", "-f", "wav", "-c:a", codec, str(dst)],
                           capture_output=True, text=True)
        if r.returncode != 0:
            print(f"   !! {src.name} 转换失败: {(r.stderr or '').strip()[:120]}", file=sys.stderr)
            continue
        print(f"   {slot}.RRA  ←  {src.name}  ({bits}bit)")
    print(">> 完成（原版已备份到 AUDIO/MUSIC._orig）")
    return 0


if __name__ == "__main__":
    sys.exit(main())
