# 强化补丁 v2.0（Linux 适配版）

把下载里的 **「暴力摩托30周年纪念版 强化补丁 v2.0.0」**（`RoadRash30thEnhancement-v2.0.0.exe`）
适配到本机 Linux / Wine 环境，并整合进本启动器。

## 背景与适配点

原修改器是一个 .NET/WinForms 的 Windows 静态补丁器，针对 **Steam 英文原版 build 26105967**
（`RoadRash95.exe` SHA256 `9e40e257…c968`）做基线校验，并内嵌了 11 个资源
（`RoadRashHD.dll`、`RoadRashEnhancement.dll`、汉化差分、经典姓名、字体、曲目表等）。

本机游戏与之有三处差异，逐项适配：

| 差异 | 适配方式 |
|---|---|
| `RoadRash95.exe` 已打 **ws1 宽屏补丁**（640×480 → 864×480，SHA256 `de72483d…4205a`），原版哈希校验过不了 | 引擎把 ws1 基线加入白名单；且 ws1 的 11 处补丁点与 v2.0 的补丁点**完全不重叠**，可直接叠加 |
| WinForms GUI + `BeginUpdateResourceW` / `File.Replace` / 注册表等 Windows API 在 Linux 不可用 | 剥离 GUI，保留全部补丁核心（`RendererPatch` / `RacerCount` / `ClassicNames` / `Gameplay` / `PatchManager`），去掉 DPI 清单重写（Wine 下不需要），用 `System.Text.Json` 替代 `JavaScriptSerializer`，路径分隔符改 `/` |
| 汉化 / 中文车手名需要 GBK(936)，Linux .NET 默认不注册该编码 | 在 CLI 入口调用 `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)`；汉化差分对 ws1 基线放宽输入/输出哈希校验（已核对 75 个差分 span 与 ws1 的 11 处零重叠） |
| 依赖 Steam 客户端 / GitHub 检查 | 离线模式，资源全部从内嵌资源读取，不联网 |

`TEXT/ENU.DLL` 与 `DATA/GLOBAL.RSC` 与 v2.0 期望的英文原版完全一致，无需适配。

产物位置：`tools/rrpatch/`（源码 `rrpatch_core.cs` + `Program.cs`、内嵌资源 `resources/`、
编译产物 `bin/rrpatch.dll`、入口 `rrpatch.sh`）。

## 用法

### 启动器 GUI（推荐）
「运行选项」下方新增 **强化补丁** 卡片：
- 下拉选预设 → 点「立即应用」，或直接点「启动游戏」（启动前会自动把补丁同步到所选预设）。
- 选「关闭」即一键还原到打补丁前的基线（保留 ws1 宽屏）。
- 点 **「高级自定义…」**（或在下拉里选「自定义…」）打开与原版 v2.0 修改器一一对应的
  完整选项面板，覆盖 7 大类共 60 项：画面与语言、玩家与载具、单人赛、道路与车流、
  玩家保护、战斗与对手、战斗与摔车倍率（玩家 / 对手）。改完点「应用选项」，
  或「全部还原」。自定义配置会记入启动器配置，之后每次启动自动同步。
  「道路与车流」组首项 **「启用赛道宽度修改」** 是总开关：默认关闭，此时 6 个路宽
  数值不会生效（保持原版宽度）；只有打开开关，路宽修改才应用，关闭开关时路宽控件自动置灰。

### 命令行
```bash
RR=tools/rrpatch/rrpatch.sh
GAME_DIR=/path/to/Road.Rash.30th.Anniversary.Edition

$RR "$GAME_DIR" status                 # 查看当前补丁状态
$RR "$GAME_DIR" apply --preset hd      # 高清渲染（窗口自适应宽屏）
$RR "$GAME_DIR" apply --preset enhanced  # 推荐：HD + 快开 + 跳片头 + 无限氮气 + 防僵直 + 防追尾
$RR "$GAME_DIR" apply --preset classic   # 经典对手名 + HD
$RR "$GAME_DIR" apply --preset zh        # 汉化 + HD
$RR "$GAME_DIR" apply --preset full      # 全开
$RR "$GAME_DIR" restore                # 还原到基线
```

也支持自定义选项 JSON（Options 全部字段，可从 `core.gui_defaults()` /
`core.gui_to_options()` 生成，字段与 GUI 高级面板一一对应）：
```bash
$RR "$GAME_DIR" apply --options my-options.json
# 或用 Python 桥接：
python3 - <<'PY'
import core
from pathlib import Path
g = core.gui_defaults()
g.update({"HD": True, "Chinese": True, "Racers": 20, "FrameRate": 90,
          "ForcePlayerName": True, "PlayerName": "车手名",
          "RearEndProtectionMode": 2, "UnlimitedNitro": True})
core.apply_enhancement_options(Path("/path/to/game"), core.gui_to_options(g))
PY
```

## 预设说明

| 预设 | 内容 |
|---|---|
| `off` | 还原到基线（保留 ws1 宽屏，不改原版安装） |
| `hd` | 注入 `.rrhd` 节 + `RoadRashHD.dll`，原生渲染跟随窗口尺寸/宽高比 |
| `enhanced` | `hd` + 快速开始 + 跳过过场 + 无限氮气 + 无硬直 + 防追尾 |
| `classic` | `hd` + 经典对手姓名 |
| `zh` | 汉化（exe + ENU.DLL 差分 + GBK 字体）+ `hd` |
| `full` | 汉化 + 经典对手姓名 + 增强玩法 |
| `custom` | 使用「高级自定义」面板里保存的完整 Options（启动时自动同步） |

### 高级自定义选项一览（60 项）
| 分组 | 选项 |
|---|---|
| 画面与语言 | 简体中文汉化、原生高清与宽屏、经典译名、跳过过场动画 |
| 玩家与载具 | 指定姓名、指定武器、指定摩托、载具皮肤、抢骑附近摩托、血量(倍)、车辆耐久(倍)、无限氮气 |
| 单人赛 | 参赛人数、帧率上限、起步位置、大规模比赛优化、里程显示、自定义比赛里程 |
| 道路与车流 | **启用赛道宽度修改（总开关）**、黄线左/右两侧独立的起始路宽、路宽变化、变化依据、汽车速度、汽车数量，警车(倍)、同向汽车追逐、汽车撞人持续行驶 |
| 玩家保护 | 碰撞保护（关闭/追尾/追尾不减速/全向不减速）、捡车保护、免于抓捕、取消硬直、武器防抢 |
| 战斗与对手 | 战斗规则（原版/另类1/另类2）、对手攻击倾向、对手偏离路线、捡车时对手降速、自动攻击、范围群攻 |
| 战斗与摔车倍率 | 攻击力、武器长度、武器横向范围、拳头/武器击飞、踢击击飞、摔车飞行高度、摔车飞行距离（玩家与对手各一组） |

> 提示：v2.0 的 HD 模块会跟随窗口比例渲染，与 ws1 的 864×480 是两套宽屏方案。
> 若叠加后画面异常，切回 `off` 即还原到 ws1 宽屏基线；或单独用 `hd` 预设对比效果。

## 安全机制
- 所有写入前校验 6 个目标文件的哈希与基线，并写 `.RoadRash30thPatch/pending.json` 事务备份，
  任一环节失败自动回滚（与原版补丁器一致）。
- 每次应用/还原后自动校验写后哈希。
- 需要 `.NET` 运行时（`dotnet`）；应用补丁前需先退出游戏。
- 与启动器的音乐切换、有车/无车开关互相独立，可同时使用。
