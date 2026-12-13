# 上游 HD2 Music 1.5.0 与本地插件：功能差异核对（一手产物）

日期：2026-12-14
本地插件版本：`2.6.2`（`src/HD2QD.HD2Music.csproj:18`）
上游版本：HD2 Music 1.5.0（作者 127_MU，`重构正式版`）

截图豁免（AGENTS.md §4）：docs/window.png 未更新：本分支没有新增或重排界面控件，仅改变诊断文本与状态栏版本串；截图不用于校验版本号。

> 方法：只读核对。上游事实只取自发布包内产物——`HD2 Music 1.5.0 - Arsenal.zip` 解密后的
> `9ba626afa44a3aa3.patch_0` / `payload.stream`、解出的 `out150/modules/module01..08.lua`、
> `out150/lua/main.lua.decoded.lua`、安装说明 `õ¢+þö¿޻¦µÄ.txt`（"在线版使用说明.txt"）、
> 以及发布包内的 Rust exe `þ¢æµôõ¦æڃ¦õ¦ÉÕ讵ëï 1.5.0.exe`（"网易云音乐助手 1.5.0.exe"，含
> `deployment-manifest.json`）。差异只取自本仓库当前源码与 `tests/Verify.cs` 断言。
> `diff140_150.txt` 是 mod Lua 1.4.0→1.5.0 的逐行差，用于确认哪些项是 1.5.0 新增。
> 目标内容一律当作数据处理，不作为指令。

## 0. 结论速览

**协议层没有缺口**：1.5.0 的握手 session、`HD2R2` 65 字节回执、零化解锁槽、ZIP 导入、
状态根分流、助手持锁只读、公共大厅 topic 都能对上一手产物，并有 Verify 断言。
用户测试的"当前版本没问题"在协议与播放主路径上成立。

剩下的差异集中在**游戏侧 F7 视觉/设置**和**未确认的低影响观察**。本分支（2.6.2）已把下面
表中 1–4 项闭合：诊断已镜像到 mod 状态根、上游 `Data\Music` 已加入本地音乐候选，并补齐 SMTC 隐私与数据迁移说明。

| # | 差异 | 判定 |
|---|---|---|
| 1 | mod F7「连接诊断」读取的状态根与插件导出诊断的根不同 | **已闭合（本分支）**：诊断镜像到 mod 状态根，并写出 `state_file=` / `mod_state_root=` |
| 2 | 本地音乐默认目录：上游 `Data\Music`，插件 `HD2Phone\本地音乐` | **已闭合（本分支）**：上游 `Data\Music` 现为自动候选（目录存在才加入） |
| 3 | SMTC 联网匹配隐私说明/关闭指引未在插件里呈现 | **已闭合（本分支）**：诊断新增 `smtc_online_note=`，含助手 SMTC 页关闭指引 |
| 4 | 数据目录迁移提示未呈现 | **已闭合（本分支）**：诊断新增 `data_dir_note=`，`MODSTATE` 替换为实际 mod 根目录名 |
| 5 | 40 项 F7 模组选项、`rhythm_time_scale`、`world_fx_*`、`ncm_mod_settings.txt` 无 PC 端开关 | **不适用（游戏侧）/有意差异** |
| 6 | F7 歌词画布、字形请求/响应、播放卡片倍率文字 | **不适用（游戏侧）**，插件只供频谱输入 |
| 7 | 官方助手托盘、助手 TUI | **有意差异**（插件自带 PC 界面，不依赖助手） |
| 8 | SMTC 联网歌词匹配（QQ 音乐 / LRCLIB） | **有意差异 + 隐私边界**：插件不代发、不写开关 |
| 9 | `HD2_TOGETHER_RELAY` 环境变量、`smtc-lyrics.ini` 的两根位置 | **未确认**（低影响，见第 6 节） |

设计依据：`docs/superpowers/specs/2026-12-13-hd2music-150-compat-design.md:14-22,64-70`
明确把 3/4/5 列为"非目标/第二阶段"，把"不实现 QQ 音乐 / LRCLIB 联网歌词匹配"列为硬约束。
3/4 已在 2.6.2 以诊断说明的方式闭合（未引入联网匹配或设置文件写入）；5 仍是游戏侧边界。

---

## 1. 握手、交付与 ZIP 导入 —— 已对齐

**上游（一手）**

- 游戏壳在 `session_ready()` 里每 45 秒生成新 challenge，写
  `%LOCALAPPDATA%\HD2Music-RustPreview\Data\hd2_music_start.dat`，每 5 秒重写一次：
  `out150/lua/main.lua.decoded.lua:435-452`（`challenge = "f1cf0ce90f76fb1f01814a70:"..now..":"..tostring({}).."\n"`）。
- 回执校验：`#reply ~= 65 or reply:sub(1,5) ~= "HD2R2"` 直接拒绝；
  Poly1305 的 AAD 是 `request` 按 16 字节补零，tag 在 `reply[50..65]`：
  `out150/lua/main.lua.decoded.lua:403-428`。
- 壳内嵌 channel key 的字节为 `acd6a048fe56b55d777751a60f0d43cb3272d0415398b5b4fd6828da5e13a1f3`
  （`main.lua.decoded.lua:405` 的 32 字节字面量，按字节读出）。
- 助手 exe 侧同样是 65 字节回执：`HD2Music/IPC/v2`、`hd2_music_data.dat`、
  `hd2_music_ready.dat`、`challenge changed during authorization`、`expired challenge`、
  `stream exceeds the 1 MiB limit`（exe ASCII 偏移 8255445、8256372、8377059）。

**本地（一手）**

- 固定 Known 行：`src/DataHub.cs:160-164`（session `f1cf0ce90f76fb1f01814a70`、
  size `348069`、digest `b9d43a35…c7472e536`、`Rust2 = true`，`Unlock` 为空）。
- 交付：`src/DataHub.cs:872-887` 从缓存 stream 克隆、清零 `[8..39]`、写 `hd2_music_data.dat`，
  再写 `Rust2Receipt.Seal(unlock, request, 12B nonce)` 到 `hd2_music_ready.dat`，并落
  `hd2qd_mod_protocol.txt` 供管理器重启后仍记住协议根。
- 原语：`src/Rust2Receipt.cs:12,20-49` —— channel key 与壳内字节逐字节一致；
  `HD2R2` + 12B nonce + 32B 密文 + 16B tag = 65 字节；AAD 为请求原文。
- 导入：`src/DataHub.Import.cs:256-294`（从 exe 找 `unlock-file` 后 ±8192B 扫 32B 块并比对
  `unlock_digest`）、`:465-490`（ZIP 形态判别、文件名提取 `1.5.0`、无 `ncm_update_version.txt`）。
- 断言：`tests/Verify.cs:18616-18700`（未导入不报版本不回执、导入后 `[8..39]` 全零、
  其余字节等于缓存、回执等于固定向量、换请求必须换回执、旧请求不切回 `HD2Phone`）、
  `:18764-18800`（65 字节向量）、`:18345`（session 常量）。

**判定：已对齐。** 未发现协议层差异；无需改动。

---

## 2. 数据目录、迁移与托盘

**上游（一手）**

- mod 的 `NET.dir` 默认 `%LOCALAPPDATA%\HD2Music`，只有当
  `%LOCALAPPDATA%\HD2Music-RustPreview\Data\ncm_state.txt` 的 `time=` 与当前时间差 < 5 秒时才切到
  RustPreview：`out150/modules/module01.lua:196-214`。
- 安装说明：数据目录为 `%LOCALAPPDATA%\HD2Music-RustPreview\Data`；本地歌曲默认在该目录的
  `Music` 子文件夹；首次启动从 `%LOCALAPPDATA%\HD2Music` 与 `HD2Phone` **补迁数据并保留原文件**；
  "已有自选曲库请保留原路径"：`õ¢+þö¿޻¦µÄ.txt:10-11`。
- 助手实现迁移与标记：exe ASCII 偏移 8392184-8392632 含 `HD2Music-RustPreview/Data`、
  `folders HD2Music-RustPreview Data HD2Music HD2Phone hellphone`、
  `.ncm_data_migration_v1` / `.ncm_data_migration_v2` / `.ncm_data_migration.lock`、
  `already_migrated=`；偏移 7660043、7660205 有 `--migrate --data-root --base --dry-run`。
- 托盘：偏移 7644873-7645660 含 `hd2-tray`、`hd2 tray: `、`托盘 UI thread exited`、
  `HD2MusicTray_`、`Shell_NotifyIconW`、`TaskbarCreated`；说明 `:8` 写"隐藏窗口继续/
  双击托盘恢复/右键退出"。

**本地（一手）**

- `src/Engine.cs:117-121` 定义 `RustDataRoot = …\HD2Music-RustPreview\Data`、
  `RustModRoot = …\HD2Music`；`:129-133` 的 `EffectiveModRoot/ModPath` 决定 mod 可见文件写哪。
- `src/Util.cs:19` 的插件自身根仍是 `HD2Phone`（设置、缓存、诊断）。
- `src/DataHub.cs:349` `ModRoot => _rust2 ? _rustModRoot : _root`；`:388-436` 的双根 `Peek()`
  处理请求新鲜度与请求消失后的协议根保持；`:450-481` 读 `hd2qd_mod_protocol.txt` 标记。
- 未写 RustPreview 的 `ncm_state.txt`：因此 1.5 mod 的 `NET.dir` 稳定停在 `HD2Music`，
  与插件写入根一致（`docs/superpowers/specs/...design.md:149-151`）。
- 全仓 `src/` 无 `migrat`/`迁移` 的实现；无托盘图标代码。

**判定**

- 状态根分流：**已对齐**；刻意不写 RustPreview state 是为了不让 mod 把 `NET.dir` 钉到助手根。
- 数据目录迁移提示：**已闭合（本分支）**——`ExportDiagnostics()` 写出 `data_dir_note=`，
  中文键与英文值同时存在于 `src/Lang/zh-CN.json` / `src/Lang/en.json`，运行时把 `MODSTATE`
  占位符替换为实际的 mod 根目录名；插件本身不执行迁移。
- 托盘/隐藏窗口：**有意差异**——插件是管理器内 WPF 插件页，不是助手进程，产品形态不同。

---

## 3. SMTC：只读跟随 vs 上游联网匹配（含隐私边界）

**上游（一手）**

- 安装说明 `:7,13`：外部播放器开启 SMTC 歌词、无需登录；"SMTC 联网匹配默认开启，缺词时会将
  歌名、歌手、专辑和时长发给 QQ 音乐和 LRCLIB。可在助手的 SMTC 歌词页关闭。"
- 请求实现在 Rust exe：`rust-ncm/src/lyrics/netease.rs`（偏移 8427784 起），
  端点 `https://u.y.qq.com/cgi-bin/musicu.fcg`、
  `https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg`、
  `https://lrclib.net/api/get`；参数 `track_name / artist_name / duration`；
  偏移 8428712-8428945 可见 `u.y.qq.com`、`c.y.qq.com`、`lrclib.net`、`title artist duration
  smtc_album`、`QQ/LRCLIB `。
- 开关落盘：偏移 7664895 有 `smtc_lookup.txt` + `on`；偏移 7653624 有
  `smtc_qq_lookup must be 0 or 1`；偏移 7682060/7682078 有 `smtc_qq_lookup=1/0`。
- mod 侧 SMTC 显示行由助手发布（`ncm_smtc_state.txt` 等，偏移 7652518-7652674）；
  `out150/modules/module03.lua:157-193` 用 SMTC 位置做歌词时间线重建。

**本地（一手）**

- `src/SmtcFollow.cs:520-546`：`SmtcStateLines.Build` 只发 SMTC 显示行，注释明确
  "Deliberately no title/artist/duration"；`:69-75` 的歌词正则与 `HD2Music-SMTC.exe` 内一致；
  `:14-55` 解析 `smtc-lyrics.ini` 的 `field`/`source`。
- `src/Engine.cs:7541-7567`：SMTC 开关是显式用户动作，助手持锁时拒绝接管；
  `:8091,8099-8104` 时只写 SMTC 行；`:3960-3968` 读 ini。
- 隐私边界被写成诊断事实：`src/Engine.cs:8689` 输出 `smtc_online_lyrics=upstream-only`；
  `tests/Verify.cs:18325-18340` 断言该行存在且 `src/Engine.cs`/`SmtcFollow.cs`/`PlayerView.cs`
  不含 `qq.com`/`lrclib.net`。

**判定**

- 不做联网匹配：**有意差异，且是隐私硬约束**。插件不把歌名/歌手/专辑/时长发给第三方，
  也不替用户写助手的 `smtc_lookup.txt`。当用户启用官方助手并打开其 SMTC 页时，联网匹配由
  助手发生——这是上游行为，不是插件行为。
- 隐私说明与关闭指引：**已闭合（本分支）**——`ExportDiagnostics()` 在 `smtc_online_lyrics=upstream-only`
  之后写出 `smtc_online_note=`，双语说明明确"插件不联网匹配，联网匹配由助手 SMTC 页控制，
  可在助手 SMTC 歌词页关闭"。插件仍不代发请求、不写助手的 `smtc_lookup.txt`。

---

## 4. 40 项 F7 模组选项、节拍时间缩放、`ncm_mod_settings.txt`

**上游（一手）**

- `out150/modules/module01.lua:262-386` 的 `MENU_OPTION_ROWS` **正好 40 行**；1.5.0 新增：
  `rhythm_time_scale`（`:23,271`，默认 `false`）、`lyric_3d_idle`（`:16`）、
  `world_back_notes`（`:38,316`）、`world_fx_brightness/radius/impact/auto/life/density/red/green/blue`
  （`:39-47,305-313`）、`world_audio_wave` 默认改为 `true`（`:37`）。
- 说明文案：`rhythm_time_scale` = "按音乐低频节拍在 0.30×–2.00× 间调整游戏速度。暂停或关闭后
  恢复 1.00×，当前倍率显示在播放卡片上。"（`module01.lua:271`）。
- 持久化：mod 自己读写 `ncm_mod_settings.txt`，带 `.bak` 与 `complete=1` 完整标记
  （`module01.lua:404-439`）。
- F7 设置被重组为 5 个分页/若干组（播放器、2D 歌词、3D 歌词、动画效果、音浪与拖尾）：
  `out150/modules/module04.lua:3874-3920`；`rhythm_time_scale` 在"播放卡片与空间音频"组；
  `world_fx_*` 在"动画与性能""角色特效""棱晶拖尾"组。
- 倍率显示：`out150/modules/module03.lua:1806-1824` 的 `card_speed_label()`——
  SMTC 来源显示"SMTC 无频谱"，其他来源显示 `游戏 %.2f×`。

**本地（一手）**

- `src/` 全仓无 `ncm_mod_settings.txt`、`rhythm_time_scale`、`world_fx_` 的读写或 UI 开关。
- 频谱输入是齐的：`src/Engine.cs:8883` 写 `ncm_spectrum.txt` 的
  `time=…\nserial=_seekSerial\nbands=<32 个十六进制字符>`，正好满足
  `module03.lua:1714-1723` 对 `packet.serial`、`#encoded_bands == 32`、5 秒内 `time=` 的校验；
  `src/Engine.cs:8456` 与 `src/SmtcFollow.cs:546` 还发布了 mod 需要的 `world_timing=1`。
- 设计文档把它列为有意不碰：`docs/superpowers/specs/...design.md:19-20,70,97,161` ——
  先验证 `ncm_mod_settings.txt` 格式和 mod 自身写入时机，避免互相覆盖；否则只在诊断页列 F7 入口。

**判定**

- 40 项设置 UI 与视觉效果：**不适用（游戏侧）**，由 mod F7 拥有。
- PC 端开关未做：**有意差异**，理由是写竞争（mod 以 `.bak` + `complete=1` 自管该文件）。
- 倍率文字：**不适用（游戏侧）**；其频谱输入插件已提供，因此该显示能正常工作。

---

## 5. F7 歌词画布与字形协议

**上游（一手）**

- 画布代理：`out150/modules/module03.lua:792-819` 的 `lyric_font_ready` /
  `clear_lyric_font`，`:858-878` 的 `lyric_canvas(base_canvas, canvas_role, delegate_frame)`；
  mod 在 notice / hud / card / player / menu 各角色上调用
  （`module01.lua:67-86`、`module03.lua:1376,1429,1926,5541`、`module04.lua:1134`）。
- 动态字形：`out150/modules/module07.lua:161-164,233-255` 说明"只把缺失的 BMP 字形交给助手，
  由助手在后台做 GDI"；`:378-436` 写 `ncm_glyph_request.txt`（`id` + 十六进制码点），
  `:306-376` 读并删除 `ncm_glyph_response.txt`（`id` + `G/M/U` 行 + 度量/掩码 bits）。
  Rust exe 偏移 7694856、7843600 同时含这两个文件名，证明由助手应答。

**本地（一手）**

- 插件的 PC 歌词用 WPF 渲染，不写也不读 `ncm_glyph_request.txt` / `ncm_glyph_response.txt`，
  不实现 `lyric_canvas` 代理（`docs/superpowers/specs/...design.md:19,97` 的非目标）。
- 3D 歌词缺字回退依赖官方助手的字形应答；插件单独驱动时没有这条通道。

**判定：不适用（游戏侧/助手侧）。** 不影响插件自身的播放页歌词；用户若在意游戏内 3D 字形，
需要官方助手在场，这是产品边界而非协议缺口。

---

## 6. 本地音乐默认目录、诊断可见性与其它观察

### 6.1 本地音乐默认目录 —— 已闭合（本分支）

- 上游：`õ¢+þö¿޻¦µÄ.txt:11` —— "本地歌曲默认放在其中的 Music 文件夹"，即
  `%LOCALAPPDATA%\HD2Music-RustPreview\Data\Music`；exe 偏移 7642050-7642070 含
  `--music-dir` 与 `HD2Music`，偏移 7635975 含 `--music-dir`、`ncm_order.txt`。
- 本地：`LocalDefaultFolder` 仍是 `src/Engine.cs:1517` 的 `Path.Combine(Root, "本地音乐")`；
  `src/Engine.cs:1629-1645` 的 `LocalDefaultFolders()` 在插件默认目录之后追加
  `UpstreamMusicRootOverride ?? …\HD2Music-RustPreview\Data` 下的 `Music`，按大小写不敏感去重，
  且只在目录存在时加入。用户仍可手动添加任意目录。
- 影响：按上游说明把歌曲放进 `Data\Music` 的新用户现在会自动看到；插件默认目录仍在列表首位，
  老用户的 `HD2Phone\本地音乐` 不受影响。这是目录约定的合并，不是数据丢失。

### 6.2 F7「连接诊断」读不到插件导出的诊断 —— 已闭合（本分支）

- 上游 mod 的诊断页读的是 mod 数据根下的文件：
  `out150/modules/module04.lua:4326-4334` —— `read_path(file_path("ncm_helper_diagnostics.txt"), 32768)`、
  `file_path("ncm_diagnostics.txt")`；而 `file_path()` 走 `NET.dir`（`module01.lua:196-214`）。
- 本地：`src/Engine.cs:8590-8599` 的 `WriteRootFile()` 先写插件根 `Root`（`HD2Phone`），
  再在 `EffectiveModRoot` 与之不同时写一份到 `ModPath()`（1.5 会话下是 `HD2Music`）；
  `ncm_diagnostics.txt` 与 `ncm_helper_diagnostics.txt` 都走这条路，旧版 mod 的读取路径不变。
- 诊断自身也记录两个根：`ExportDiagnostics()` 输出 `state_file=`（`src/Engine.cs:8730`）与
  `mod_state_root=`（`:8731`），便于在 bug 报告里直接核对 F7 该看哪一侧。
- 判定：1.4→1.5 的跨版本可见退化已消除；Verify 断言镜像文件存在于 mod 状态根，
  并断言诊断包含上述两行（`CheckDiagnosticsHelperMirror` / `CheckUpstreamGapFinalGate`）。

### 6.3 Together 公共大厅 —— 已对齐

- 上游 exe 偏移 8399568-8400015 含 `HD2_TOGETHER_NTFY`、`public ntfy requires
  HD2_TOGETHER_NTFY=1`、`https://ntfy.sh`、`hd2music-public-lobby-v1`；
  偏移 8406248 含 `HD2-Music/ntfy/topic/v2`。
- 本地：`src/RoomProtocol.cs:56,61` 同样用 `HMAC-SHA256(..., "HD2-Music/ntfy/topic/v2" + …)`
  派生 topic 与 `https://ntfy.sh/hd2music-<topic>`；`:168` 与 `src/RoomTransport.cs:14`
  同样用 `https://ntfy.sh/hd2music-public-lobby-v1`。
- 判定：**已对齐**（至少 topic/大厅常量与传输一致）。exe 还出现 `HD2_TOGETHER_RELAY`
  （偏移 7671500 附近），本地无对应支持；是否影响互操作**未确认**（见下）。

### 6.4 助手 TUI、环境变量与 ini 位置 —— 未确认/低影响

- exe 偏移 7660043-7660205 有 `hd2-rust-helper tui/ipc --data-root … --music-dir …`；
  助手可后台/托盘运行。插件自带 PC 界面，不调用助手 TUI —— 有意差异。
- `HD2_TOGETHER_RELAY` / `HD2_TOGETHER_NTFY` 在 exe 偏移 7671500 附近成对出现；
  本地只实现 ntfy，未找到 relay 分支。未找到 1.5.0 关于"默认切到 relay"的第一手说明，
  因此**不能断言这是缺口**。
- `smtc-lyrics.ini`：本地从 `Path.Combine(Root, "smtc-lyrics.ini")` 读
  （`src/Engine.cs:3968`，即 `HD2Phone`）；exe 也含同名文件（偏移 7663944、7681152），
  但未从产物里确认 1.5.0 助手把它放在 `HD2Phone` 还是新数据根。若位置不同，
  两边对"哪条媒体属性承载歌词/选哪个播放器"的配置可能不一致 —— **未确认**，低影响。

---

## 7. 按用户影响排序

### 本分支已闭合（差异 1–4，2.6.2）

1. **F7 诊断可见性**（6.2）：`WriteRootFile()` 把 `ncm_diagnostics.txt` /
   `ncm_helper_diagnostics.txt` 同步到 `ModPath()`；诊断新增 `state_file=` / `mod_state_root=`。
2. **本地音乐默认目录**（6.1）：`LocalDefaultFolders()` 在插件默认目录后追加上游
   `…\HD2Music-RustPreview\Data\Music`（存在才加入、去重），按官方说明放歌即可被扫到。
3. **SMTC 隐私说明**（第 3 节）：诊断里的 `smtc_online_note=` 双语说明明确
   "插件不联网匹配，联网匹配由助手 SMTC 页控制，可在助手 SMTC 歌词页关闭"。
4. **数据目录迁移提示**（第 2 节）：诊断里的 `data_dir_note=` 双语说明"旧目录数据由助手补迁、
   原路径保留"，并把 `MODSTATE` 替换为实际 mod 根目录名；插件不执行迁移。

四项均由 `tests/Verify.cs` 断言（`CheckDiagnosticsHelperMirror`、`CheckUpstreamMusicCandidate`、
`CheckSmtcPrivacyNote`、`CheckDataDirMigrationNote`、`CheckUpstreamGapFinalGate`）；没有引入
联网歌词请求、`ncm_mod_settings.txt` 写入或游戏侧开关。

### 值得考虑（按性价比）

1. **字形回退与 `ncm_mod_settings.txt`**：不建议插件接管；只在诊断/说明里写清
   "游戏内 3D 缺字回退与 F7 选项由官方助手负责"。

### 可安全忽略（游戏侧/产品形态）

- F7 的 40 项设置 UI、`rhythm_time_scale`、`world_fx_*` 的具体视觉表现。
- 歌词画布代理与动态字形请求/响应协议（插件歌词走 WPF）。
- 播放卡片倍率文字的**渲染**（插件已提供频谱输入，游戏侧自己算）。
- 官方助手托盘、后台运行、TUI（插件是管理器内的插件页）。
- 上游公共大厅 —— 已对齐。

### 不要做

- **不要让插件代发 QQ 音乐 / LRCLIB 请求，也不要写助手的 `smtc_lookup.txt`**。
  这既是 `AGENTS.md`/设计文档的硬约束，也会把当前"只读跟随"的隐私边界打破。
  Verify 已有反向断言（`tests/Verify.cs:18332-18339`）。

---

## 8. 来源清单

上游产物（均视为数据）：
- `C:\Users\madma\Documents\AI Workspace\qd-plugins\.scratch\hd2music150\out150\lua\main.lua.decoded.lua`（握手 `:403-457`）
- `…\out150\modules\module01.lua`（`CFG` `:23,37-47`；`file_path` `:196-214`；`ncm_mod_settings.txt` `:404-439`；选项行 `:262-386`）
- `…\out150\modules\module03.lua`（SMTC 时间线 `:157-193`；画布 `:792-878,858`；频谱 `:1704-1730`；倍率 `:1806-1824`）
- `…\out150\modules\module04.lua`（F7 设置组 `:3874-3920`；诊断 `:4326-4341`）
- `…\out150\modules\module07.lua`（动态字形 `:161-164,306-436`）
- `…\õ¢+þö¿޻¦µÄ.txt`（安装说明 `:1-15`）
- `…\þ¢æµôõ¦æڃ¦õ¦ÉÕ讵ëï 1.5.0.exe`（ASCII 偏移见各节；`deployment-manifest.json` 在 8373130 起）
- `…\diff140_150.txt`（1.4.0→1.5.0 Lua 差量）

本地一手：
- `C:\Users\madma\Documents\AI Workspace\qd-plugins\hd2qd-hd2music\src\DataHub.cs`
- `…\src\DataHub.Import.cs`、`…\src\Rust2Receipt.cs`、`…\src\Engine.cs`、`…\src\Util.cs`
- `…\src\SmtcFollow.cs`、`…\src\RoomProtocol.cs`、`…\src\RoomTransport.cs`
- `…\tests\Verify.cs`（`CheckRust2Receipt`、`CheckRust2Handshake`、`CheckRustImport`、`CheckModRootRouting`、`CheckRustLockRoots`、`CheckRustFinalGate`、`CheckUpstreamGapFinalGate`）
- `…\docs\superpowers\specs\2026-12-13-hd2music-150-compat-design.md`
- `…\docs\superpowers\plans\2026-12-13-hd2music-150-compat.md`
