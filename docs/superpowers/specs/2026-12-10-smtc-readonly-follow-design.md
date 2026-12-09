# Design — SMTC read-only follow in the plugin (2026-12-10)

## Intent

上游 1.4.0 的「显示外部播放器的歌词」依赖独立的 `HD2Music-SMTC.exe`：它自己抢
`ncm_helper.lock`，从 Windows SMTC 读出外部播放器的元数据/时间轴，按
`smtc-lyrics.ini` 解析歌词，并把 `ncm_state.txt` 写成 `source=smtc`。游戏侧因此弹出
「已开启 SMTC 歌词」、F7 顶栏显示「● SMTC 已开启」，但**所有 F7 命令被
`online.send()` 在 `source == "smtc"` 时直接丢弃**，进度条/歌词点击跳转也因
`seek_available()` 恒 false 而禁用——即上游就是纯只读展示。

插件要具备同样能力，但不依赖上游 exe（插件不随包分发该二进制），也不做控制：
外部播放器放歌时，插件自己读 SMTC、自己发布状态，F7/HUD 只显示歌词。

## Goals

- 设置页新增「跟随外部播放器（SMTC）」开关，默认关，持久化到
  `%LOCALAPPDATA%\HD2Phone\ncm_plugin_smtc.txt`。
- 开关打开且插件持有 `ncm_helper.lock` 时：
  - 停止插件自身播放，停止发布自己的队列/频谱/浏览器数据；
  - 每 200ms 读一次 Windows SMTC 当前会话（标题/歌手/子标题、播放状态、时间轴），
    按 `smtc-lyrics.ini` 解析当前/下一句歌词，写 `ncm_state.txt`：
    `time/source=smtc/state/index=0/list_id=smtc-N/seek_serial=0/lyrics_on=1/pos/
    lyric_index/lyric/lyric_translation/next_lyric/next_lyric_translation/
    world_timing=1/world_timed=previous|next`
  - 首次进入时删除一次 `ncm_spectrum.txt`、`ncm_browser.txt`（与上游助手切换 SMTC 时一致）。
- 插件自己的界面显示「SMTC 跟随中：标题 - 歌手」，开关关闭后恢复原播放与发布。
- 用户一按插件里的播放/队列动作，自动退出跟随并执行该动作。
- 助手（官方 python）持锁时开关置灰并提示「SMTC 由在线助手接管」。

## Non-goals

- 不控制外部播放器：不实现 play/pause/next/seek，F7 本来也会拦掉这些命令。
- 不写 `title=`/`artist=`/`duration=`/封面：上游 exe 不写，写了会让 F7 卡片/封面进入
  未验证的渲染路径；插件自己的窗口另行显示标题歌手。
- 不做 SMTC 偏移的插件侧 UI（游戏侧「歌词同步」已直接写 `ncm_lyric_offsets.txt`
  的 `smtc=` 行，mod 自己套用）。
- 不打包、不启动上游 `HD2Music-SMTC.exe`。

## Constraints

- net48 单 DLL 插件，由管理器加载。SMTC 读取使用 NuGet
  `Microsoft.Windows.SDK.Contracts 10.0.22621.3233`（已实测 net48 编译并在
  Win11 上运行，输出目录不新增运行时 DLL）。需要 Windows 10 1809+；更老的系统
  捕获异常，开关显示「系统不支持 SMTC」。
- 读 SMTC 在 Engine 的后台循环线程（MTA）上进行；任何 WinRT 异常都不能影响播放线程。
- 所有新可见文本必须是 `src/Lang/zh-CN.json` 与 `src/Lang/en.json` 同键。
- `cmd /c build.bat` 必须全绿；Verify 不依赖真实 SMTC 会话，纯逻辑用注入快照测试。
- 版本号两处同步（`src/HD2QD.HD2Music.csproj`、`src/PlayerView.cs` 状态栏串）发版时再改。

## Approaches

1. **插件内原生读取 WinRT SMTC（选定）**：引用 `Microsoft.Windows.SDK.Contracts`，
   Engine 轮询 `GlobalSystemMediaTransportControlsSessionManager`，自己解析歌词并
   发布 `source=smtc` 状态。独立于官方助手，无第三方二进制；代价是一个 NuGet
   构建依赖与 Windows 10 1809+ 的运行要求。
2. **定位并启动上游 `HD2Music-SMTC.exe`**：最省代码，但插件必须能找到助手安装目录，
   等于依赖第三方私有二进制，且它与插件抢同一把锁，排除。
3. **只镜像助手运行时的 SMTC 状态**：官方助手开 SMTC 模式时插件本来就能读状态文件；
   但助手不在时什么也做不了，不满足「插件自己支持 SMTC」，排除。
4. **PowerShell/独立进程读 SMTC**：多一个子进程与 IPC，出错面更大，排除。

## Design

### New file: `src/SmtcFollow.cs`

纯逻辑与 WinRT 读取分离，便于 Verify 直接测纯逻辑：

- `SmtcConfig`：解析 `%LOCALAPPDATA%\HD2Phone\smtc-lyrics.ini` 的
  `field=auto|title|artist|subtitle` 与 `source=`（AppUserModelID 子串过滤）；
  缺文件时用默认 `auto`/空。
- `SmtcLyrics`（纯函数）：
  - `FromProperties(title, artist, subtitle, field)` → 当前句与下一句。
  - 标记正则与上游一致（从 exe 二进制还原）：
    - 当前句：`(^|[·|])[ \t]*(Lyrics?|歌词)([ \t]+[0-9]+(/[0-9]+)?)?[ \t]*[:：]`
    - 下一句：`(^|[\r\n·|])[ \t]*(Next[ \t]+Lyrics?|下一句歌词|下一句)([ \t]+\+([0-9]{1,2}(\.[0-9]{1,3})?)s)?[ \t]*[:：]`
  - `field=auto` 时依次在 title、artist、subtitle 里找标记；`field=title` 等把整个
    字段当歌词文本。
  - 返回 `{ lyric, next, nextOffsetSeconds }`。
- `SmtcSnapshot`：一次轮询的结果（标题、歌手、状态 playing/paused/idle、
  `ListId`、`Position`、`LyricIndex`、当前/下一句、world_timed 前/后句与时间戳）。
- `SmtcSession`：WinRT 封装。`RequestAsync()` 取得 manager 一次，之后每次
  `Poll()` 取当前会话（或按 `source=` 过滤后第一个在播会话），读
  `TryGetMediaPropertiesAsync` + `GetPlaybackInfo` + `GetTimelineProperties`。
  - 位置插值：`position + (now - LastUpdatedTime)`（playing 时），钳制到
    `EndTime`。避免 SMTC 时间轴只在 app 更新时才跳。
  - `list_id=smtc-<n>`：标题/歌手变化时 n+1，让 mod 重置 SMTC 时间线。
  - `lyric_index`：当前句文本变化时递增；空/idle 时为 -1。
  - `world_timed`：当前句已知起始位移时写 previous（保留 mod 的 3D 预置）；
    `Next Lyrics +Ns` 标记存在时写 next。
- `SmtcStateLines(SmtcSnapshot)`（纯函数）：生成要写的行
  `time=... source=smtc state=... index=0 list_id=... seek_serial=0 lyrics_on=1
  pos=... lyric_index=... lyric=... lyric_translation=... next_lyric=...
  next_lyric_translation=... world_timing=1 [world_timed=...]`。
  `state` 用 playing/paused/idle（mod 已映射 paused；上游 exe 只写 playing/idle，
  这里写 paused 让 F7 不误显示「空闲」，属有意的小改进）。

### Engine integration

- `_smtcFollow` 字段 + `SmtcFollowEnabled` 属性 + `SetSmtcFollow(bool)`（持久化）。
- 打开时：`Stop()`（复用现有停播清理）；记录并删除一次
  `ncm_spectrum.txt`、`ncm_browser.txt`；清空插件侧歌词显示；`_smtcFollow = true`。
- 关闭时：`_smtcFollow = false`，下次 `Publish()` 恢复原状态。
- `LoopRun`：跟随中每次循环先 `Poll()` 快照，`Publish()` 改走
  `SmtcStateLines`；`PublishBrowser()`/`PublishSpectrum()` 直接返回。
- 任何 `Play*`/`StartPlay`/队列动作入口先 `SetSmtcFollow(false)`（含 UI 按钮路径）。
- `_lockedOut` 时 `SetSmtcFollow(true)` 直接拒绝并提示由助手接管（状态文件归助手）。
- SMTC 无会话/读取失败：发布 `state=idle`、空歌词，保持 `time=` 新鲜，F7 显示空闲；
  不弹错误。

### UI

- 设置抽屉新增 SMTC 区块：开关 + 一行状态
  「SMTC 跟随中：<标题> - <歌手>」/「未检测到正在播放的外部播放器」/
  「在线助手已在运行，SMTC 由助手接管」/「系统不支持 SMTC」。
- 插件底栏（dock）在跟随中把 `UiState.Source == "smtc"` 显示为「SMTC」标签，
  `Notice` 置为「跟随外部播放器（只读）」。
- 新键全部走 `I18n.Text` 并在两个语言文件补齐。

### Verify

- 纯逻辑：`SmtcLyrics.FromProperties` 覆盖
  auto（title/artist/subtitle 三种标记）、field=title、`Next Lyrics +1.5s`、
  中文「下一句歌词」、无标记回落。
- `SmtcStateLines` 输出包含 `source=smtc`、`lyrics_on=1`、`world_timing=1`，
  且不含 `title=`/`artist=`/`duration=`。
- 开关持久化、locked-out 拒绝、播放动作自动退出跟随（反射调用 + 临时目录）。
- 源码断言：设置页含 SMTC 开关、两语言文件含新键、csproj 引用 SDK.Contracts。
- `cmd /c build.bat` 全绿。

## Risks

- `Microsoft.Windows.SDK.Contracts` 首次构建需 NuGet 还原（本机与 CI 已有网络）；
  release.yml 的 `dotnet build` 会隐式还原，无需改工作流。
- SMTC 只有外部播放器主动写入「Lyrics:」标记时才有歌词；这是上游的固有限制
  （ECHO 等播放器如此），插件不额外联网匹配歌词。
- SMTC 位置粒度依赖 app 更新时间轴，插值只是平滑，不是权威时间。
