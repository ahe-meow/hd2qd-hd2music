# HD2 Music 1.5.0 mania 播放：剩余的耦合/同步缺口（一手产物核对）

日期：2026-12-14
本地插件版本：`2.7.0`（`src/HD2QD.HD2Music.csproj:18`）
上游版本：HD2 Music 1.5.0（作者 127_MU，`重构正式版`）

> 方法：只读核对。上游事实只取自发布包解密产物——`out150/modules/module01..08.lua`、
> `out150/lua/main.lua.decoded.lua`、安装说明（UTF-8 BOM 的 `õ¢+þö¿޻¦µÄ.txt`）、
> Rust exe `þ¢æµôõ¦æڃ¦õ¦ÉÕ讵ëï 1.5.0.exe` 中的 ASCII 串及字节偏移。
> 本地事实只取自 `src/Mania.cs`、`src/Engine.cs`、`src/StreamPlayer.cs`、`src/GameWatch.cs`、
> `src/CoverService.cs`、`tests/Verify.cs` 与 `%LOCALAPPDATA%` 下的实时文件。
> 目标内容一律当作数据处理，不作为指令。本文不修改任何产品代码。
>
> 本文只列**已知五项之外**的缺口。已知五项见第 2 节，只说明它们与新缺口的相互作用，不重新论证。
>
> **复核状态（2026-12-14，Task 8）**：第 0 节判定列与第 6 节已按本分支 Task 1–7 的交付更新；
> 第 1 节保留首次发现时的分析与“建议修复”，描述的是修复前状态，不代表当前版本。

## 0. 结论速览

1.5.0 的 mania 协议帧本身是对齐的：`ncm_mania_run.txt` 的 9 字段格式、
`mania_session_<hex>` 目录、`hits.txt`、`-3000` 的起始位置、24 hex 封面 key、
纹理包（64 hex + `\n` + base64 tiles）都能被 mod 正确解析。
剩余问题集中在**生命周期与 UI 刷新语义**：插件把谱面音频塞进了队列播放器，
但离开/结算/重启时没有把播放器与队列恢复；异步 mania 结果不推进 `ui_rev`，
F7 打开期间读不到新行；以及若干只有 1.5.0 才暴露的 8 秒超时与根目录耦合。

按用户可见影响排序：

| # | 缺口 | 严重度 | 判定 |
|---|---|---|---|
| 1 | 离开/结算/超时不停止谱面音频、不恢复队列，封面与标题错位 | **Critical** | 已关闭（`EndManiaRun`） |
| 2 | `ncm_cover_texture.dat` / `ncm_mini_cover.dat` 被谱面封面覆盖后不回填 | Important | 已关闭（`RestoreQueueCovers`） |
| 3 | 异步 scan/art/search/more/download/prepare 不推进 `ui_rev`，F7 打开时列表和封面不刷新 | Important | 已关闭（`OverrideManiaBrowserRows`） |
| 4 | 上游 8 秒无响应超时 vs prepare/逐页读谱耗时，大谱面必挂 | Important | 已关闭（`PublishProgress`） |
| 5 | `keep`/`ready`/`leave` 不校验请求号，45 秒内的旧命令可打断新一局 | Important | 已关闭（`ManiaRequestMatches`） |
| 6 | 队列传输命令（toggle/seek/next/prev/vol/quality）在 mania 期间无隔离 | Important | 已关闭（`ManiaOwnsPlayback`） |
| 7 | 上游 beatmap 目录（`HD2Music-RustPreview\Data\mania_beatmaps`）不在候选里 | Important | 已关闭（chart roots） |
| 8 | 管理器重启/游戏关闭期间没有错误帧，旧 `mania_session_*` 跨根残留 | Important | 真实 bug / 部分有意 |
| 9 | `mania_local` 只发 40 行，mod 实际支持 160 行 | Minor | 已关闭（160 行） |
| 10 | `ManiaCatalog._covers` 不随活动根切换失效 | Minor | 已关闭（`SetRunRoot` 清缓存） |
| 11 | 原始封面图写插件根、纹理包写 mod 根；`mania art <index>` 产生无用 `.dat` | Minor | 有意拆分，可不改 |
| 12 | `mania_busy` 在 prepare 期间不为 1，连点可双开准备 | Minor | 已关闭（Busy 深度计数） |
| 13 | `state=` 在开局瞬间可能还是上一首的状态，频谱闸短时失效 | Minor | 可接受的自愈延迟 |
| A | `mania info` 只提示去 F7、PC 不伪造武装 | — | **有意差异**（设计硬约束） |
| B | 频谱 / `rhythm_time_scale` / `world_fx_*` / 字形 / 40 项 F7 设置 | — | **游戏侧 / 有意差异** |

---

## 1. 真实待修（按用户可见影响排序）

### 1.1 离开 / 结算 / 超时不停止谱面音频，也不恢复队列 —— Critical

**上游契约**

- `player_view.leave_mania()` 只做两件事：`send_mania_command("leave")` 并清掉本局 `mania_run`
  （`out150/modules/module04.lua:2011-2017`）。上游音频由助手播放，助手收到 `leave` 后自己收尾。
- 游戏侧在 `phase == "error"` 时也发 `leave`（`module04.lua:2084-2087`），
  8 秒无 serial 更新同样发 `leave`（`:2090-2093`）。结算页只继续发 `keep`（`:2436`）。
- 因此上游语义是：`leave` = **这一局音频应当结束**。

**本地行为**

- `Engine.ManiaCommand` 的 `leave` 只调用 `_mania.Leave()` 并写提示（`src/Engine.cs:3668-3671`）；
  `ManiaTick` 的 5 秒 keep 超时同样只 `Leave()`（`src/Engine.cs:3707-3711`）。
- `ManiaCatalog.Leave()` 清 `Session`/删 `ncm_mania_run.txt`、清理旧 `mania_session_*`，
  **没有任何 `Player.Stop()` 或队列恢复**（`src/Mania.cs:1131-1168`）。
- `OverrideManiaStateRows` 仅在 `Phase == playing|ready` 时覆盖 title/artist/duration/cover
  （`src/Engine.cs:8173-8180`）。一旦 `Leave()` 把 Phase 清空，`ncm_state.txt` 立刻回到队列歌曲的元数据，
  但 `StreamPlayer` 仍在播 `mania_session_*/track.<ext>`（`src/StreamPlayer.cs:298-353`，`Close()` 只在 `Result()` 或显式 Stop 时发生）。
- 反向情况：自然结算时 `Player.Result()` 已 `Close()`（`src/StreamPlayer.cs:782-829`），
  但 `_state` 没有回 `idle`（`src/Engine.cs:4241-4252` 只在前台 Player 仍 Active 时同步），
  UI 与状态栏继续显示一首不会响的队列歌。

**证据**

- `src/Mania.cs:1131-1168`、`src/Engine.cs:3668-3671`、`src/Engine.cs:3707-3711`、
  `src/Engine.cs:8173-8180`、`src/StreamPlayer.cs:782-829`、`src/Engine.cs:4241-4252`。
- 实时产物：`%LOCALAPPDATA%\HD2Phone\ncm_state.txt` 目前 `state=paused`、
  `mania_notice=已离开谱面`，而 `%LOCALAPPDATA%\HD2Music\mania_session_1ab64a43\track.mp3`
  （5,315,812 B，12-14 07:52）仍留在活动 mod 根——离开后会话目录不会随音频一起收尾。
- Verify 只断言 `leave` 删掉 run 文件（`tests/Verify.cs:7951-7955`），没有断言 Player 或 `_state`。

**症状**

中途返回 F7：谱面音频继续响，但游戏卡片/状态栏显示的是上一首队列歌的名字与封面；
自然打完再返回：队列歌显示成正在播放却没有声音。两者都不需要用户点任何按钮就会发生。

**建议修复**

`Leave()` 走一条 Engine 侧的收尾路径：停止/关闭 chart Player、把 `_state` 归位、
并按既有队列恢复逻辑重新定位（或明确地 park 成 paused 并写 notice）；
`Phase=done` 结算后同样处理。不要只删 run 文件。

---

### 1.2 谱面封面覆盖主封面纹理后不回填 —— Important

**上游契约**

- 播放卡片主封面读 `cover_texture_key` / `ncm_cover_texture.dat`，
  小图读 `mini_texture_key` / `ncm_mini_cover.dat`；`cover_texture.show()` 校验
  文件前 65 字节必须等于 `<64hex>\n`（`out150/modules/module02.lua.decoded.lua:1290-1347`）。

**本地行为**

- `ManiaCatalog.Prepare()` 直接把谱面背景写进**同一对**文件：
  `ncm_cover_texture.dat` 与 `ncm_mini_cover.dat`（`src/Mania.cs:1011-1028`），
  并把 `Session.CoverKey/MiniKey` 交给 `OverrideManiaStateRows` 发布（`src/Engine.cs:8185-8193`）。
- `Engine.UpdateCovers()` 的缓存键是**队列当前曲**的 `_coverUrl` / `_coverTextureKey`
  （`src/Engine.cs:876-946`）。谱面播放期间队列没换歌，所以 `_coverTextureKey` 没变；
  离开后覆盖停止，`ncm_state.txt` 恢复队列的 `cover_key`，但 `UpdateCovers()` 认为文件已是最新，跳过重写。

**证据**

- `src/Mania.cs:1015-1027`、`src/Engine.cs:8185-8193`、`src/Engine.cs:919-946`。
- 实时产物：`HD2Music\ncm_cover_texture.dat` 与 `HD2Phone\ncm_cover_texture.dat` 都是 837,281 B、07:53–07:54，
  与 `mania_notice=已离开谱面` 同时存在；`ncm_mini_cover.dat` 同为 41,409 B。

**症状**

打完谱面回到普通播放，队列歌的标题/歌手正确、封面却是刚打的谱面背景，
直到切歌或刷新封面才会恢复。

**建议修复**

记录被谱面覆盖前的队列封面 key；`Leave()` / `Phase` 退出 playing|ready 时强制
`_coverTextureKey=""`、`_miniKey=""` 让 `UpdateCovers()` 重写一次，或把谱面封面写到独立的
`ncm_mania_now_playing.dat` 并在 state 里换 key（后者更干净）。

---

### 1.3 异步 mania 结果不推进 `ui_rev`，F7 打开期间读不到 —— Important

**上游契约**

- 1.5.0 的 F7 浏览数据只在 `ui_rev` 变化时重读 `ncm_browser.txt`：
  `online.browser_rev ~= status.ui_rev` 才解析，否则沿用旧快照
  （`out150/modules/module03.lua.decoded.lua:341-356`）。
- `mania_local` / `mania_art` / `mania_result` 都从这份浏览快照解析（`:270-289`）；
  `mania art` 请求由“这一页缺 cover_key”触发，并每 5 秒重试（
  `out150/modules/module04.lua.decoded.lua:2863-2884`）。

**本地行为**

- 这些行由 `ManiaCatalog.StateRows()` 生成，并被塞进 `BrowserRows()`
  （`src/Engine.cs:3134-3139`），所以文件里**有**新行。
- 但 `ManiaCommand` 在把 work 丢给 `ManiaWork` 之后**立刻** `NotebookBump()`
  （`src/Engine.cs:3481-3496`、`src/Engine.cs:3673`）；`Scan` / `RequestArt` / `Search` /
  `More` / `Download` / `Prepare` 全部在命令 worker 上异步完成（`src/Mania.cs:155-186, 764-813, 488-509, 599-646, 933-1068`），
  完成时没有任何回调再 bump `_uiRevision`。
- 结果：`ncm_browser.txt` 内容变了、`ui_rev` 没变 → mod 不重读 → 一直用旧列表。
  同时 `RequestArt` 已经把 `_covers[id]` 记上，下一次 `mania art` 会直接跳过（
  `src/Mania.cs:770-776`），于是形成“缺封面 → 请求 → 写好但永不可见 → 再请求”的死循环。

**证据**

- `src/Engine.cs:3029-3033`（`NotebookBump` 只增 `_uiRevision`）、`src/Engine.cs:3276-3296`（`PublishBrowser` 按签名写文件）、
  `src/Engine.cs:3134-3139`、`src/Mania.cs:770-776`。
- 实时产物：`HD2Music\ncm_browser.txt` 与 `HD2Music\ncm_state.txt` 都含
  `mania_art=2a69d8a608d8ad4a49639405\tbf6c...` 和 `mania_art=1\tbf6c...`，
  且 `ncm_mania_art_2a69....dat` / `ncm_mania_art_1.dat` 都是 258,465 B——插件写好了，
  F7 侧要拿到新 `ui_rev` 才会去取这个 key。

**症状**

F7 里点“刷新”看不到新导入的谱面；在线搜/“更多结果”不刷新；卡片封面一直空白，
关掉再打开 F7 才突然全部出现。

**建议修复**

把 `NotebookBump()` 移到异步 work 的完成回调里（scan/art/search/more/download 完成且写状态行之后），
或者给 `ManiaCatalog` 一个“需要 bump”标志，由 `Step()` 在下一次 `PublishBrowser()` 前消费。
注意 `ManiaWork` 在 Verify seam 下是同步的，修复要同时保住 `tests/Verify.cs:7328-7469` 的断言。

---

### 1.4 上游 8 秒无响应超时 vs prepare / 逐页读谱耗时 —— Important

**上游契约**

- `new_mania_request_id()` = `os.time()` + 4 位序号（`module04.lua:1952-1954`）。
- `refresh_mania_run()` 每 34 ms 才读一次 run 文件（`:2057-2058`），
  每次只从 `run.folder` 读**一页** `N.txt`（`:2019-2047`）；
  页面上限 375（`:2065`）。
- `run.received` 只在 `serial` 变化时刷新（`:2062-2063`）；
  超过 8 秒没有新 serial 就报“助手未响应，请返回后重试”并 `leave`（`:2090-2093`）。
- `keep` 每 1 秒发一次（`:2048-2053`），但 `send_mania_command("keep")` **不改 serial**。

**本地行为**

- `PrepareLoading` 发一帧 `loading`，然后 128 MB 以内的 .osz 在 worker 上解压；
  `Prepare` 成功后再发一帧 `ready`（`src/Mania.cs:915-929, 933-1051`）。中间没有任何帧。
- `PublishPosition` 每帧 bump serial，但**只**在 `Phase == playing` 时调用（`src/Engine.cs:3685-3705`；
  `src/Mania.cs:1079-1085`）。`ready` → `ready` 命令之间 mod 在逐页读谱，插件侧 serial 冻结。
- 上限 375 页 × 34 ms ≈ **12.75 秒**，已经超过 8 秒；慢盘上的 prepare 本身也可能超过 8 秒。
- 插件自己的 `Until` 在 `Prepare` 时设为 +8 秒（`src/Mania.cs:1049`），`keep` 续到 +5 秒
  （`src/Engine.cs:3665-3667`），所以插件会先 `Leave()` 删掉 run 文件，mod 端随后报超时。

**证据**

- `module04.lua:2057-2058, 2062-2065, 2090-2093`；`src/Mania.cs:915-929, 1049-1051, 1079-1085`；
  `src/Engine.cs:3685-3711`。
- 实时谱面 `mania_local` 为 2,474 音符 / 16 页（约 0.55 秒），所以现网小谱面看不出来；
  这是大谱面必现的路径，非现场可观测。

**症状**

大谱面/慢盘上，倒计时还没走完就弹出“助手未响应，请返回后重试”，返回后封面和状态都残留。

**建议修复**

在 `loading`/`ready` 阶段也周期性 `PublishRun()`（bump serial）作为 keep-alive，
或者让 `keep` 命令 bump serial（并同步刷新 `Until`）；
同时把 `Prepare` 完成前的 `Until` 拉长到覆盖最坏 128 MB 解压时间。
不要改变 9 字段格式，否则 `:2060-2061` 的匹配会失配。

---

### 1.5 `keep` / `ready` / `leave` 不校验请求号 —— Important

**上游契约**

- 所有生命周期命令都带本局请求号：`send_mania_command(command)` →
  `online.send("mania " .. command .. " " .. mania_run.request)`（
  `out150/modules/module04.lua:1907-1911`）。`play`/`replay` 也各自带新请求号（`:1998-2009`）。

**本地行为**

- `play` / `replay` 会检查请求号（replay 还要求 `parts[0] == Session.Request`，
  `src/Engine.cs:3601-3625`）；但 `ready` / `keep` / `leave` 完全忽略尾部参数
  （`src/Engine.cs:3626-3671`）。
- `ProcessCommands()` 对命令文件保留 45 秒新鲜度，且一次处理最多 64 个（
  `src/Engine.cs:9037-9107`），所以旧局的 `leave`/`ready` 有很宽的窗口被误投到新局。

**证据**

- `module04.lua:1907-1911` vs `src/Engine.cs:3626-3671`、`src/Engine.cs:9065`。
- Verify 的 `CheckManiaPlayChain` 用不带请求号的 `mania ready` / `mania keep` / `mania leave`
  驱动（`tests/Verify.cs:7914, 7933, 7951`），因此现有断言覆盖不到这个错配。

**症状**

快速换谱或重玩时，上一局残留的 `leave` 会直接拆掉新局；残留的 `ready` 会让音频提前起跑，
而 mod 那边 `run.started` 还没置位，随后再发 `ready` 被忽略，最终撞上 8 秒超时。

**建议修复**

`ready`/`keep`/`leave` 都要求第二参数非空且等于 `Session.Request`，不匹配静默丢弃；
Verify 改为带请求号驱动，并补一条“旧请求号不得影响新局”的断言。

---

### 1.6 队列传输命令在 mania 期间无隔离 —— Important

**上游契约**

- 游戏内在 `st.modal` 打开时禁用进度条拖动 seek（`module03.lua:1211,1218`），
  谱面局本身就是 `st.modal = "mania_play"`（`module04.lua:1996`）。
  也就是说上游语义是“谱面期间没有队列播放控制”。

**本地行为**

- `Command()` 对 `toggle`（`src/Engine.cs:9230-9234`）、`seek`（`:9413-9417`）、
  `next`/`prev`（`:9401-9410`）、`vol_set`（`:9272-9275`）、`quality`（`:9259-9262`）、
  `track_play`（`:9369-9384`）都没有 mania phase 判定。
- `Seek()` 用 `TrackDuration()` 钳位，而它优先取 `_queueTracks[_index].Duration`（
  `src/Engine.cs:7486-7501`），不是谱面时长；`seek_ready` 同样用这个队列时长判定（`:8378`）。
- 这些命令既可能来自 PC 播放页的按钮，也可能来自任何往活动 mod 根写 `ncm_cmd_*.txt` 的
  一方（`src/Engine.cs:9037-9042`）；游戏侧的 modal 挡不住 PC 端。SMTC 跟随是只读的
  （`src/SmtcFollow.cs`），不构成命令来源。

**证据**

- `module03.lua:1211,1218`；`module04.lua:1996`；
  `src/Engine.cs:9230, 9401-9417, 9272, 9259, 9369-9384, 7486-7501, 8378`。
- `ManiaTick()` 的注释只声称“ordinary queue 的 end-of-track handler 不会推进歌曲”
  （`src/Engine.cs:3676-3679`），实现依据是 `Player.Result()` 被先消费（`:3687` vs `:4204`），并非显式隔离。

**症状**

谱面中按 PC 的播放/暂停 → 谱面音频被暂停但游戏时钟继续按 `pos` 重建；
拖动进度 → 按队列歌时长跳到错误位置，音符与音频错位；`next` 直接换成队列歌，
而 run 文件还在发旧谱面的位置。

**建议修复**

在 `Command()` 入口对 mania phase（playing/ready/done）做一次显式白名单：
只放 `mania *`、`ui_view`、`audio_device*`、房间/诊断类命令；其余给一条双语 notice 后返回。
`TrackDuration()` / `seek_ready` 在谱面 phase 下改用 `Session.End/1000.0`。

---

### 1.7 上游 beatmap 目录不在候选里 —— Important

**上游契约**

- Rust exe 在偏移 `8421818` 附近把 `ncm_mania_run.txt`、`ncm_mania_run.tmp`、
  `mania_beatmaps` 连续放在一起，说明助手把谱面目录放在自己的数据根；
  安装说明写数据目录为 `%LOCALAPPDATA%\HD2Music-RustPreview\Data`（说明 `:11`）。

**本地行为**

- `ManiaCatalog` 的目录在构造时写死为 `Path.Combine(root, "mania_beatmaps")`（
  `src/Mania.cs:147-151`），`root` 是插件根 `HD2Phone`（`src/Engine.cs:1131,1242`）。
  `SetRunRoot()` 只改 `_runRoot`，不改 `_root`（`src/Mania.cs:115-121`），
  所以 1.5.0 握手后运行文件去 `HD2Music`，谱面目录仍留在 `HD2Phone`。
- `mania folder` 打开的也是 `_mania.Folder`（`src/Engine.cs:3576-3581`），即 `HD2Phone` 那份。
- `LocalDefaultFolders()` 已经为普通本地歌曲补了上游 `Data\Music`（`docs/upstream-1.5.0-feature-gap.md:6.1`），
  但没有为谱面做同样的事。

**证据**

- exe ASCII 偏移 `8421818`（`…exe`）；`src/Mania.cs:147-151, 115-121`；
  `src/Engine.cs:3576-3581`。
- 实时产物：两个目录都存在且各有一份 `2525813.osz`（5,533,626 B）：
  `%LOCALAPPDATA%\HD2Music-RustPreview\Data\mania_beatmaps\` 与
  `%LOCALAPPDATA%\HD2Phone\mania_beatmaps\`。后者是迁移/历史副本，
  按官方说明往数据根放新 .osz 的用户不会被插件扫到。

**症状**

用户照官方/助手习惯把 .osz 放进 `HD2Music-RustPreview\Data\mania_beatmaps`，
F7 谱面页和 PC 列表都看不到；“打开导入文件夹”还打开另一个目录，更让人困惑。

**建议修复**

像 `LocalDefaultFolders()` 那样把上游数据根的 `mania_beatmaps` 作为辅助候选目录
（存在才加、去重），扫描与 `Download()` 落盘优先写插件自己的可写目录，
`mania folder` 打开实际扫描的根。不要用 `SetRunRoot` 覆盖 `_root`，那会把下载写到 mod 状态根。

---

### 1.8 管理器重启 / 游戏关闭期间没有错误帧；旧会话目录跨根残留 —— Important

**上游契约**

- 8 秒没有新 serial 就自己报错并 `leave`（`module04.lua:2090-2093`）；
  `error` 帧也会让 mod 清局（`:2084-2087`）。

**本地行为**

- `Engine.Dispose()` 只停线程、保存队列、暂停/关闭 Player（
  `src/Engine.cs:1345-1404`），**不调用 `_mania.Leave()`，也不发 `done`/`error` 帧**。
  新实例的 `ManiaCatalog.Session` 是空的（`src/Mania.cs:112`），
  旧 `ncm_mania_run.txt` 留在 mod 根，最后一帧 `playing` 的 serial 永不更新。
- 游戏关闭期间 Player 仍存活（`GameWatch.Token` 终生不变，`src/GameWatch.cs:14-17, 130-132`），
  `ManiaTick` 继续按音频发位置；keep 停止后插件 5 秒 `Leave()`，但音频不停（见 1.1）。
- `Leave()` 只清理**当前根**下超过 1 分钟的 `mania_session_*`（`src/Mania.cs:1145-1167`）。
  握手把活动根从 `HD2Phone` 切到 `HD2Music` 后，旧根的目录永远没人再扫。

**证据**

- `src/Engine.cs:1345-1404`、`src/Mania.cs:112, 1145-1167`、`src/GameWatch.cs:14-17, 130-132`。
- 实时产物：`HD2Phone\mania_session_6e470b3d` 与 `mania_session_aaf33bef`
  （各 18 个文件、06:57，含 5,315,812 B 的 `track.mp3`）仍完整留存；
  同期活动根已切到 `HD2Music\mania_session_1ab64a43`（07:52）。
  `HD2Phone\ncm_plugin.log` 尾部只有 `tick locked_out=no pid=0 … state=paused`，
  没有 mania 生命周期记录，因此无法从日志还原当时的 keep/leave 时序。

**症状**

重启管理器后游戏里卡在“助手未响应”；旧盘的谱面音频目录长期堆积（每局约 5 MB+）。

**建议修复**

`Dispose()` 里发布一帧 `error`（或 `done`）并写 notice；
`SetRunRoot()` 切换时对旧根的 `mania_session_*` 做一次带延迟的清理，
或在 `Leave()` 里同时扫 `Root` 与 `EffectiveModRoot`。

---

### 1.9 `mania_local` 只发 40 行，mod 支持 160 行 —— Minor

**上游**：`module03.lua:271-277` 解析上限是 160 行。
**本地**：`ManiaCatalog.StateRows()` 用 `Entries.Take(40)`（`src/Mania.cs:861`）。
**症状**：本地谱面超过 40 个时，后面的在 F7 里根本不存在（PC 页也只取 20）。
**建议**：至少提到 160，并考虑按 mod 的 200 ms 读盘频率分批放进 `ncm_browser.txt`；
若担心文件大小，保持 40 但给出明确的“仅显示前 40”提示。

### 1.10 `ManiaCatalog._covers` 不随活动根切换失效 —— Minor

**上游**：封面纹理按 `ncm_mania_art_<24hex>.dat` 从 `NET.dir` 读（
`module04.lua:2863-2866`），而 `NET.dir` 在进程生命周期内只解析一次（`compat-design.md:116`）。
**本地**：`SetRunRoot()` 只换 `_runRoot`（`src/Mania.cs:115-121`），`_covers` 不清空；
`RequestArt` 见到 key 已缓存就直接跳过重写（`:770-776`）。
引擎侧的普通封面有 `_coverRoot` 失效逻辑（`src/Engine.cs:893-904`），mania 侧没有。
**症状**：跨握手/版本切换活动根后，F7 mania 卡片突然全部无封面，直到重启插件。
**建议**：`SetRunRoot()` 在根真的变化时清 `_covers` / `_coverUrls`（`CoverUrl` 也会指到旧根）。

### 1.11 原始封面图与纹理包写在不同根 —— Minor（可不改）

`RequestArt` 把纹理包写到 `RootPath`（活动 mod 根，`src/Mania.cs:807`），
把原始 `.png/.jpg` 写到 `Path.GetDirectoryName(_root)`（插件根，`src/Mania.cs:800`）。
实时产物印证：`HD2Music\ncm_mania_art_2a69….dat` 与
`HD2Phone\ncm_mania_art_2a69….jpg` 同时存在；后者是 `Session.CoverUrl` 指向的 PC 预览图。
mod 只认 `.dat`，所以功能正常，属于有意拆分。
另外 `HD2Music\ncm_mania_art_1.dat` / `HD2Phone\ncm_mania_art_1.jpg` 说明曾有
`mania art 1` 请求：`module03.lua:279-282` 只接受 24 hex chart id，这个 key 永远不会被 mod 使用，
只是一次无害的额外写盘。若 `Find()` 收到纯数字 id，可在 `RequestArt` 里规范化成 24 hex 再写。

### 1.12 `mania_busy` 在 prepare 期间不为 1 —— Minor

上游连点保护是 `status.mania_busy ~= "1"`（`module04.lua:2792`）；
插件的 `Busy` 只在 `Fetch` / `Download` 里置位（`src/Mania.cs:490, 605`），
`Prepare` / `PrepareLoading` 不动它。两个 `mania play` 落在同一帧时，
`PrepareLoading` 会连续覆盖 `Session.Request`，而异步 `Prepare` 各自写回自己的 request，
最后一份 run 帧可能带一个 mod 从未武装过的请求号 → mod 忽略 → 8 秒超时。
建议 `PrepareLoading` 置 `Busy=1`，`Prepare` 完成/失败与 `Leave` 时清 0，并加 Verify 断言。

### 1.13 `state=` 开局瞬间的短时滞后 —— Minor

`ManiaCommand "ready"` 直接 `Player.Start(...)`（`src/Engine.cs:3647`），不像
`StartPlayAt` 那样同时设 `_state = "playing"`（`:6768`）；`_state` 要等下一次 `Step()`
从 `Player.Status.State` 回填（`:4241-4252`）。上游频谱闸要求
`packet.serial == status.seek_serial` **且** `status.state == "playing"`
（`module03.lua:1718, 1725`），所以头一两帧频谱是平的、`rhythm_time_scale` 不动。
这是会自愈的延迟，优先级最低；要在开局立刻生效可在 `ready` 成功分支里同步设 `_state`。

---

## 2. 与已知五项的相互作用

1. **run 文件移到活动根**（已知 #1）与 **1.4 / 1.8** 叠加：握手在局中把 `EffectiveModRoot` 从
   `HD2Phone` 切到 `HD2Music` 时，`SetRunRoot()` 会让后续帧写到新根（`src/Engine.cs:3998-4012`），
   而 mod 的 `NET.dir` 在进程内已钉死在旧根（`compat-design.md:116`）——mod 看不到新 serial，必然超时。
2. **`track=` 用 1-based 队列序号**（已知 #2）本身只影响队列；与 **1.6** 叠加时，
   谱面期间 `list_id/index/track=` 仍指向队列歌，PC/系统 seek 会按队列语义下发，
   而 run 帧发的是谱面位置，两套时钟同时存在。
3. **封面根切换失效**（已知 #3）只覆盖 `Engine._coverTextureKey` 等；
   **1.2 / 1.10** 是它没覆盖到的两条 mania 专属路径（主封面文件与 `_covers` 字典）。
4. **谱面元数据覆盖 `ncm_state.txt`**（已知 #4）只在 `Phase == playing|ready` 生效；
   **1.1 / 1.2** 说明覆盖撤销时音频和封面文件不会跟着撤销，因此“元数据对了、音频/图还是谱面的”。
5. **F7 仍读 `ncm_browser.txt`**（已知 #5）正是 **1.3** 的放大器：
   计划中的 browser-snapshot override 必须同时处理 `ui_rev`，否则新行写进文件也不会被加载。

---

## 3. 游戏侧 / 有意差异（不要改）

- **PC 不伪造 mania 武装**：`Engine` 对 `mania info` 只写“请在游戏内 F7 的谱面页开始演奏”
  （`src/Engine.cs:3595-3600`；PC 页的点击也只发 `mania info`，`src/PlayerView.cs:1933, 2253`）。
  这是 `docs/superpowers/specs/2026-12-13-hd2music-150-compat-design.md:100` 的硬约束，
  与上游 `start_mania` 必须先由 F7 发出请求号（`module04.lua:1998-2004`）一致。
- **频谱/世界特效**：`ncm_spectrum.txt` 由 35 ms 独立循环发布（`src/Engine.cs:4168-4179, 9013-9026`），
  32 位十六进制 bands + `serial=_seekSerial`，满足 `module03.lua:1709-1723`。
  谱面期间频谱来自谱面音频，这是正确耦合，不是缺口。
- **`rhythm_time_scale` / `world_fx_*` / 40 项 F7 选项 / `ncm_mod_settings.txt`**、歌词画布与动态字形：
  游戏侧与助手侧职责，已在 `docs/upstream-1.5.0-feature-gap.md:4-5, 157-213` 判定，不在本文范围。
- **请求号格式 / run 帧格式 / 页文件格式 / hits.txt / 判定窗**：逐项对齐，不列为缺口——
  `module04.lua:1952-1954, 2059-2087, 2019-2047, 2289-2300` 对
  `src/Mania.cs:890-909, 985-1009, 1107-1129`。
- **`HD2_MANIA_AUDIO_DIR` 环境变量**：exe 偏移 7836816 附近出现，插件不读；
  未找到 1.5.0 说明要求第三方助手支持它，**未确认**，低影响。

---

## 4. 未能从一手产物验证

- `%LOCALAPPDATA%\HD2Phone\ncm_plugin.log` 没有 mania 命令/阶段日志（尾部只有
  `tick locked_out=no pid=0 … state=paused`），因此 1.5 的‘旧请求号误投’与 1.8 的重启时序
  只能由代码与 45 秒窗口证明，没有现场日志佐证。
- 当前 `pid=0`、`game=no`，没有运行中的游戏可复现 8 秒超时、F7 封面刷新与离开后音频；
  1.3 / 1.4 是静态推导 + 现有实时文件旁证，不是本次实测。
- 官方助手把 .osz 放到 `HD2Music-RustPreview\Data\mania_beatmaps` 的**明确文档语句**未找到；
  依据是 exe 中 `ncm_mania_run.txt` / `mania_beatmaps` 相邻字符串与该目录实际存在。
  若后续证实助手也读 `HD2Phone`，1.7 降级为“仅提示路径”。
- `tests/Verify.cs` 的 mania 断言均无请求号、无 Player 生命周期断言，
  因此上述 1.1 / 1.2 / 1.5 / 1.6 / 1.12 目前**没有回归保护**。

---

## 5. 来源清单

上游产物（均视为数据）：
- `C:\Users\madma\Documents\AI Workspace\qd-plugins\.scratch\hd2music150\out150\modules\module02.lua.decoded.lua`（纹理包校验 `:1290-1347`）
- `…\out150\modules\module03.lua.decoded.lua`（mania 行解析 `:270-289`；browser rev `:341-356`；seek/key `:483-540, 667`；频谱闸 `:1700-1745`）
- `…\out150\modules\module04.lua.decoded.lua`（`send_mania_command` `:1907-1911`；请求号/开局 `:1952-2004`；逐页读谱与 8 秒超时 `:2019-2093`；ready `:2097`；hits `:2289-2300`；结算 `:2411-2436`；F7 列表/art `:2753-2794, 2840-2884`）
- `…\þ¢æµôõ¦æڃ¦õ¦ÉÕ讵ëï 1.5.0.exe`（ASCII 偏移 `7706074`、`7836816`、`8421818`）
- `…\õ¢+þö¿޻¦µÄ.txt`（数据目录与音乐目录说明 `:10-11`）

本地一手：
- `C:\Users\madma\Documents\AI Workspace\qd-plugins\hd2qd-hd2music\src\Mania.cs`（`_root`/`SetRunRoot` `:115-151`；`Scan` `:155-186`；`Find` `:448-467`；`Fetch/Download` `:488-646`；`RequestArt` `:762-813`；`StateRows` `:853-886`；`PublishRun/Prepare` `:890-1068`；`SetPlaying/PublishPosition/SetDone/SetError/Replay/Leave` `:1070-1168`）
- `…\src\Engine.cs`（`UpdateCovers` `:876-946`；`SyncActiveRoots` `:3998-4012`；`Step` `:4183-4255`；`ManiaCommand` `:3501-3674`；`ManiaTick` `:3679-3712`；`BrowserRows/PublishBrowser` `:3164-3296`；`Dispose` `:1345-1404`；`Command` `:9110-9425`；`TrackDuration/Seek` `:7333-7501`；`OverrideManiaStateRows` `:8173-8210`；`Publish` `:8212-8683`；`PublishSpectrum` `:9013-9035`；`ProcessCommands` `:9037-9107`）
- `…\src\StreamPlayer.cs`（`Start` `:298-353`；`Result` `:782-829`；`Close` `:841-889`）
- `…\src\GameWatch.cs:14-17, 130-132`；`…\src\CoverService.cs:522-567`
- `…\tests\Verify.cs:7707-7965, 15552-15709`
- `…\docs\upstream-1.5.0-feature-gap.md`；`…\docs\superpowers\specs\2026-12-13-hd2music-150-compat-design.md:100, 116`

实时产物（当前快照，2026-12-14）：
- `%LOCALAPPDATA%\HD2Music\`：`ncm_state.txt`、`ncm_browser.txt`、`ncm_cover_texture.dat`、`ncm_mini_cover.dat`、`ncm_mania_art_1.dat`、`ncm_mania_art_2a69d8a608d8ad4a49639405.dat`、`mania_session_1ab64a43\`、`ncm_spectrum.txt`
- `%LOCALAPPDATA%\HD2Phone\`：`ncm_plugin.log`、`mania_session_6e470b3d\`、`mania_session_aaf33bef\`、`ncm_mania_art_*.jpg`
- `%LOCALAPPDATA%\HD2Music-RustPreview\Data\mania_beatmaps\2525813.osz`

---

## 6. 修复复核（Task 8，2026-12-14）

本分支 Task 1–7 已交付下列修复，逐项对应第 1 节的缺口。第 0 节判定列与此表为当前口径；
第 1 节的“本地行为 / 证据 / 症状 / 建议修复”保留首次发现时的分析，仅作历史记录。

| 缺口 | 当前判定 | 实现 |
|---|---|---|
| 1 离开/结算/超时音频与队列恢复 | 已关闭 | `EndManiaRun` |
| 2 谱面封面回填 | 已关闭 | `RestoreQueueCovers` |
| 3 browser/ui_rev 刷新 | 已关闭 | `OverrideManiaBrowserRows` |
| 4 8 秒超时 keep-alive | 已关闭 | `PublishProgress` |
| 5 生命周期请求号校验 | 已关闭 | `ManiaRequestMatches` |
| 6 队列传输隔离 | 已关闭 | `ManiaOwnsPlayback` |
| 7 上游谱面目录候选 | 已关闭 | `ManiaChartRoots` |
| 9 本地谱面 160 行 | 已关闭 | `MaxLocalRows` |
| 10 活动根切换清封面缓存 | 已关闭 | `SetRunRoot` |
| 12 prepare Busy | 已关闭 | `EnterBusy` |

保持未改（有意差异 / 未验证）：#8（部分有意 / 未验证）、#11（有意拆分，可不改）、
#13（可接受的自愈延迟）、A（有意差异）、B（游戏侧 / 有意差异）。这几项不属于本次修复范围，
判定沿用第 0 / 3 / 4 节的原文；#8 的“重启后错误帧”仍无实现，cross-root 会话清理仅覆盖活动根。

截图豁免（AGENTS.md §4）：docs/window.png 未更新：本分支没有新增或重排界面控件，只改变 mania 生命周期/封面/浏览器行与状态栏版本串；截图不用于校验版本号。

复核依据：`cmd /c build.bat` Full + Lite + Verify 全绿；`tests/Verify.cs` 的
`CheckManiaCouplingFinalGate` 断言六处生产接缝、2.7.0 版本号与本节判定，
Task 1–7 的 RED/GREEN 日志见 `.superpowers/sdd/2026-12-14-mania-coupling-fix/`。
