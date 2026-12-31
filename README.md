# ROADRUSH-LINUX-LAUNCHER

**Road Rash 30th Anniversary Edition 的 Linux 启动器 + 一套把"经典 MIDI 音乐"救回来的工具链。**

![launcher](docs/screenshot.png)

背景：这版 30 周年是重新编译的（PDB 路径里甚至带 `CLAUDE` 和 `BETA-2`），但引擎和音频一层没动——
还是 DirectDraw、还是 AWE32 硬件音源路线、还是 8-bit/22.05 kHz 的 `.RRA`。结果就是：

- 游戏运行后在 Wine 里只弹一个空 `Warning` 就退出（安装检测读注册表）
- 片头影片在 Wine 下要么崩（dxva2），要么黑屏静音（winegstreamer 解析失败）
- 全屏后时不时"卡住"，要 Alt+Tab 才恢复（XWayland + KWin 遮挡判定 + 影片独立窗口）
- **`Game music`（原版 MIDI）在没 AWE 卡的机器上永远没声音**

本项目把这些坑逐个填掉，并且把游戏里从未被播放的原始 MIDI 曲目（私有 `RIFF/MIDS` 格式）
解出来、渲染成音频、替换进游戏。

---

## 功能

### 启动器（GTK4）
- **首次运行向导**：扫描系统里的 Wine / Proton（`compatibilitytools.d`、`steamapps/common/Proton*`、`/opt/*`）→ 选一个"注册"为运行环境；游戏目录自动检测
- **音乐版本一键切换（三种）**：
  - `应用：经典 MIDI 曲` —— 从游戏自带 MIDS 渲染的重编版
  - `应用：30周年纪念版新曲` —— 30 周年版自带曲目（原版 RRA）
  - `应用：真·原版音乐（Replacement/）` —— 用**你自己准备的原版录音**替换（见下）
  - 生效中的那个按钮会**高亮并加 ✔ 前缀**，状态行实时显示槽位统计（如"经典曲 13 个 / 30周年新曲 1 个"）
  - 经典曲源文件缺失时给出明确提示，并高亮「生成经典曲」按钮
  - 界面上有明确声明：**经典乐曲是同原版音轨的重编版，并非 100% 原版**；且游戏本身是**随机播放**，
    所以赛道上也可能随机到主界面音乐（见 `DISCLAIMER.md`）
- **运行选项**：虚拟桌面模式（治 Alt+Tab/遮挡）、**Hyprland 大窗口全屏**（按当前显示器分辨率适配虚拟桌面尺寸，
  启动后自动把 Wine 虚拟桌面窗口设为全屏；需 Hyprland + `hyprctl`，开启时会自动启用虚拟桌面）、
  MIDI 软音源（fluidsynth + ALSA 桥）、
  **有车 / 无车**（取消勾选就把 `DATA/CARS` 改名成 `DATA/CARS.disabled`，路上不再有车流；随时可恢复）
- **强化补丁 v2.0（Linux 适配版）**：把「暴力摩托30周年纪念版 强化补丁 v2.0.0」适配到本机版本
  （含 ws1 宽屏基线），下拉选预设（高清 HD / 增强玩法 / 经典对手名 / 汉化 / 全开 / 关闭），
  或点「高级自定义…」逐项设置与原版修改器一致的 60 个选项（含赛道宽度总开关）；启动前自动同步、一键还原
  （详见 [docs/ENHANCEMENT.md](docs/ENHANCEMENT.md)）
- **启动即修**：自动补安装检测注册表、灌 `dxva2=d`、隔离 fcitx、按 runner 决定 Proton/wine
- 日志面板实时显示

### 工具链（`tools/`）
| 工具 | 作用 |
|---|---|
| `mids2smf.py` | 私有 `RIFF/MIDS` → 标准 SMF（含块结构校验、尾部残块、块首标记的 delta） |
| `clean.py` | 修同音重复触发（补 off）、丢孤立 note-off、曲末补 off |
| `align.py` | 跨通道同音 note-on 对齐，消除三层叠加的 flam（听感上的"卡/咔"） |
| `retempo.py` | 时间轴缩放（绕开 fluidsynth 的 tempo 元事件 bug，保持音高） |
| `sf1_to_sf2.py` | SoundFont 1.0（`.SBK`）→ SF2（重建 phdr/shdr，处理 RIFF 奇数块） |
| `seq-connect.c` | ALSA sequencer 桥：把 Wine 的 MIDI 端口订阅到 fluidsynth |
| `music-mode.sh` | 原版/经典曲 两套配置切换（含备份与还原） |
| `play.sh` / `start-midi-synth.sh` | 不依赖 GUI 的启动 / 软音源拉起 |
| `audio-to-rra.sh` | 把**任意现成音频**（mp3/flac/ogg…）转成 `.RRA` 槽位并装入游戏（含备份） |
| `rrpatch/` | 强化补丁 v2.0 的 Linux 适配引擎（源码 + 内嵌资源 + `rrpatch.sh` CLI） |

## 安装

**依赖**：`python-gobject`、`gtk4`；音乐功能需要 `fluidsynth` + `soundfont-fluid`（+ `ffmpeg`）；
Hyprland 大窗口全屏使用 Hyprland 自带的 `hyprctl`（非 Hyprland 会话下该选项会自动禁用）

**方式 1（推荐）：本地编译成系统包**
```bash
git clone https://github.com/Fog-normal-passing-ftgplayer/Roadrush-30th-Linux-launcher.git
cd Roadrush-30th-Linux-launcher/packaging/pkgbuild
makepkg -si
```

**方式 2：免 root 用户级安装**
```bash
cd Roadrush-30th-Linux-launcher && ./install.sh
```

其它方式（自建 pacman 源等）见 [docs/INSTALL.md](docs/INSTALL.md)。

## 使用
```bash
python3 gui.py                # 直接跑（或从应用菜单启动）

# 命令行（不依赖 GUI）
python3 core.py --detect
GAME_DIR=/path/to/game tools/play.sh
GAME_DIR=/path/to/game RR_HYPR_BIG=1 tools/play.sh     # Hyprland：按显示器分辨率适配并自动全屏
GAME_DIR=/path/to/game SRC=~/Music/roadrush-classic tools/music-mode.sh classic
```
配置文件：`~/.config/roadrush-launcher/config.json`

### 真·原版音乐：把音频丢进 `Replacement/` 就行
```bash
# 1) 把 mp3/flac/ogg/wav 放进 <游戏目录>/Replacement/
#    （第一次点「应用：真·原版音乐」会自动创建该目录并附 README.txt）
# 2) 启动器里点「应用：真·原版音乐（Replacement/）」，或命令行：
GAME_DIR=/path/to/game tools/music-mode.sh replacement
```
命名规则（任选）：
- 文件名就是槽位名：`SG_KICKS.mp3`、`T_AUTO.flac`
- `Replacement/map.txt` 手动映射：`我的BGM.mp3 = SG_KICKS`
- 关卡关键词自动映射：`城市街道→MM_DINO`、`城镇街道→P_PANSY`、`内华达→SG_RUSTY`、`山丘→P_BRIDGE`、`沿海→P_JESSIE`
- 其余槽位（`HB_TRIP` 菜单锁定曲除外）会用已映射的曲目**循环填满**，即"除了主界面音乐全换"

### 更省事：单个音频换单个槽位
```bash
# 把任意音频换成某个槽位（自动备份原版，可 music-mode.sh original 还原）
GAME_DIR=/path/to/game tools/audio-to-rra.sh 我的原版音轨.mp3 P_JESSIE
GAME_DIR=/path/to/game tools/audio-to-rra.sh a.mp3 SG_KICKS b.flac T_AUTO   # 一次多个
```
（槽位名见 `docs/MUSIC.md`；比赛内是随机播放，换任意几个都行）

### 或者从游戏文件自己渲染经典 MIDI 曲（不需要手动转换）
```bash
cd Roadrush-30th-Linux-launcher/tools
./make-classic-music.sh --game /path/to/Road.Rash.30th.Anniversary.Edition --install
```
它会在 ~30 秒内做完 MIDS 解码 → MIDI 清理/起音对齐 → 按各曲 BPM 渲染 → 响度归一 → 替换游戏
槽位（原版自动备份，菜单曲 `HB_TRIP` 保持原版）。产物在 `~/Music/roadrush-classic/`。

> **本仓库不包含任何音频文件**：音乐是从**你自己**的游戏文件现场生成的，理由见
> [DISCLAIMER.md](DISCLAIMER.md)。

## 目录结构
```
gui.py                  GTK4 界面（主窗口 + 首次运行向导）
core.py                 探测 / 配置 / 音乐切换 / 启动（也可当 CLI）
assets/roadrush.svg     图标
install.sh              桌面入口安装
tools/                  逆向与音频工具链（见上表）
docs/FORMATS.md         四种音频容器的逆向笔记（MIDS / SF1 / RRA / 影片）
docs/TROUBLESHOOTING.md 四个坑的原因与修法（安装检测 / dxva2 / Alt+Tab / MIDI 静音）
docs/MUSIC.md           BPM 表、渲染流水线、槽位映射
docs/INSTALL.md         三种安装方式（编译 / 自建源 / 免 root）
packaging/pkgbuild/     PKGBUILD 与 .install（makepkg 用）
```

## 法律声明（详见 [DISCLAIMER.md](DISCLAIMER.md)）
本仓库**不包含任何游戏资源**（无 `.RRA`/`.MID`/`.SBK`/`.sf2`/渲染出的音频）。
工具只对用户自己合法持有的游戏文件做转换。Road Rash 及相关素材版权归 Electronic Arts；
转换产物请勿分发。

代码许可：MIT（见 LICENSE）。
