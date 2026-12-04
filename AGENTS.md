# AGENTS.md — HD2 Music 插件

本文件是给后续接手者的硬约束。与 `docs/` 里的设计文档冲突时，以这里为准。

## 1. 双语是硬约束，不是装饰

- 任何**可见文本**都必须能随语言切换：`src/Lang/zh-CN.json` 与 `src/Lang/en.json` 必须同时存在同一个键。
- 约定：代码里写**英文原样**作为键（如 `SectionLabel("TOGETHER / LOBBY")`、`GhostButton("Create room", …)`）或中文原样作键，二者都行；但**必须**在两个语言文件里都有条目，否则中文模式下会漏英文、英文模式下会漏中文。
- 标签页（`Tab("together", "TOGETHER", …)`）、区块标题（`SectionLabel`）、按钮（`Button.Content`）、复选框（`CheckBox.Content`）、输入框占位（`TextBox.Tag`）、提示（`ToolTip`）全部走 `I18n.Apply()` 的视觉树遍历，因此它们必须是**能被 `Words.Get` 命中的字符串**，不要拼接后再翻译。
- 新增界面后自检：`grep` 新文件里的中文字面量，逐个确认 `en.json` 有键；再用中文/英文各开一次窗口看有没有残留。
- 已有键示例：`"CONSOLE": "控制台"`、`"RADIO / PODCAST": "电台 / 播客"`、`"SETTINGS": "设置"`。

## 2. 版式与容器

- 只用 `Theme` / `Ui.xaml` 的 token：`Ground900/700`、`Grid`、`Ink`、`Muted`、`Yellow`、`Blue`；字体 `Ui`（Bahnschrift + 雅黑）与 `Mono`（Cascadia Mono）。**不新增颜色**，Yellow 是唯一强调色。
- 数字、时间、计数一律 `Mono` 等宽；区块标题一律 `SectionLabel`（6×6 黄方块 + Mono 9 SemiBold）。
- **动作按钮属于它操作的容器**：列表的刷新/翻页放在该列表所在卡片的页头里，不要放到卡片外的页面页头。页面级页头只放这一页的 `SectionLabel` 与该页整体动作。
- **空态文本按"它所在的容器"居中**。如果一个页面是"主区 + 右侧卡片"的两列结构，空态属于主区，就只在主区居中；若希望跨整页居中，就不要用两列残余宽度承载它——改成整页宽的单卡片（`TOGETHER` 的空大厅就是这样处理的）。
- **同一行的控件同高、同基线、同间距**：输入框与按钮统一用一个常量高度（当前 `RoomBarHeight = 28`），间距 8，`VerticalAlignment = Center`；不要混用 `GhostButton()` 的 30 与手写 36。
- **输入框样式由插件自己的 `Ui.xaml` 提供**：管理器也定义了 `Input`，`Theme.S("Input")` 必须返回插件副本，否则占位符与光标的起点会再次错位。
- **一行放不下就合并，不要换行**：功能重复的动作合并成一个（如「加入房间」+「粘贴并加入」= 悬停下拉的分裂按钮），避免为了多一个按钮再占一行。
- 行高、列宽、内距沿用同类页面：队列行 46、房间队列行 34、卡片内距 12–14、页边距 `18,16,18,14`。
- **并排卡片必须同高对齐**：共享相同的上下外距、完整描边和内距；只画一侧描边会在深色背景上像缺边。
- **长列表一律垂直滚动，不做翻页**：禁用 ListBox 的水平滚动条，避免两条滚动条交叉出白块。次要文字在星号列里 `CharacterEllipsis` 截断，完整值放 320px 宽、自动换行的 tooltip。tooltip 必须显式使用插件的 `Tip` 样式，不能依赖宿主的默认白底。
- **复合动作自带右间距**：`SplitActionButton` 在普通 StackPanel 中保留 8px 右间距；`InputActionRow` 会覆盖它，保证输入行不会变成双倍间距。

## 3. 数据与状态

- 一个状态源：`RoomView`（房间） / `UiState`（播放）。界面只读快照，不缓存第二份。
- 列表每页加载后由 Engine 排序：界面只下发排序意图（`SetPodcastSort`），只读快照，绝不另存一份排好序的副本。
- 电台节目每页取 20 条，首次读第一页，列表滚动到底部再读下一页；接口返回的 `publishTime` 为空，发布时间必须回退到 `createTime`，默认按时间升序。节目请求之间至少间隔 1000ms 并允许一次重试；快速切换频道时，过期 serial/channel 的请求不得发出、失败不得写状态栏，也不得覆盖当前列表。plain 端点在短时突发后返回 405，`weapi` 回退必须与上游加密结果一致（`Weapi.RsaEncrypt` 有固定向量断言），不能让回退变成非 JSON 错误。
- 助手占锁时走 `MirrorHelper` + `MirrorRoom`，插件端**只读**，不发起网络、不写状态文件。
- 状态栏第 6 栏的“游戏启动中”必须在**心跳未刷新且当前 pid 没有握手回显**时才出现；握过手但版本未知要走黄色可点击的“Mod版本未知，点击导入发布文件”，导入口不能被心跳挡住。
- 未知 session 只回显 ready、不写 data.dat，也不得用插件缓存里的旧构建载荷作答；已知 session 才能按钉住的摘要改写解锁头并交付。导入成功后必须让同一请求重新交付，不能等壳自己改文本。
- 握手成功后壳会停止重写 `start.dat`；请求变旧只能清 `_session`，不能清掉仍对当前 pid 有效的 `ModVersion`，否则状态栏会把正常游戏误报成未知版本。
- 命令解析器只有一份：mod 的 `together …` 与插件页面的点击都必须落到 `Engine.RoomAct`。

## 4. 提交前

- `cmd /c build.bat` 必须 Full + Lite + Verify 全绿；界面改动要重拍/更新 `docs/window.png`，或明确说明为何没有。
- 版本号同时改两处：`src/HD2QD.HD2Music.csproj` 与 `src/PlayerView.cs` 的状态栏版本串。
- 安装到 `~/.hd2-mod-cli/plugins/` 前先备份旧 DLL 到 `~/.hd2-mod-cli/backup/<日期>/`。

## 5. 发版说明

- **每次发版必须先写中英文变更说明，给用户预览并得到确认后，才能推送 tag / 触发 Release。** 不要先用 `--generate-notes` 自动正文当作最终说明。
- 发版说明必须是**用户能感知的变更**：按“兼容性 / 新功能 / 修复 / 稳定性 / 验证”分组；内部重构只在影响用户时才写。
- 中文与英文都要是完整说明，不是逐句机翻。术语保持一致：`握手`、`解锁头`、`状态栏`、`在线助手`、`原模块网盘` / `handshake`、`unlock header`、`status bar`、`online helper`、`mod cloud drive`。
- 必须写明验证依据：`cmd /c build.bat` 是否全绿；握手/导入/关键状态是否有实测或 Verify 断言。
- Release 正文使用审批后的说明替换工作流自动生成的 notes；DLL 只能由 GitHub Actions 构建并带 provenance，不手动上传本地 DLL。
- 发版完成后要核对：Release 正文、附件名/大小、标签、工作流状态、本地安装 DLL 与发布构建是否一致。
