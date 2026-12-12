# Mod 栏三态与安装引导（短设计）

日期：2026-12-12

## 意图

状态栏第 6 栏现在只能区分“Mod未安装 / 游戏启动中 / 版本未知”。玩家看到 Mod 没装、没启用或没部署时，不知道下一步去哪。新栏要把三种状态拆开、用黄色高亮，并把“未安装”的玩家直接带到设置里的原模块网盘入口；启用和部署不替玩家执行，只给出明确提示。

## 目标

- 第 6 栏按优先级显示：`Mod未安装`、`Mod未启用`、`Mod未部署`、`游戏未启动`、`游戏启动中`、`Mod <版本>`、`Mod版本未知，点击导入发布文件`。
- 三个 Mod 状态黄色、手型、可点击；其余状态保持现有灰色/行为。
- 点击 `Mod未安装`：打开设置侧边栏，滚到 `ABOUT`，`原模块网盘` 按钮闪烁 1 秒。
- 点击 `Mod未启用`：提示“请在管理器库页中启用 HD2 Music”，不导航、不自动启用。
- 点击 `Mod未部署`：提示“请在管理器部署页执行部署”，不导航、不自动部署。
- 不打包、不下载、不搜索、不复制任何 mod 文件；插件不写管理器库，不调用 `hd2qd enable/deploy`。
- 中英文文案齐全；Verify 覆盖状态优先级、外观和点击动作。

## 非目标 / 反目标

- 不自动安装、启用或部署 mod。
- 不反射管理器私有方法，不切换管理器页面，不模拟 UI 点击。
- 不改握手、解锁头、DataHub 交付、部署记录或管理器库结构。
- 不改现有 `ModInstalled` 的磁盘语义；它继续用于诊断与旧状态兜底。

## 判定来源

- 管理器库：读 `<home>/library.json`（`home` 来自 `host["home"]`，回退 `%USERPROFILE%\.hd2-mod-cli`）。按 manifest Guid `a637fa9f-91d8-5679-9920-f91ddb963def` 找条目；先匹配名称/路径含 `HD2 Music`，找不到再读库条目的 `manifest.json` 找 Guid。条目不存在 = 未安装；条目 `enabled == false` = 未启用。
- 已部署：读管理器 `deployed.json`，只认 `src` 位于该 mod 库目录下、且对应游戏文件仍存在的记录。不能只看 `<game>\data\9ba626afa44a3aa3.patch_*`：这个前缀是原档案哈希，多个 mod 都会生成同名 patch，会把别人的部署误判成本 mod 已部署。
- 库文件读失败时 `ModManagerKnown = false`，回退到现有磁盘优先状态，避免误报“未安装”。

## 优先级

1. 导入进行中：保持现有进度文案。
2. 管理器状态已知且未安装 → `Mod未安装`（黄色，点击引导网盘）。
3. 管理器状态已知且未启用 → `Mod未启用`（黄色，点击提示）。
4. 管理器状态已知且未部署 → `Mod未部署`（黄色，点击提示）。
5. 管理器状态未知 → 按现有顺序：`游戏未启动` → 磁盘 `Mod未安装` → `游戏启动中` → 版本 → 未知。
6. 管理器状态已知且已启用、已部署 → 按现有顺序继续游戏/握手/版本判断。

## 实现位置

- `src/DataHub.cs`：新增 1 秒节流的库/部署扫描，暴露 `ModManagerKnown`、`ModInLibrary`、`ModEnabled`、`ModDeployed`；不替换现有 `ModInstalled`。
- `src/UiState.cs`：新增上述四个布尔字段。
- `src/Engine.cs`：`Snapshot()` 复制四个字段。
- `src/PlayerView.cs`：
  - `ModStatusKey` 插入三态优先级；管理器未知时保持旧逻辑。
  - `ModStatusVisual` 为三个可点击状态返回 Yellow + Hand + ToolTip；旧兜底 `Mod未安装` 仍为灰色。
  - 新增纯函数 `ModStatusAction(UiState)` 返回 `None / Import / AboutCloudDrive / EnableHint / DeployHint`，点击处理只做分派，Verify 可直接断言。
  - `BuildSettingsSheet` 保存 `ScrollViewer`、`ABOUT` 锚点和 `原模块网盘` 按钮引用；`AboutCloudDrive` 动作调用 `OpenSheet()`，测量 ABOUT 相对滚动区的位置后 `ScrollToVerticalOffset`，并做一次 3 秒闪烁：按钮透明度 1.5 秒往返回原，同时边框从 `Theme.Yellow` 闪回 `Theme.Grid`，只动 `Opacity` 和 `BorderBrush`，不设置 `IsHitTestVisible`，按钮全程可点。
  - `EnableHint` / `DeployHint` 用 `host["tell"]` 提示；没有 `tell` 时用 `MessageBox` 兜底。
- `src/Lang/zh-CN.json`、`src/Lang/en.json`：新增 `Mod未启用`、`Mod未部署`、三个 ToolTip 和两条提示句。
- `tests/Verify.cs`：更新状态用例与外观断言；新增 `ModStatusAction` 用例；断言新双语键存在。

## 外观

- 三个可点击状态：`Theme.Yellow`、`Cursors.Hand`、与状态对应的 ToolTip。
- 闪烁只作用于按钮透明度，不新增颜色；Yellow 仍是唯一强调色。
- 设置侧栏、ABOUT 区块、按钮顺序与现有版式不变。

## 验证

- `cmd /c build.bat` 全绿。
- Verify 断言：三态优先级、管理器未知回退、三个动作分派、中英文键齐全。
- 人工：分别构造“库中删除 / 禁用 / 删除游戏 patch”三种状态，各点一次；确认 About 滚动与 1 秒闪烁、两条提示文案、游戏未启动时仍显示三态。
