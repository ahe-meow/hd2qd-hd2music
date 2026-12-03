# HD2 Music PC Workbench UI Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把 HD2 Music 插件从游戏内 MOD 式堆叠布局改为 PC 音乐工作台：全插件左侧导航、统一组件库、统一排版规范，并修复本地音乐、队列、电台、一起听、搜索、推荐歌单的指定问题。

**Architecture:** 新增 `UiComponents.cs` 承载可复用 WPF 组件；`PlayerView.cs` 负责页面壳与各页面布局；`PlayerView.Together.cs` 负责一起听页面接入共享组件；`NeteaseClient.cs`/`Engine.cs` 修复推荐歌单占位空行。所有可见文案仍走双语 `Lang`。

**Tech Stack:** C# / WPF / .NET Framework 4.8，HD2QD Theme token，`cmd /c build.bat` + `Verify.exe`。

**Spec:** `docs/superpowers/specs/2026-12-03-hd2music-pc-ui-design.md`

## Global Constraints

- 开发分支：`feature/pc-workbench-ui`，从当前 main 创建；main 保持在 `v2.4.0` / `e3d3936`，不 force push、不 reset --hard、不丢弃未提交改动。
- 先完成组件库再改页面；组件只抽取同一意图重复出现 ≥2 次的模式。
- 只用 `Theme` / `Ui.xaml` token：`Ground900/700`、`Grid`、`Ink`、`Muted`、`Yellow`、`Blue`、`TapeInk`、`Band`；Yellow 是唯一强调色；不新增颜色。
- 所有可见文本必须在 `src/Lang/zh-CN.json` 和 `src/Lang/en.json` 有同一键；`I18n.Apply()` 能识别。
- 页边距 `18,16,18,104`；两列间距 `16`；卡片内距 `12–14`；控件高度 28；同一行控件间距 `8`；队列 / 搜索 / 本地歌曲行高 46，一起听房间队列 34。
- 表格列头与行内容共用列宽；`# 44 / TRACK * / LENGTH 88 / EDIT 144`；最后列右对齐并保留 16px 右边距。
- Popup 悬停展开后鼠标进入菜单不关闭；移出按钮+菜单组合区域后延迟 180–250ms 关闭。
- 一个状态源：`UiState` / `RoomView`；界面只读快照。
- `cmd /c build.bat` 必须全绿；界面改动需更新 `docs/window.png` 或写明原因。
- 不提交、不发布、不打 tag，除非用户明确要求。

## Review Focus

- 组件库必须先存在且被页面使用，不能只写规范不改调用点 — Task 1/2 源码断言。
- 全插件左侧导航替代顶部 Tab，六个页面都可切换 — Task 2 源码断言 + off-screen UI smoke。
- 本地音乐保留“全部文件夹”与曲目/歌手/专辑浏览模式，不能因左目录列表回归 — Task 3 源码断言。
- 队列列头与行内容像素对齐，EDIT 列 144px 且四枚按钮不贴边 — Task 4 源码断言。
- 推荐歌单占位空行不进入详情与播放队列 — Task 5 反射/源码断言。

---

### Task 1: 开发分支与组件库

**Files:**
- Modify: `.git` branch state only (no main commit)
- Create: `src/UiComponents.cs`
- Modify: `src/HD2QD.HD2Music.csproj`
- Test: `tests/Verify.cs`

**Interfaces:**
- Consumes: `Theme`, `Ui.xaml`, `I18n`。
- Produces:
  - `internal static class UiComponents`
  - `UiComponents.ActionButton(string text, Action action, string variant = "Ghost", double height = 28.0)`
  - `UiComponents.SplitActionButton(string label, Action primary, string alternate, Action alternateAction, double height = 28.0)` returns `FrameworkElement`
  - `UiComponents.InputActionRow(TextBox input, params Button[] actions)` returns `FrameworkElement`
  - `UiComponents.CardWithHeaderListFooter(FrameworkElement header, FrameworkElement list, FrameworkElement footer)` returns `Border`
  - `UiComponents.TableHeader(string a, string b, string c, string d = null)` returns `Grid`
  - `UiComponents.ApplyTrackColumns(Grid row, bool withEdit)` returns `void`
  - `UiComponents.SectionLabel(string text)` returns `StackPanel`
  - `UiComponents.LabelValueRow(string label, string value)` returns `Grid`
  - `UiComponents.FolderListItem(string name, string fullPath, bool selected, Action action)` returns `FrameworkElement`
  - `UiComponents.EmptyState(string text)` returns `TextBlock`
  - `UiComponents.PagingFooter(string previous, string next, string page)` returns `FrameworkElement`
  - `UiComponents.MonoText(string text, double size = 12.0)` returns `TextBlock`

- [ ] **Step 1: Create the development branch and verify main**

Run: `git -C <repo> switch -c feature/pc-workbench-ui`
Expected: branch `feature/pc-workbench-ui`; `git rev-parse main` remains `e3d3936`; existing uncommitted changes still present. Do not reset main.

- [ ] **Step 2: Write the failing component-library test** in `tests/Verify.cs`

Add `CheckPcWorkbenchComponents(Assembly asm)`:
- reflect type `Hd2Qd.HD2Music.UiComponents`;
- assert all methods in Interfaces exist with expected names;
- assert `src/UiComponents.cs` is included in `HD2QD.HD2Music.csproj`;
- assert source contains `SplitActionButton`, `IsMouseOver`, `DispatcherTimer`, `InputActionRow`, `ApplyTrackColumns`, `EDIT 144` or equivalent `144.0` column constant.

- [ ] **Step 3: Run the test to verify it fails**

Run: `cmd /c build.bat`
Expected: FAIL at `PC workbench component library` because `UiComponents` does not exist.

- [ ] **Step 4: Implement `UiComponents.cs`**

Implement the exact signatures above. Use existing `Theme` helpers for colors/styles. `SplitActionButton` must implement hover-open, mouse-enter-cancel-close, delayed close 220ms, and visible `▾`. `InputActionRow` must use height 28 / gap 8 / centered controls. `TableHeader` / `ApplyTrackColumns` use `# 44 / TRACK * / LENGTH 88 / EDIT 144` and copy row inset. No page migration in this task.

- [ ] **Step 5: Run the test to verify it passes**

Run: `cmd /c build.bat`
Expected: PASS, including existing off-screen window build checks.

- [ ] **Step 6: No commit**

Leave changes uncommitted on `feature/pc-workbench-ui`.

### Task 2: Global left navigation shell

**Files:**
- Modify: `src/PlayerView.cs`
- Modify: `tests/Verify.cs`

**Interfaces:**
- Consumes: `UiComponents` from Task 1; existing `ShowPage(string page)`.
- Produces: `internal sealed class NavRail` inside `UiComponents.cs` with `FrameworkElement Root`, `void Select(string page)`, constructor `(IEnumerable<string> items, string selected, Action<string> onSelect)`; `PlayerView` uses it in place of top `Tab()` strip.

- [ ] **Step 1: Write the failing nav test** in `tests/Verify.cs`

Add `CheckPcWorkbenchNavRail(Assembly asm)`:
- reflect `Hd2Qd.HD2Music.NavRail`;
- assert `Root`, `Select`, constructor;
- source assertions on `PlayerView.cs`: contains `new NavRail(`, all six page IDs `console/library/queue/search/radio/together`, `tabs.Children.Add(Tab(` absent, and `NavRail.Select(` present in `ShowPage`.

- [ ] **Step 2: Run the test to verify it fails**

Run: `cmd /c build.bat`
Expected: FAIL because `NavRail` absent.

- [ ] **Step 3: Implement NavRail and replace top tabs**

Add `NavRail` to `UiComponents.cs`; left rail width 176, item height 44, selected Yellow left border, hover Grid background. In `PlayerView`, replace top six-tab strip with `NavRail`; keep top brand/account/status bar; call `Select(page)` whenever `ShowPage(page)` runs.

- [ ] **Step 4: Run the test to verify it passes**

Run: `cmd /c build.bat`
Expected: PASS, off-screen window still builds.

- [ ] **Step 5: No commit**

Leave changes uncommitted.

### Task 3: 本地音乐 and 搜索 pages

**Files:**
- Modify: `src/PlayerView.cs`
- Modify: `src/Lang/en.json`, `src/Lang/zh-CN.json`
- Test: `tests/Verify.cs`

**Interfaces:**
- Consumes: `SplitActionButton`, `InputActionRow`, `FolderListItem`, `PagingFooter`.
- Produces: local music left folder list with “全部文件夹” first item; right-side song panel; browse modes 曲目/歌手/专辑 in right panel header; search page split button.

- [ ] **Step 1: Write the failing local/search test** in `tests/Verify.cs`

Add `CheckPcWorkbenchLocalAndSearch(Assembly asm)`:
- source assertions: `UiComponents.SplitActionButton(` in local folder bar and search page;
- source assertions: `UiComponents.FolderListItem(` and `全部文件夹` present;
- source assertions: `曲目 / 歌手 / 专辑` browse modes present and use `UiComponents.ActionButton` or segmented helper;
- source assertions: `粘贴并搜索` is passed as alternate label to `SplitActionButton`, not a separate adjacent button;
- both Lang files contain `全部文件夹`, `粘贴目录`, `粘贴并搜索`.

- [ ] **Step 2: Run the test to verify it fails**

Run: `cmd /c build.bat`
Expected: FAIL.

- [ ] **Step 3: Implement local music and search layout**

Local page: replace directory chips with left `FolderListItem` list; first “全部文件夹” preserves aggregate view; right panel keeps search `InputActionRow` + browse mode segmented row + `TrackRow`/table; move scan/open/remove actions to right card header. Search page: merge Search + Paste-and-search into `SplitActionButton`; keep Enter behavior.

- [ ] **Step 4: Run the test to verify it passes**

Run: `cmd /c build.bat`
Expected: PASS.

- [ ] **Step 5: No commit**

Leave changes uncommitted.

### Task 4: 队列、电台、一起听

**Files:**
- Modify: `src/PlayerView.cs`
- Modify: `src/PlayerView.Together.cs`
- Modify: `src/Lang/en.json`, `src/Lang/zh-CN.json`
- Test: `tests/Verify.cs`

**Interfaces:**
- Consumes: `UiComponents.TableHeader`, `ApplyTrackColumns`, `InputActionRow`, `SplitActionButton`.
- Produces: aligned queue/search table; two-row radio header; together invite row with hover-stable split button.

- [ ] **Step 1: Write the failing table/radio/together test** in `tests/Verify.cs`

Add `CheckPcWorkbenchQueueRadioTogether(Assembly asm)`:
- source assertions: `EditWidth = 144.0` or `144.0` applied by `ApplyTrackColumns`; `UiComponents.TableHeader(` used for queue and search; no `GridLength(100.0)` for EDIT;
- radio: no `WrapPanel { MaxWidth = 720` and two `UiComponents.InputActionRow(` calls in radio builder;
- together: `UiComponents.InputActionRow(` around invite input and `UiComponents.SplitActionButton("加入房间"`; `粘贴并加入` passed as alternate label; popup close delay source contains `DispatcherTimer` and `220`.

- [ ] **Step 2: Run the test to verify it fails**

Run: `cmd /c build.bat`
Expected: FAIL.

- [ ] **Step 3: Implement queue, radio, together fixes**

Queue/search: shared columns 44/*/88/144, header inset matches rows, four 22px action buttons with 8px gaps and 16px right margin. Radio: replace crowded WrapPanel with two explicit InputActionRows. Together: invite input and join split button in one row; shared split popup keeps clickable.

- [ ] **Step 4: Run the test to verify it passes**

Run: `cmd /c build.bat`
Expected: PASS.

- [ ] **Step 5: No commit**

Leave changes uncommitted.

### Task 5: 推荐歌单空行修复、文档与最终验收

**Files:**
- Modify: `src/NeteaseClient.cs`
- Modify: `src/Engine.cs`
- Modify: `src/PlayerView.cs`
- Create/Modify: `DESIGN.md`
- Modify: `docs/window.png`
- Test: `tests/Verify.cs`

**Interfaces:**
- Consumes: recommended playlist preview data path.
- Produces: no placeholder `Track` with empty Title/Artist reaches preview detail or play-all queue.

- [ ] **Step 1: Write the failing placeholder-track test** in `tests/Verify.cs`

Add `CheckPcWorkbenchRecommendedTracks(Assembly asm)`:
- source assertions on `NeteaseClient.cs`: placeholder `Track { Id = text }` path is removed or filtered;
- source assertions on `Engine.cs`: `PreviewPlay` filters tracks with empty `Title` or `Artist`;
- source assertions on `PlayerView.cs`: recommended detail uses `UiComponents.EmptyState(` when preview is empty.

- [ ] **Step 2: Run the test to verify it fails**

Run: `cmd /c build.bat`
Expected: FAIL.

- [ ] **Step 3: Implement the data and UI fix**

In `NeteaseClient.Api.Tracks`, do not append placeholder tracks whose payload only supplies an id. In `Engine.PreviewPlay`, filter invalid tracks before `StartPlay`. In `PlayerView.RefreshDetail`, render `EmptyState` when preview is empty.

- [ ] **Step 4: Run the full build, record DESIGN.md, and update screenshot**

Run: `cmd /c build.bat`
Expected: all checks PASS. Write `DESIGN.md` as the durable visual spec: tokens from `Ui.xaml`, 176px `NavRail`, spacing scale, 28px control height, 44/88/144 table columns, hover-popup contract, and component inventory. Regenerate `docs/window.png` from the off-screen window path if available; if not, state why in the final report.

- [ ] **Step 5: No commit**

Leave changes uncommitted on `feature/pc-workbench-ui`.
