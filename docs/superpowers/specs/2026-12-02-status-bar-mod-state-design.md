# 状态栏 MOD 版本栏：状态与字体修正（短设计）

日期：2026-12-02

## 目的

状态栏新增的第 6 栏目前只有"未知/已知"两态，中文文案被 `I18n.Apply()` 放大到 12 号，与左侧其余列不一致；游戏未启动、启动中、mod 未安装三种情况都落到"Mod版本未知"，无法区分。

## 目标

- 字体大小/粗细与左侧其余列一致。
- 五种状态互斥且可 bilingual：`游戏未启动`、`游戏启动中`、`Mod未安装`、`Mod版本未知，点击导入发布文件`、`Mod 1.3.5`。
- 未知态可点击导入发布 ZIP；其余态不可点击。
- 中英文两套文案齐全，Verify 有断言。

## 非目标 / 反目标

- 不改变握手、导入解密或持久化逻辑。
- 不引入新依赖、新颜色或新字体。
- 不把"版本未知"当作游戏未启动或 mod 未安装的兜底文案。

## 方案（已选：B 磁盘优先）

判定优先级（`RefreshCore`）：

1. 正在导入 → `正在解压发布包… 45%` 等进度，黄色，不可点。
2. `GameRunning == false`（`GameWatch.Pid <= 0`）→ `游戏未启动`，灰色，不可点。
3. 磁盘找不到已部署 mod 包 → `Mod未安装`，灰色，不可点。
4. 心跳不新鲜（`GameWatch.Beat == false`）→ `游戏启动中`，灰色，不可点。
5. `ModVersion` 命中 Known → `Mod <握手探测到的版本号>`（如 `Mod 1.3.5`，版本号来自 session 命中的 Known 行或导入持久化行），灰色，不可点。
6. 其余 → `Mod版本未知，点击导入发布文件`，黄色、手型、可点击，ToolTip 完整说明。

"已部署 mod 包"由 `DataHub.ModInstalled` 提供：游戏 `data/` 下有 `9ba626afa44a3aa3.patch_*`，或库目录的 `*HD2 Music*/data/` 下有 `*.patch_*`。不把插件自己的 `hd2_music_stream.bin` 缓存算作已安装。复用 `DataHub.Sorted()` / `Libraries()`，加 1 秒节流，避免每 300 ms 扫盘。

心跳新鲜度用现有 `GameWatch.Beat`；新增到 `UiState.GameBeat`，由 `Engine.Snapshot()` 填充。

## 字体

`I18n.Apply()` 会把含 CJK 的 TextBlock 从 Mono 9 提到 12（[I18n.cs:82-102](<file:///C:/Users/madma/Documents/AI Workspace/qd-plugins/hd2qd-hd2music/src/I18n.cs#L82>)）。在 `Refresh()` 的 `I18n.Apply(this)` 之后，把 `_statusModVersion.FontSize` / `FontWeight` 同步为 `_statusFfmpeg` 的值，保证每轮刷新后与左侧列一致。不修改全局 I18n 行为。

## 改动文件

- `src/DataHub.cs`：新增 `ModInstalled` 属性与扫盘节流。
- `src/UiState.cs`：新增 `GameBeat`、`ModInstalled`。
- `src/Engine.cs`：`Snapshot()` 填两个新字段。
- `src/PlayerView.cs`：状态映射、字体同步、点击守卫。
- `src/Lang/zh-CN.json`、`src/Lang/en.json`：新增/替换文案。
- `tests/Verify.cs`：双语键与状态字段断言。

## 验证

`cmd /c build.bat` 全绿；Verify 断言新键双语齐全；人工在中文/英文下确认三态文案与字体一致；点击未知态只弹一次文件框；导入中不阻塞其他功能。
