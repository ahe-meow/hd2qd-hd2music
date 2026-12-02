# Status Bar Mod State Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 状态栏第 6 栏按游戏/模组实际状态显示五种互斥文案，字体与左侧列一致，中英双语齐全。

**Architecture:** 判定按"进程 → 磁盘 mod 包 → 心跳 → 握手版本"优先级链；`DataHub.ModInstalled` 提供带节流的磁盘判定，`UiState` 新增 `GameBeat`/`ModInstalled`，`PlayerView.RefreshCore` 做纯映射，`I18n.Apply()` 之后同步字体。

**Tech Stack:** C# / .NET Framework 4.8 / WPF，无新依赖。

**Spec:** `docs/superpowers/specs/2026-12-02-status-bar-mod-state-design.md`

## Global Constraints

- 版本固定 2.4.0，不再改版本号（本轮延续上一未发布版本）。
- 双语硬约束：任何可见文本键必须同时存在于 `src/Lang/zh-CN.json` 与 `src/Lang/en.json`（AGENTS.md:5-11）。
- 不新增颜色、字体或 NuGet 依赖；只用 `Theme.Muted`/`Theme.Yellow`/`Theme.Font("Mono")`。
- 不修改握手、导入解密或持久化逻辑。
- 每次改动后 `cmd /c build.bat` 必须 Full + Verify 全绿。

## Review Focus

1. 游戏进程在、磁盘无 mod 包、心跳旧 → 必须是 `Mod未安装`，不能落到 `游戏启动中` 或 `Mod版本未知`。
2. 游戏进程在、磁盘有 mod 包、心跳旧 → 必须是 `游戏启动中`。
3. 心跳新、握手 session 不在 Known → 必须是黄色可点击的 `Mod版本未知，点击导入发布文件`。
4. 中文文案经 `I18n.Apply()` 后字号被放大 → 字体同步必须让第 6 栏与 FFMPEG 列 FontSize/FontWeight 完全相同。
5. 英文模式 → 不残留中文；`Mod <版本>` 前缀只写 `Mod `，版本号来自握手探测值，不是硬编码 `1.3.5`。

---

### Task 1: 状态信号与纯映射函数

**Files:**
- Modify: `src/DataHub.cs`（新增 `ModInstalled` 属性与节流字段）
- Modify: `src/UiState.cs`（新增 `GameBeat`、`ModInstalled`）
- Modify: `src/Engine.cs`（`Snapshot()` 填字段）
- Test: `tests/Verify.cs`（`CheckDataHub` 增断言）

**Interfaces:**
- Consumes: `DataHub.Sorted(folder, pattern)`、`DataHub.Libraries()`、`DataHub.GameDataDir(pid)`、`GameWatch.Beat`
- Produces: `DataHub.ModInstalled` (bool, 1 秒节流)，`UiState.GameBeat` / `UiState.ModInstalled` (bool)

- [ ] **Step 1: 在 Verify 写失败断言**

在 `CheckDataHub` 中反射检查 `DataHub` 有 `ModInstalled` 属性，`UiState` 有 `GameBeat`、`ModInstalled` 字段；运行 `cmd /c build.bat`，期望 FAIL（属性/字段缺失）。

- [ ] **Step 2: 实现 `DataHub.ModInstalled`**

`public bool ModInstalled`：按 1 秒节流，依次检查 `GameDataDir(_pid())` 下 `9ba626afa44a3aa3.patch_*`（用现有 `Sorted`），以及 `Libraries()` 下每个 `*HD2 Music*` 目录的 `data/*.patch_*`。不把 `hd2_music_stream.bin` 算作已安装。命中即返回 true。

- [ ] **Step 3: 填 `UiState` 字段**

`UiState` 加 `public bool GameBeat;` 和 `public bool ModInstalled;`；`Engine.Snapshot()` 在 `GameRunning = ...` 附近填 `GameBeat = Player != null && Player.GameWatch != null && Player.GameWatch.Beat`、`ModInstalled = _dataHub != null && _dataHub.ModInstalled`。

- [ ] **Step 4: 验证**

`cmd /c build.bat`，期望全部 OK，且新断言 PASS。

- [ ] **Step 5: Commit**

```bash
git add src/DataHub.cs src/UiState.cs src/Engine.cs tests/Verify.cs
git commit -m "feat: expose game heartbeat and mod-installed signals to status bar"
```

### Task 2: 五态映射与字体同步

**Files:**
- Modify: `src/PlayerView.cs`（`RefreshCore` 状态映射、`Refresh` 字体同步、点击守卫）
- Modify: `src/Lang/zh-CN.json`、`src/Lang/en.json`

**Interfaces:**
- Consumes: `UiState.GameRunning`, `UiState.GameBeat`, `UiState.ModInstalled`, `UiState.ModVersion`, `UiState.ModImportStage`, `UiState.ModImportPercent`
- Produces: `_statusModVersion.Text/Foreground/Cursor/ToolTip` 五态；`internal static string ModStatusKey(UiState state)` 返回本地化 key（供 Verify 测试）

**文案键（中 → 英）：**
- `游戏未启动` → `Game not running`
- `游戏启动中` → `Game starting`
- `Mod未安装` → `Mod not installed`
- `Mod版本未知，点击导入发布文件` → `Mod version unknown — click to import a release file`
- `MODVERSION ` → `Mod `（zh 和 en 同值，品牌名不翻译；Verify 对此键豁免 zh != en 检查）

**映射优先级：**
1. `ModImportStage` 非空 → stage + 百分比，黄色，不可点
2. `!GameRunning` → `游戏未启动`，Muted，不可点
3. `!ModInstalled` → `Mod未安装`，Muted，不可点
4. `!GameBeat` → `游戏启动中`，Muted，不可点
5. `ModVersion` 非空 → `I18n.Text("MODVERSION ") + state.ModVersion`，Muted，不可点
6. 其余 → `Mod版本未知，点击导入发布文件`，Yellow，Hand，ToolTip 完整说明

- [ ] **Step 1: 写失败测试**

在 Verify 新增 `CheckModStatusMapping`：反射调用 `PlayerView.ModStatusKey(UiState)`，构造 6 组 state（importing / no game / no mod / starting / known / unknown），断言返回的 key 与上表一致。运行 `cmd /c build.bat`，期望 FAIL（方法不存在）。

- [ ] **Step 2: 添加双语键**

在 `src/Lang/zh-CN.json` 和 `src/Lang/en.json` 加入上述五个键；Verify 的 `CheckI18n` 把它们加入断言列表，并对 `MODVERSION ` 允许 zh == en。

- [ ] **Step 3: 实现 `ModStatusKey` 与映射**

在 `PlayerView` 加 `internal static string ModStatusKey(UiState state)` 实现上表优先级；`RefreshCore` 用它设置 `_statusModVersion.Text = I18n.Text(ModStatusKey(state))`（进度态单独拼百分比），并据 key 设置 Foreground/Cursor/ToolTip。`OnModVersionClick` 只在未知态（key 为未知文案）时才弹文件框。

- [ ] **Step 4: 字体同步**

在 `Refresh()` 的 `I18n.Apply(this)` 之后，`_statusModVersion.FontSize = _statusFfmpeg.FontSize; _statusModVersion.FontWeight = _statusFfmpeg.FontWeight;`。

- [ ] **Step 5: 验证**

`cmd /c build.bat`，期望全部 OK；`CheckModStatusMapping` 与 `CheckI18n` PASS。

- [ ] **Step 6: Commit**

```bash
git add src/PlayerView.cs src/Lang/zh-CN.json src/Lang/en.json tests/Verify.cs
git commit -m "feat: distinguish game/mod states in status bar with matching font"
```

### Task 3: 端到端人工确认与安装

**Files:** 无代码改动；安装到 `~/.hd2-mod-cli/plugins/`

- [ ] **Step 1: 备份旧 DLL**

`cp ~/.hd2-mod-cli/plugins/HD2QD.HD2Music.dll ~/.hd2-mod-cli/backup/<日期>/HD2QD.HD2Music.dll.bak-2.4.0-prev`

- [ ] **Step 2: 安装新 DLL**

`cp release/HD2QD.HD2Music.dll ~/.hd2-mod-cli/plugins/`，`sha256sum` 两文件一致。

- [ ] **Step 3: 人工确认**

重启管理器；中文/英文各看一次：无游戏、游戏启动中、Mod未安装、未知可点、已知版本五态文案与字体；点击未知态只弹一次文件框。

- [ ] **Step 4: Commit（若需要）**

本任务通常无代码提交；若操作记录需要，单独提交文档。
