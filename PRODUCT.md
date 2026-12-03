# Product

<!-- impeccable:product-schema 1 -->

## Platform

adaptive

> This plugin is Windows-only WPF. `adaptive` is the closest supported Impeccable value because
> the interface renders with the host manager's theme tokens and adapts to that frame; it is not
> a cross-platform product.

## Users

HD2QD（HD2 Mod Quick Deploy）管理器里的 Helldivers 2 玩家：安装插件后用管理器窗口或游戏内 F7 听歌、看歌词、管理歌单，并与好友一起听。次要读者是后续接手代码、跟进上游 1.3.x 的维护者。

## Product Purpose

把 127_MU 的 HD2 Music（网易云音乐 Mod + 在线助手）移植进 HD2QD 管理器，让玩家不依赖官方助手进程也能播放、搜索、管理队列、显示歌词和一起听。成功意味着：管理器内播放稳定，游戏内 F7 与歌词协议兼容，并且离线场景仍然可用。

## Positioning

与上游最大的差异是“离线优先”：播放、创建/加入房间、房主改名都不依赖游戏进程或 Mod 握手；助手占用锁时插件只读镜像。视觉与协议仍跟随上游 1.3.x，但刻意保留上述差异，不为了对齐而移除。

## Operating Context

- 运行在 Windows 桌面，由 HD2QD 管理器加载为 `HD2QD.HD2Music.dll`（.NET Framework 4.8 WPF）。
- 与游戏侧 HD2 Music Mod 通过 `%LOCALAPPDATA%\HD2Phone\` 下的握手/状态/命令文件协作；也可完全离线运行。
- 音频解码默认 Windows Media Foundation，可选外置 ffmpeg 兜底。
- 支持二维码、短信、Cookie 登录网易云；无登录时仍可播放本地音乐。
- 发布走 `hd2qd-plugins` 社区插件的单 DLL 规则：GitHub Actions 构建 + provenance，不内嵌其他 exe/dll。

## Capabilities and Constraints

已确认能力：网易云歌单/搜索/电台/播客/每日推荐/私人 FM、歌词与逐字同步、播放队列编辑、音量/音质/顺序、一起听（大厅、点歌、投票、聊天、设置）、本地音乐、播放历史/续播、播放故障重试、队列搜索与定位、输出设备选择与测试音、Mania 本地谱面目录、Windows 空间音频的 managed 近似。

硬约束：
- **无游戏、无握手也能播放/建房/改名**，任何新功能不得加游戏门禁。
- 单 DLL；不嵌入可执行/库；库必须以源码编译进来。
- 中英双语：所有可见字符串必须在 `src/Lang/zh-CN.json` 与 `src/Lang/en.json` 同键。
- 单一状态源（`UiState` / `RoomView`）；助手占锁时只读镜像，不写助手状态文件。
- 房间无交接后继者时保留旧“房主退出即失效/房主密钥恢复”语义。
- `cmd /c build.bat` 必须全绿，版本号在 csproj 与状态栏同步。

## Brand Commitments

名称沿用 HD2 Music / HD2 音乐；界面使用管理器自身的 Theme/Ui.xaml token，Yellow 是唯一强调色；动作文案短、中文优先但不牺牲英文完整性。游戏译名与数据优先官方来源。

## Evidence on Hand

- 设计文档：`AGENTS.md`、`docs/`、`docs/window.png`。
- 上游逆向产物：`..\.analysis\hd2music-137-reverse\`（1.3.7 助手与游戏侧 Lua）。
- 测试：`tests/Verify.cs` 离屏构建窗口并断言协议、双语、握手、房间与音频状态。
- 当前构建：`release\HD2QD.HD2Music.dll`，`cmd /c build.bat` 输出 `OK: all checks passed`。

## Product Principles

1. 离线可用优先：没有游戏、没有助手、没有握手时，核心播放与房间操作仍然成立。
2. 与上游协议兼容，但不牺牲刻意差异；差异要写清楚，不静默改掉。
3. 一个状态源、一个命令入口；界面只读快照，网络与文件只在 Engine 侧。
4. 可见即双语；所有文案都能被 `Words.Get` 命中。
5. 发布面保持可审计：单 DLL、源码构建、可复现、可回滚。
