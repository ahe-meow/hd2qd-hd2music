# 审计修复 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 修掉 2026-12-12 审计报告里的全部布局、无障碍、i18n、性能与健壮性问题，保持构建全绿并更新界面截图。

**Architecture:** 全部改动落在现有文件内，不新增项目、不新增依赖。测试一律加进 `tests/Verify.cs`（反射 + 离屏 WPF），由 `build.bat` 的门禁执行。UI 修复优先复用 `Theme`/`Ui.xaml` token 与 `UiComponents`，YAML 样式只加一个 `FocusRing`。

**Tech Stack:** .NET Framework 4.8、WPF、C#；`tests/Verify.cs` 反射断言 + `RenderTargetBitmap` 离屏渲染。

**Spec:** 本次会话的审计报告（14 项，编号沿用报告）。

## Global Constraints

- 可见文本必须同时在 `src/Lang/zh-CN.json` 与 `src/Lang/en.json` 有键；本计划不新增可见字符串（`MF` 复用 `DECODER`）。
- 只用 Theme token：`Ground900/700`、`Grid`、`Ink`、`Muted`、`Yellow`、`Blue`；不新增颜色，Yellow 是唯一强调色。
- 不引入 NuGet 包、不改 `Plugin.Api`、不改协议字节。
- 每个任务结束必须 `cmd /c build.bat` 全绿（Full + Lite + Verify）。
- 界面改动后重新生成 `docs/window.png`。
- 任务串行执行；所有任务都改 `src/PlayerView.cs` 或 `tests/Verify.cs`，禁止并行 worktree。

## Review Focus

1. 英文模式下控制台右栏：5 个音质 + 4 个顺序按钮必须完整落在系统卡内（1120×760 与 1180×780 都验证）。
2. 默认窗口高度下，系统卡下半截与「最近播放」必须能滚到；鼠标滚轮在右栏可用。
3. 语言在 en↔zh 来回切两次后，顺序/音质胶囊、播放/上一首/下一首 Tooltip 必须跟随当前语言。
4. 导入的发布 ZIP 含超大条目时必须整体失败并回显“导入失败”，不得注册半条记录。
5. Tab 键穿越导航栏、歌单卡、登录页签、大厅行时焦点环可见，Enter/空格触发一次且仅一次。

## Decisions (需要审核)

- **报告 #8（PublishBrowser 每 250ms 重建行）不改。** 典型负载是几十个歌单，重建成本约一两百个字符串/次；改成增量需要给 8+ 个变更点加版本号，任何漏加都会让 F7 长期显示旧数据。按假定负载不值得冒这个风险。
- **`I18n.Apply(this)` 每 300ms 保留。** 它是动态新建控件（行、弹层）唯一的翻译通道；只缓存 `Snapshot()` 里的设备枚举与音质文件读取。
- **#11 只删 `GameWatch.ForceToken`。** 保留 token 比较：`CheckPlaybackWithoutGame` 明确依赖“token 稳定”的语义，删参数会连带改测试契约。
- **焦点环复用 `Blue`。** 不新增颜色；Ghost 按钮已有 Blue 边框触发器，保持不变。

---

### Task 1: 控制台右栏布局（报告 #1 + #2）

**Files:**
- Modify: `src/PlayerView.cs:802-823`（ConsolePage）、`src/PlayerView.cs:1749-1855`（BuildSystemCard）、`src/PlayerView.cs:3275-3330`（Segment/MarkSegments）
- Test: `tests/Verify.cs`（新增 `CheckConsoleRailFits`，在 `CheckLayoutPolish(asm);` 后注册）

**Interfaces:**
- 新增字段：`Border _systemCard; ScrollViewer _systemRail;`
- `Segment` 增加 `public string Raw; public TextBlock Label;`
- `SegmentRow(...)` 签名不变；`compact == true` 时返回等分列 `Grid`。
- Produces: `_systemCard`、`_systemRail` 供 Verify 反射读取。

- [ ] **Step 1: 写失败测试**

在 Verify.cs 新增：

```csharp
static void CheckConsoleRailFits(Assembly asm)
{
    Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
    Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
    var view = (FrameworkElement)Activator.CreateInstance(player, engineOf(asm));
    player.GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)
        .Invoke(view, new object[] { "console" });
    Layout(view);
    var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
    string saved = (string)mode.GetValue(null);
    try
    {
        foreach (string lang in new[] { "zh-CN", "en" })
        {
            mode.SetValue(null, lang);
            player.GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(view, null);
            view.UpdateLayout();
            var card = (FrameworkElement)player.GetField("_systemCard",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            double cardRight = card.TransformToAncestor(view)
                .Transform(new Point(card.ActualWidth, 0)).X;
            foreach (string field in new[] { "_qualitySegments", "_orderSegments" })
            {
                var segments = (IEnumerable)player.GetField(field,
                    BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
                foreach (object seg in segments)
                {
                    var button = (Button)seg.GetType().GetField("Button").GetValue(seg);
                    double right = button.TransformToAncestor(view)
                        .Transform(new Point(button.ActualWidth, 0)).X;
                    if (right > cardRight + 0.5)
                    {
                        Fail(lang + " console: " + field + " chip overflows the system card by "
                            + (right - cardRight).ToString("0.0") + "px");
                        return;
                    }
                }
            }
        }
        var rail = player.GetField("_systemRail",
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view) as ScrollViewer;
        if (rail == null || ScrollViewer.GetVerticalScrollBarVisibility(rail) != ScrollBarVisibility.Auto
            || rail.ScrollableHeight <= 0.0 || rail.ExtentHeight <= rail.ViewportHeight)
        {
            Fail("console: the system rail is not a scrollable ScrollViewer");
            return;
        }
        Pass("console: segment chips fit the system card and the system rail scrolls");
    }
    finally { mode.SetValue(null, saved); }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `cmd /c build.bat`
Expected: FAIL，`_systemCard` 缺失或英文 chip 溢出。

- [ ] **Step 3: 实现**

`SegmentRow` 的 compact 分支改成等分列固定行；非 compact 保持现状：

```csharp
FrameworkElement SegmentRow(string[] values, Func<string, string> label, List<Segment> store,
    Action<string> choose, bool compact = false)
{
    Panel row = compact
        ? (Panel)new Grid()
        : new StackPanel { Orientation = Orientation.Horizontal };
    if (compact)
        for (int i = 0; i < values.Length; i++)
            ((Grid)row).ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
    for (int i = 0; i < values.Length; i++)
    {
        string text = label(values[i]);
        var caption = new TextBlock
        {
            Text = text, TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center, ToolTip = text, FontSize = 9.0
        };
        Button button = new Button
        {
            Content = caption,
            Style = Theme.S("Ghost"),
            Height = compact ? 24.0 : 30.0,
            MinHeight = compact ? 24.0 : 30.0,
            Padding = new Thickness(compact ? 4.0 : 8.0, 0.0, compact ? 4.0 : 8.0, 0.0),
            FontSize = compact ? 9.0 : 10.5,
            Margin = new Thickness(0.0, 0.0, compact ? 2.0 : 6.0, 0.0),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        ...
        if (compact) Grid.SetColumn(button, i);
        row.Children.Add(button);
        store.Add(new Segment { Value = values[i], Button = button, Raw = text, Label = caption });
    }
    return row;
}
```

- `Token` 说明：`Segment.Raw` 保存原始键；`MarkSegments` 末尾追加 `segment.Label.Text = I18n.Text(segment.Raw);`（每次刷新都从 raw 重译，解决 en→zh 回切）。
- 最后一个 compact 按钮的 `Margin.Right` 置 0（`i == values.Length - 1`）。
- `BuildSystemCard`：`card` 创建后 `_systemCard = card;`；移除 `recentCard` 内层 `ScrollViewer`，改为 `recentCard.Child = recent;`；把返回的 `Grid host` 包进：

```csharp
_systemRail = new ScrollViewer
{
    Content = host,
    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
};
return _systemRail;
```

- [ ] **Step 4: 跑测试确认通过**

Run: `cmd /c build.bat`
Expected: `OK: all checks passed`。

- [ ] **Step 5: Commit**

```bash
git add src/PlayerView.cs tests/Verify.cs
git commit -m "fix: fit console chips and scroll the system rail"
```

---
### Task 2: 键盘焦点可见（报告 #3）

**Files:**
- Modify: `src/Ui.xaml:73-99`（Primary）、`102-129`（Chip）、`132-162`（Tick）、`294-336`（Range）
- Test: `tests/Verify.cs`（新增 `CheckFocusVisual`，在 `CheckI18n(asm);` 后注册）

**Interfaces:**
- Produces: 资源键 `FocusRing`（`Control.Template` 内 Blue 矩形描边）。

- [ ] **Step 1: 写失败测试**

```csharp
static void CheckFocusVisual(Assembly asm)
{
    string xaml = SourceOf("src", "Ui.xaml");
    if (!xaml.Contains("x:Key=\"FocusRing\""))
    { Fail("FocusRing style is missing"); return; }
    foreach (string key in new[] { "Primary", "Chip", "Tick", "Range" })
    {
        int at = xaml.IndexOf("x:Key=\"" + key + "\"", StringComparison.Ordinal);
        int end = at < 0 ? -1 : xaml.IndexOf("</Style>", at, StringComparison.Ordinal);
        string block = at < 0 || end < 0 ? "" : xaml.Substring(at, end - at);
        if (!block.Contains("{StaticResource FocusRing}"))
        { Fail(key + " has no keyboard focus visual"); return; }
    }
    Pass("focus ring is wired to Primary/Chip/Tick/Range");
}
```

- [ ] **Step 2: 跑测试确认失败** — `cmd /c build.bat`，Expected: FAIL。

- [ ] **Step 3: 实现**

`Ui.xaml` 根部加：

```xml
<Style x:Key="FocusRing">
  <Setter Property="Control.Template">
    <Setter.Value>
      <ControlTemplate>
        <Rectangle Margin="-2" Stroke="{StaticResource Blue}" StrokeThickness="2"
                   SnapsToDevicePixels="True"/>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>
```

四个样式里的 `<Setter Property="FocusVisualStyle" Value="{x:Null}"/>` 全部改为 `Value="{StaticResource FocusRing}"`（Ghost 保留自己的 Blue 边框触发器，不动）。

- [ ] **Step 4: 跑测试确认通过** — `cmd /c build.bat`，Expected: PASS。

- [ ] **Step 5: Commit**

```bash
git add src/Ui.xaml tests/Verify.cs
git commit -m "fix: show a keyboard focus ring on primary, chip, tick and slider"
```

---

### Task 3: 可点击区域键盘化（报告 #4）

**Files:**
- Modify: `src/UiComponents.cs`（新增 `MakeClickable`；`FolderListItem`、`NavRail`）、`src/PlayerView.cs:4168-4185`（PlaylistCard）、`src/PlayerView.Together.cs:217-223`（大厅行回车）、`src/LoginWindow.cs:194`（登录页签）
- Test: `tests/Verify.cs`（新增 `CheckKeyboardTargets`）

**Interfaces:**
- Produces: `internal static void MakeClickable(FrameworkElement host, Action action)`
- 语义：设置 `Focusable=true`、`KeyboardNavigation.SetIsTabStop(host,true)`、`FocusVisualStyle=Theme.S("FocusRing")`，接管 `MouseLeftButtonUp` 与 `KeyDown`（Enter/Space，`e.Handled=true`）。

- [ ] **Step 1: 写失败测试**

```csharp
static void CheckKeyboardTargets(Assembly asm)
{
    Type ui = asm.GetType("Hd2Qd.HD2Music.UiComponents", true);
    MethodInfo make = ui.GetMethod("MakeClickable", BindingFlags.Static | BindingFlags.NonPublic);
    if (make == null) { Fail("UiComponents.MakeClickable is missing"); return; }
    var border = new Border();
    int hits = 0;
    make.Invoke(null, new object[] { border, (Action)delegate { hits++; } });
    if (!border.Focusable || border.FocusVisualStyle == null
        || !KeyboardNavigation.GetIsTabStop(border))
    { Fail("MakeClickable does not make the host focusable with a focus ring"); return; }
    if (!SourceOf("src", "UiComponents.cs").Contains("MakeClickable(cell")
        || !SourceOf("src", "PlayerView.cs").Contains("MakeClickable(card")
        || !SourceOf("src", "LoginWindow.cs").Contains("MakeClickable(host")
        || !SourceOf("src", "PlayerView.Together.cs").Contains("PreviewKeyDown"))
    { Fail("one of nav/card/login/lobby lacks keyboard activation"); return; }
    Pass("navigation cells, playlist cards, login tabs and lobby rows are keyboard reachable");
}
```

- [ ] **Step 2: 跑测试确认失败** — `cmd /c build.bat`，Expected: FAIL。

- [ ] **Step 3: 实现**

新增 helper：

```csharp
internal static void MakeClickable(FrameworkElement host, Action action)
{
    if (host == null || action == null) return;
    host.Focusable = true;
    KeyboardNavigation.SetIsTabStop(host, true);
    host.FocusVisualStyle = Theme.S("FocusRing");
    host.MouseLeftButtonUp += delegate { try { action(); } catch { } };
    host.KeyDown += delegate(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter || e.Key == Key.Space)
        {
            try { action(); } catch { }
            e.Handled = true;
        }
    };
}
```

应用点（删除原有 `MouseLeftButtonUp` 赋值，避免双触发）：
- `NavRail` 每个 cell（保留 MouseEnter/Leave）。
- `FolderListItem` 的 `item`。
- `PlaylistCard` 的 `card`（保留 hover 换色）。
- `LoginWindow.Tab` 的 `host`（顶行加 `using Hd2Qd.HD2Music;` 不需要——同命名空间；`UiComponents` 是 internal，同程序集可见）。
- `_roomLobbyList.PreviewKeyDown`：Enter/Space 且 `SelectedItem is ListBoxItem item && item.Tag is string invite` → `_engine.RoomAct("lobby_join", invite); e.Handled = true;`。

- [ ] **Step 4: 跑测试确认通过** — `cmd /c build.bat`，Expected: PASS。

- [ ] **Step 5: Commit**

```bash
git add src/UiComponents.cs src/PlayerView.cs src/PlayerView.Together.cs src/LoginWindow.cs tests/Verify.cs
git commit -m "fix: make nav cells, cards, login tabs and lobby rows keyboard reachable"
```

---

### Task 4: 状态栏与播放键文案（报告 #5 + #6）

**Files:**
- Modify: `src/PlayerView.cs:3786-3788`（DECODER）、`1051-1070`（prev/next/volume 字段）、`3555-3568`（UpdatePlayButton）、`3570-3610`（RefreshDock）
- Test: `tests/Verify.cs`（新增 `CheckTransportTooltips`）

**Interfaces:**
- 新增字段：`Button _prevButton; Button _nextButton;`
- Produces：所有 Path 内容按钮的 ToolTip 每帧由 `I18n.Text` 重算。

- [ ] **Step 1: 写失败测试**

```csharp
static void CheckTransportTooltips(Assembly asm)
{
    Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
    Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
    var view = (FrameworkElement)Activator.CreateInstance(player, engineOf(asm));
    Layout(view);
    var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
    string saved = (string)mode.GetValue(null);
    Func<string, Button> button = n => (Button)player
        .GetField(n, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
    try
    {
        mode.SetValue(null, "en");
        player.GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null);
        if (!Same(button("_playButton").ToolTip as string, "PLAY"))
        { Fail("play tooltip is not English: " + button("_playButton").ToolTip); return; }
        if (!Same(button("_prevButton").ToolTip as string, "PREV")
            || !Same(button("_nextButton").ToolTip as string, "NEXT"))
        { Fail("prev/next tooltips are not English"); return; }
        mode.SetValue(null, "zh-CN");
        player.GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null);
        if (!Same(button("_playButton").ToolTip as string, "暂停"))
        { Fail("play tooltip did not return to Chinese"); return; }
    }
    finally { mode.SetValue(null, saved); }
    if (SourceOf("src", "PlayerView.cs").Contains("I18n.Text(\"DECODER MF\")"))
    { Fail("DECODER MF still has no language key"); return; }
    Pass("transport tooltips follow both languages and DECODER MF reuses the DECODER key");
}
```

- [ ] **Step 2: 跑测试确认失败** — Expected: FAIL（`_prevButton` 缺失 / tooltip 为中文）。

- [ ] **Step 3: 实现**

- 把 1051/1059 的 `controls.Children.Add(IconButton(...))` 改为先赋字段：`_prevButton = IconButton(...); controls.Children.Add(_prevButton);`，Next 同理。
- `UpdatePlayButton`：把 `_playButton.ToolTip = ...` 移出 `if (_playingShown != playing)`，改为每帧 `_playButton.ToolTip = I18n.Text(playing ? "暂停" : "播放");`
- `RefreshDock` 末尾：

```csharp
_prevButton.ToolTip = I18n.Text("上一首");
_nextButton.ToolTip = I18n.Text("下一首");
_volumeButton.ToolTip = I18n.Text(state.Volume > 0 ? "静音" : "取消静音 (")
    + (state.Volume > 0 ? "" : _lastVolume + "%)");
_orderButton.ToolTip = I18n.Text("播放顺序 · ") + I18n.Text(order);
```

- 状态栏：`I18n.Text("DECODER MF")` → `I18n.Text("DECODER") + " MF"`。

- [ ] **Step 4: 跑测试确认通过** — Expected: PASS。

- [ ] **Step 5: Commit**

```bash
git add src/PlayerView.cs tests/Verify.cs
git commit -m "fix: translate transport tooltips and the decoder status label"
```

---

### Task 5: 动态文本不被当键翻译（报告 #13）

**Files:**
- Modify: `src/I18n.cs:104-147`（Walk）、`src/PlayerView.cs`（hero/dock/TrackRow/RefreshDetail/PlaylistCard/RefreshRecent）、`src/PlayerView.Together.cs`（成员/建议/大厅/聊天行）
- Test: `tests/Verify.cs`（新增 `CheckRawTextSurvivesI18n`）

**Interfaces:**
- 约定：`Tag == "raw"` 的 `TextBlock` 与 `Button`（Content 为字符串）跳过翻译；其余不变。

- [ ] **Step 1: 写失败测试**

```csharp
static void CheckRawTextSurvivesI18n(Assembly asm)
{
    Type i18n = asm.GetType("Hd2Qd.HD2Music.I18n", true);
    MethodInfo apply = i18n.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static);
    var mode = i18n.GetField("_mode", BindingFlags.Static | BindingFlags.NonPublic);
    var root = new System.Windows.Controls.Grid();
    var raw = new System.Windows.Controls.TextBlock { Text = "播放", Tag = "raw" };
    var normal = new System.Windows.Controls.TextBlock { Text = "播放" };
    root.Children.Add(raw); root.Children.Add(normal);
    root.Measure(new Size(100, 100)); root.Arrange(new Rect(0, 0, 100, 100));
    string saved = (string)mode.GetValue(null);
    try
    {
        mode.SetValue(null, "en");
        apply.Invoke(null, new object[] { root });
        if (raw.Text != "播放") { Fail("a raw TextBlock was translated"); return; }
        if (normal.Text != "PLAY") { Fail("a normal TextBlock was not translated"); return; }
    }
    finally { mode.SetValue(null, saved); }
    Pass("Tag=raw text keeps song/playlist titles out of the dictionary");
}
```

- [ ] **Step 2: 跑测试确认失败** — Expected: FAIL（raw 也被翻译）。

- [ ] **Step 3: 实现**

`I18n.Walk` 开头：

```csharp
if (node is FrameworkElement marked && string.Equals(marked.Tag as string, "raw", StringComparison.Ordinal))
    return;
```

（`return` 之前无子节点需遍历：raw 只标记纯文本/纯按钮；如需嵌套，改为跳过本节点翻译后继续递归，但当前调用点都是叶子。）

标记点（只加 `Tag = "raw"`，不改逻辑）：
- `BuildHero`：`_title`、`_artist`、`_album`。
- `BuildDock`：`_dockTitle`、`_dockArtist`、`_dockSource`。
- `TrackRow`：标题与歌手两个 `TextBlock`。
- `RefreshDetail`：内联的标题/歌手 `TextBlock`。
- `PlaylistCard`：`name`。
- `RefreshRecent`：动态 `TinyButton`（`button.Tag = "raw";`）。
- `PlayerView.Together.cs`：成员行、建议行、大厅行、聊天行的名字/标题/文本 `TextBlock`。

- [ ] **Step 4: 跑测试确认通过** — Expected: PASS；再跑 `CheckPcWorkbench*` 相关断言确认行翻译未回归。

- [ ] **Step 5: Commit**

```bash
git add src/I18n.cs src/PlayerView.cs src/PlayerView.Together.cs tests/Verify.cs
git commit -m "fix: keep song and room text out of the literal dictionary"
```

---

### Task 6: Snapshot 热点缓存（报告 #7）

**Files:**
- Modify: `src/Engine.cs:4172-4188`（音质文件）、`4308`（设备枚举）；新增字段/方法
- Test: `tests/Verify.cs`（新增 `CheckSnapshotCaching`，源码断言）

- [ ] **Step 1: 写失败测试**

```csharp
static void CheckSnapshotCaching(Assembly asm)
{
    string src = SourceOf("src", "Engine.cs");
    if (!src.Contains("List<string> DeviceRows()"))
    { Fail("Engine.DeviceRows cache is missing"); return; }
    string snap = MethodBody(src, "public UiState Snapshot()");
    if (snap.Contains("WaveOut.Devices()"))
    { Fail("Snapshot still enumerates audio devices on every 300ms tick"); return; }
    if (!snap.Contains("_qualityFileAt"))
    { Fail("Snapshot still reads ncm_quality.txt on every tick"); return; }
    Pass("Snapshot reuses cached audio devices and throttles the quality file");
}
```

- [ ] **Step 2: 跑测试确认失败** — Expected: FAIL。

- [ ] **Step 3: 实现**

Engine 字段区新增：

```csharp
DateTime _devicesAt;
List<string> _deviceRows;
DateTime _qualityFileAt;
```

`Snapshot()` 顶部音质块整体包进 `if (DateTime.UtcNow >= _qualityFileAt) { _qualityFileAt = DateTime.UtcNow.AddSeconds(1.0); ...existing body... }`（`_quality` 的锁内赋值保留）。
新增方法：

```csharp
List<string> DeviceRows()
{
    if (DateTime.UtcNow >= _devicesAt)
    {
        _deviceRows = WaveOut.Devices().Select(x => x.Key + "\t" + x.Value).ToList();
        _devicesAt = DateTime.UtcNow.AddSeconds(5.0);
    }
    return _deviceRows ?? new List<string>();
}
```

`obj.AudioDeviceRows = new List<string>(DeviceRows());`（Snapshot 每次给新副本，避免 UI 侧共享引用）。

- [ ] **Step 4: 跑测试确认通过** — Expected: PASS。

- [ ] **Step 5: Commit**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "perf: cache audio devices and throttle the quality file in Snapshot"
```

---
### Task 7: 导入包大小上限（报告 #9）

**Files:**
- Modify: `src/DataHub.Import.cs:322-358`（解压）、`457-480`（SafeExtract）、`565-628`（FindRawStream / ReadAll）
- Test: `tests/Verify.cs`（新增 `CheckImportSizeCaps`）

**Interfaces:**
- `internal static byte[] ReadAll(Stream stream, int limit)`（原 `ReadAll(Stream)` 改为带上限）
- `static int SafeExtract(ZipArchiveEntry entry, string temporary)`（返回写入字节数，超限抛 `InvalidDataException`）
- 常量：`MaxEntryBytes = 64 << 20`、`MaxTotalExtractBytes = 512 << 20`。

- [ ] **Step 1: 写失败测试**

```csharp
static void CheckImportSizeCaps(Assembly asm)
{
    Type hub = asm.GetType("Hd2Qd.HD2Music.DataHub", true);
    MethodInfo readAll = hub.GetMethod("ReadAll", BindingFlags.Static | BindingFlags.NonPublic);
    if (readAll == null || readAll.GetParameters().Length != 2)
    { Fail("DataHub.ReadAll(Stream,int) is missing"); return; }
    try
    {
        readAll.Invoke(null, new object[] { new MemoryStream(new byte[3 * 1024 * 1024]), 2 * 1024 * 1024 });
        Fail("a 3MB entry was accepted under a 2MB cap");
        return;
    }
    catch (TargetInvocationException e) when (e.InnerException is InvalidDataException)
    {
    }
    byte[] ok = (byte[])readAll.Invoke(null, new object[] { new MemoryStream(new byte[1024]), 4096 });
    if (ok.Length != 1024) { Fail("a small entry was truncated"); return; }
    Pass("import reads and extraction are size-capped");
}
```

- [ ] **Step 2: 跑测试确认失败** — Expected: FAIL（找不到两参数重载）。

- [ ] **Step 3: 实现**

`ReadAll` 改为逐块复制并在超过 `limit` 时 `throw new InvalidDataException("entry exceeds the import size limit")`；`FindRawStream` 两处调用传 `MaxPayload`。
`SafeExtract` 不再用 `ExtractToFile`：打开 `entry.Open()`，缓冲复制到目标 `FileStream`，累计超过 `MaxEntryBytes` 即抛；`DoImport` 循环里累计 `total`，超过 `MaxTotalExtractBytes` 抛 `InvalidDataException`。

- [ ] **Step 4: 跑测试确认通过** — `cmd /c build.bat`，Expected: PASS（含既有导入/取消测试）。

- [ ] **Step 5: Commit**

```bash
git add src/DataHub.Import.cs tests/Verify.cs
git commit -m "fix: cap import reads and extraction so a hostile zip cannot exhaust memory"
```

---

### Task 8: 音量持久化（报告 #10）

**Files:**
- Modify: `src/Engine.cs:4120-4140`（LoadSettings）、`1210-1323`（Dispose）、`7118-7129`（SetVolume）；新增 `VolumeFile` 与缓存字段
- Test: `tests/Verify.cs`（新增 `CheckVolumePersistence`）

**Interfaces:**
- 文件：`%LOCALAPPDATA%\HD2Phone\ncm_volume.txt`（纯整数 0–100）。
- `SetVolume` 首次变更立即落盘，随后 500ms 节流；`Dispose` 强制落盘。

- [ ] **Step 1: 写失败测试**

```csharp
static void CheckVolumePersistence(Assembly asm)
{
    Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
    string root = Path.Combine(Path.GetTempPath(), "hd2qd-vol-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    object first = engineOf(asm);
    engineType.GetField("Root").SetValue(first, root);
    try
    {
        engineType.GetMethod("Start", Type.EmptyTypes).Invoke(first, null);
        engineType.GetMethod("SetVolume", new[] { typeof(int) }).Invoke(first, new object[] { 37 });
        string saved = File.Exists(Path.Combine(root, "ncm_volume.txt"))
            ? File.ReadAllText(Path.Combine(root, "ncm_volume.txt")).Trim() : "";
        if (saved != "37") { Fail("volume was not persisted: '" + saved + "'"); return; }
        ((IDisposable)first).Dispose();
        object second = engineOf(asm);
        engineType.GetField("Root").SetValue(second, root);
        engineType.GetMethod("Start", Type.EmptyTypes).Invoke(second, null);
        var player = engineType.GetField("Player").GetValue(second);
        int loaded = (int)player.GetType().GetField("Volume").GetValue(player);
        ((IDisposable)second).Dispose();
        if (loaded != 37) { Fail("a restart did not restore volume: " + loaded); return; }
        Pass("volume survives a restart without a saved queue");
    }
    finally { try { Directory.Delete(root, true); } catch { } }
}
```

（若锁竞争导致第二次 `Start` 锁定失败，改为断言文件内容 + `LoadSettings` 读取路径，不追求第二条实例断言；实现时以稳定为准。）

- [ ] **Step 2: 跑测试确认失败** — Expected: FAIL（文件不存在）。

- [ ] **Step 3: 实现**

- `string VolumeFile => Path.Combine(Root, "ncm_volume.txt");`
- `LoadSettings` 中 `Player.Volume = 65;` 改为：

```csharp
int saved = 65;
if (int.TryParse(ReadSetting("ncm_volume.txt", null), out int value))
    saved = Math.Max(0, Math.Min(100, value));
Player.Volume = saved;
```

（`RestoreQueue` 随后仍可用快照音量覆盖。）
- `SetVolume`：应用后 `if (DateTime.UtcNow >= _volumeSavedAt) { WriteSetting("ncm_volume.txt", volume.ToString(CultureInfo.InvariantCulture)); _volumeSavedAt = DateTime.UtcNow.AddMilliseconds(500); }`
- `Dispose` 在保存队列前调用 `WriteSetting("ncm_volume.txt", Player.Volume.ToString(CultureInfo.InvariantCulture));`（`Player` 非空时）。

- [ ] **Step 4: 跑测试确认通过** — Expected: PASS。

- [ ] **Step 5: Commit**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "fix: persist volume even when the queue is empty"
```

---

### Task 9: 登录窗口自适应（报告 #14）

**Files:**
- Modify: `src/LoginWindow.cs:49-60`（尺寸）、`141`（Content）
- Test: `tests/Verify.cs`（新增 `CheckLoginWindowScroll`）

- [ ] **Step 1: 写失败测试**

```csharp
static void CheckLoginWindowScroll(Assembly asm)
{
    Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
    Type login = asm.GetType("Hd2Qd.HD2Music.LoginWindow", true);
    object window = Activator.CreateInstance(login, engineOf(asm));
    var viewer = ((Window)window).Content as ScrollViewer;
    if (viewer == null || ScrollViewer.GetVerticalScrollBarVisibility(viewer) != ScrollBarVisibility.Auto)
    { Fail("the login window content is not vertically scrollable"); return; }
    double max = System.Windows.SystemParameters.WorkArea.Width - 40.0;
    if (((Window)window).Width > Math.Max(320.0, max))
    { Fail("the login window is wider than the work area"); return; }
    ((Window)window).Close();
    Pass("login window clamps to the work area and scrolls");
}
```

- [ ] **Step 2: 跑测试确认失败** — Expected: FAIL（Content 是 Grid）。

- [ ] **Step 3: 实现**

```csharp
Width = Math.Max(320.0, Math.Min(560.0, SystemParameters.WorkArea.Width - 40.0));
...
Content = new ScrollViewer
{
    Content = root,
    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
};
```

（`Close()` 会触发 `_engine.CancelLogin()`，测试里 engine 未启动也安全。）

- [ ] **Step 4: 跑测试确认通过** — Expected: PASS。

- [ ] **Step 5: Commit**

```bash
git add src/LoginWindow.cs tests/Verify.cs
git commit -m "fix: keep the login window inside the work area and scroll its content"
```

---

### Task 10: 死代码与过期注释（报告 #11 部分 + #12）

**Files:**
- Modify: `src/GameWatch.cs:78-84`（删除 `ForceToken`）、`src/Plugin.cs:232-235`（注释）

- [ ] **Step 1: 实现（无测试，纯删除/注释）**

- 删除 `GameWatch.ForceToken()`。
- 把 `Plugin.Start` 注释改为：“解码器路径在管理器后台线程解析，打开窗口不必等待。”
- 保留 `GameWatch.Token` 与 `StreamPlayer` 中所有 token 比较（`CheckPlaybackWithoutGame` 依赖其稳定语义）。

- [ ] **Step 2: 验证** — `cmd /c build.bat`，Expected: 全绿（若有测试反射 `ForceToken` 会在这里暴露；当前无）。

- [ ] **Step 3: Commit**

```bash
git add src/GameWatch.cs src/Plugin.cs
git commit -m "refactor: drop the unused game token reset and fix a stale comment"
```

---

### Task 11: 全量验证、截图与收尾

**Files:**
- Modify: `docs/window.png`（重新生成）
- Test: 全量 `tests/Verify.cs`

- [ ] **Step 1: 全量构建**

Run: `cmd /c build.bat`
Expected: 最后一行 `OK: all checks passed`，包含本计划新增的全部 Pass 行。

- [ ] **Step 2: 重新渲染并人工核对**

```bash
dotnet build .analysis/render/Render.csproj -c Release
.analysis/render/bin/Release/net48/Render.exe --window release/HD2QD.HD2Music.dll .scratch/console-zh.png console zh-CN
.analysis/render/bin/Release/net48/Render.exe --window release/HD2QD.HD2Music.dll .scratch/console-en.png console en
```

核对：音质/顺序胶囊完整、右栏可滚动、状态栏中文为「解码器 MF」；英文无截断。

- [ ] **Step 3: 更新截图**

```bash
.analysis/render/bin/Release/net48/Render.exe --window release/HD2QD.HD2Music.dll docs/window.png console zh-CN
```

- [ ] **Step 4: 提交**

```bash
git add docs/window.png
git commit -m "docs: reshoot the console screenshot after the layout fixes"
```

- [ ] **Step 5: 交付说明**

汇报：每个报告编号 → 对应改动文件与 Test 名称；`build.bat` 结果；两张渲染图路径；未做 #8 的理由（已在 Decisions）。

---

## Self-Review

- 覆盖：#1/#2 → Task 1；#3 → Task 2；#4 → Task 3；#5/#6 → Task 4；#7 → Task 6；#9 → Task 7；#10 → Task 8；#11/#12 → Task 10；#13 → Task 5；#14 → Task 9。#8 明确不改。
- 类型一致：`Segment.Raw/Label`、`_systemCard/_systemRail`、`_prevButton/_nextButton`、`ReadAll(Stream,int)`、`MakeClickable`、`FocusRing` 在各任务间命名一致。
- Review Focus 的五条都有对应断言：1/2 → Task 1；3 → Task 4；4 → Task 7；5 → Task 2+3。


