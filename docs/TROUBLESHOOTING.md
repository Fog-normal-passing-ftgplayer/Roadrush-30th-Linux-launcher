# 在 Linux / Wine 上跑 Road Rash 30th 的几个坑（以及各自的原因）

结论先放：**能用 GE-Proton 就别用系统 wine**，其余按顺序加开关。

## 1. 启动只弹一个 "Warning" 小窗然后退出

**原因**：游戏启动时做安装检测，读
`HKLM\SOFTWARE\Electronic Arts\RoadRash 95`（32 位进程 → 实际读 `Wow6432Node` 视图）。
免安装/复制版没有这个键 → 弹 `MessageBoxA(NULL, "Warning", "", MB_ICONWARNING)` 后退出。
（正文只有一个单词 "Warning"，所以看起来像个没内容的空窗；按钮上的中文"确定"在缺字形的
Wine 对话框里还会显示成两个方块。）

**修复**：写注册表（**必须在 Wow6432Node 下**，只写 64 位视图无效）

```bash
wine reg add 'HKLM\Software\Wow6432Node\Electronic Arts\RoadRash 95' /v path /t REG_SZ /d 'Z:\path\to\game\' /f
wine reg add 'HKLM\Software\Wow6432Node\Electronic Arts\RoadRash 95' /v language /t REG_SZ /d English /f
```
launcher 与 `tools/play.sh` 每次启动都会自动补。

## 2. 片头影片崩溃 / 黑屏且没声音

**原因 A（崩溃）**：影片走 Media Foundation + EVR，EVR 会调 `dxva2` 的视频处理器
（Wine 里是半 stub），日志末尾是 `dxva2:...GetVideoProcessorDeviceGuids semi-stub`
然后 `Unhandled page fault on read access to 00000000`。

修复：`WINEDLLOVERRIDES="dxva2=d"`（强制软件解码）。

**原因 B（黑屏+静音，只在系统 wine 上）**：`winegstreamer/winedmo` 解析这批 1080p h264 的
caps 失败：
`GStreamer-Video-CRITICAL ... gst_video_info_from_caps: assertion 'gst_caps_is_fixed (caps)' failed`
→ 媒体会话整个死掉（画面和声音一起）。
**GE-Proton 自带改造过的 mfplat/mfreadwrite，同一批文件不报错**。这是切换 Proton 的最大理由。

## 3. 游戏跑着跑着"卡住"，Alt+Tab 切一下才恢复

**原因**：DirectDraw 全屏窗口 + XWayland + KWin。影片窗口是独立的 1920×1080 顶层窗口
（`DigitalVideo` 窗口类由 `winmm` 的 MCI 创建、`EVR Fullscreen Window` 是 MF 那条路），
它一盖上来 KWin 就判定游戏窗口"被遮挡"，停止送帧 → `glXSwapBuffers` 阻塞 → 像卡死；
影片结束后遮挡状态不一定清除，直到 Alt+Tab 让窗口重新 active。
另外 fcitx5 的 XIM 窗口（`class=fcitx`）也会抢 active。

**修复**：
- 用 **wine 虚拟桌面**跑（`explorer /desktop=RoadRash,1920x1080`），所有窗口包在同一个 X 窗口里
- 启动前清掉输入法环境：`unset XMODIFIERS XIM; export GTK_IM_MODULE=none QT_IM_MODULE=none SDL_IM_MODULE=none`

## 4. `Game music`（原版 MIDI）没声音

**原因**：这个选项走的是 **AWE32/64 硬件音源**路线（`AWEMAN32.DLL` + `GRUNGE*.SBK`），
Wine 不模拟 AWE 卡，所以是死路。`Rock music in race` 放的才是 `AUDIO/MUSIC/*.RRA`，
那个可以被替换。

**绕法（本项目采用）**：把 MIDS 解成 SMF、渲染成 WAV/FLAC，再替换 RRA 槽位（见 MUSIC.md）。
**另一条没走完的路**：游戏 exe 里同时导入了 `midiStreamOpen/midiStreamOut`，
说明存在标准 GM MIDI 分支；若让 Wine 的 MIDI 设备可用（或 patch 掉 AWE 检测），
理论上游戏可以直接播原版 MIDI。trace 显示启动阶段它根本没调 MIDI API，需要进比赛复现。

## 5. 菜单不居中 / 真宽屏代理没生效（GE-Proton 尤甚）

游戏目录里的 `ddraw.dll` 是**自研真宽屏代理**（配合 ws1 的 864×480 基线，负责菜单居中、
HUD 平移、倒计时修正）。它只在 `WINEDLLOVERRIDES` 含 `ddraw=n,b`（native 优先）时才会被加载：

- 若只设 `dxva2=d`（或 GE-Proton / Steam 把 `ddraw` 设成 `b`），Wine/Proton 会用内置
  `ddraw.dll`，代理根本不加载 → 菜单停在 640 宽布局、不居中，而比赛画面因 exe 已打 ws1
  补丁仍是宽屏，于是看起来"只有菜单没居中"。
- **修复**：启动器 `core.py` 与 `tools/play.sh` 会在检测到游戏目录存在 `ddraw.dll` 时自动
  追加 `ddraw=n,b`（并覆盖掉环境里已有的 `ddraw=b`），GE-Proton 与系统 wine 行为一致。
- 手动启动时需自己带上：`WINEDLLOVERRIDES="dxva2=d;ddraw=n,b"`。
- 代理会在游戏目录写 `rr_ddraw.log`；出现 `16bpp menu transform active` 一行即表示菜单居中已生效。
- 注意：GE-Proton 的 `PROTON_USE_D7VK=1` 会把 `syswow64/ddraw.dll` 换成 d7vk 版并强制
  `ddraw=n,b`，与本代理的 `load_real()` 链路不同，如叠加异常请关闭 d7vk。

## 6. Hyprland 下没法全屏（窗口带边框、顶栏还在）

**原因**：虚拟桌面模式用 `explorer /desktop=RoadRash,1920x1080` 把游戏包在一个 Wine 桌面窗口里。
游戏的 DirectDraw 全屏只在这个虚拟桌面内部生效；对 Hyprland 来说外层只是一个普通 XWayland 窗口，
它从不申请全屏，所以总是带着圆角边框和顶栏。

> 注：也考虑过用 `gamescope` 包一层，但实测 gamescope 与虚拟桌面同时开启时窗口根本起不来，
> 而关掉虚拟桌面游戏又不能正常运行，所以改成直接适配 Hyprland。

**修复**：勾选启动器「运行选项 → Hyprland 大窗口全屏」（或命令行 `RR_HYPR_BIG=1 tools/play.sh`）。
开启后启动器会：

1. 用 `hyprctl monitors -j` 读取当前聚焦显示器的**逻辑分辨率**（如 `1920x1080`，按 `scale` 换算），
   不用写死的 `1920x1080`，换 2K / 4K 屏或改缩放后虚拟桌面尺寸仍与屏幕 1:1；
2. 照这个分辨率创建虚拟桌面：`explorer /desktop=RoadRash,<宽x高>`；
3. 启动后由一个脱离会话的后台进程轮询 `hyprctl clients -j`，等新的 Wine 虚拟桌面窗口出现
   （`steam_proton` / `explorer.exe` / `wine`，或标题含 `RoadRash` / `Wine 桌面`），
   再用 Hyprland 的 Lua dispatcher 把它设为全屏：
   `hl.dispatch(hl.dsp.window.fullscreen({ mode = 'fullscreen', window = 'address:0x...' }))`。

- 这个选项依赖虚拟桌面：勾选时会自动把「虚拟桌面模式」锁定为开启，启动逻辑也会强制带上虚拟桌面
- 只在 Hyprland 会话中可用（检测不到 `hyprctl` 时复选框置灰）；旧版 Hyprland 会自动回退到
  `hyprctl dispatch fullscreenstate 2 2 address:0x...`
- 退出游戏后由 Hyprland 接管窗口关闭；如果游戏中途切出去，窗口是全屏状态而不是无边框窗口
- 如果没全屏，先看 `hyprctl clients -j` 里该窗口的 `fullscreen` 是否为 `2`，并确认 `hyprctl monitors -j` 能正常输出

**不用启动器时的手动替代**：给 Hyprland 加一条窗口规则，直接强制 Wine 虚拟桌面窗口全屏
（先跑游戏，`hyprctl clients` 看 class/title，一般是 `steam_proton` / `RoadRash - Wine 桌面`）：

```lua
-- ~/.config/hypr/hyprland/rules.lua
hl.window_rule({
    match = { class = "steam_proton", title = "RoadRash - Wine 桌面" },
    fullscreen = true,
    no_blur = true,
    no_shadow = true,
    idle_inhibit = "always",
})
```

## 附：影片/音乐是"随机池"
- 比赛内音乐从 12 个槽位（`SG_* T_* P_* SD_* MM_*`）里**随机**挑
- 前端/菜单会锁定 Jukebox 里选中的那首（本项目锁定 `HB_TRIP`，所以菜单永远原版）
