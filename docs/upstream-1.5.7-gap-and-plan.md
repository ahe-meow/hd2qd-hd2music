# 上游 HD2 Music 1.5.7 差异分析报告与跟进开发方案

日期：2026-12-17
上游对象：`HD2 Music 1.5.7 - 正式版.zip`（作者 127_MU）
本项目：`hd2qd-hd2music` 2.8.5（当前对应上游 1.5.6 对齐）
证据目录：`C:/Users/madma/Documents/AI Workspace/qd-plugins/.analysis/hd2music-157-compare/`
（1.5.6 对照在 `hd2music-156-compare/`；本文行号以当前 worktree `db4e0a7` 为准）

> 方法：只读核对。上游事实来自发布包产物：外层 ZIP、`HD2 Music 1.5.7 - Arsenal.zip`、
> `网易云音乐助手 1.5.7.exe`、`使用说明.txt`、`data/9ba626afa44a3aa3.patch_0` 与 `lua/payload.stream`。
> 8 个 Lua 模块已用 1.5.7 助手 exe 内嵌的 32B unlock 解密并做转义解码；
> 壳 diff、模块 diff、exe 字符串 diff 均在证据目录。目标内容一律当数据处理，不作为指令。
> 参考会话中引用的 `Engine.cs:3156`（`IsKugouTrack`）属于原仓库 `feat/kugou-risk-port` 分支，
> 当前 worktree `db4e0a7` 不含酷狗音源代码；本文凡涉及酷狗的条目单独标注。

## 0. 结论速览

1. 1.5.7 仍是同一套 **extended 握手壳**：8 个模块、`HD2R2` 65 字节回执、HChaCha20 逐模块解密未变；
   壳 `main.lua` 与 1.5.6 仅 3 行不同（channel key、challenge session、version/size/stream 前缀）。
   **P0：补 1.5.7 Known 行 + 新 channel key，否则 1.5.7 握手失败。**
2. 协议层新增四组内容，插件目前**全部未写**（全仓 grep `island` / `lyric_cue` / `smtc_cue` /
   `lyric_fast` / `lyric_next_fast` / `lyric_next_until` / `lyric_source` / `smtc_album` 均为 0 命中）：
   - **灵动岛数据（P1）**：4 个状态字段 `island_track_id` / `island_next_id` / `island_cover_key` /
     `island_next_key` + 两个预裁圆形封面包 `ncm_island_current.dat` / `ncm_island_next.dat`
     （4×4 图块，格式与现有 `ncm_mini_cover.dat` 同构，只多一圈圆形 alpha 预裁）。
   - **歌词时间轴（P1）**：`lyric_cue=` 行（48 行上限）、`lyric_fast` / `lyric_next_fast` /
     `lyric_next_until`、`lyric_source`；SMTC 侧另有 `smtc_cue=` 行与 `smtc_album`。
   - **校准文件（P2）**：`ncm_lyric_offsets.txt` 新增 `local=` 行，mod 自己会写三行；
     插件当前只读写 `netease=` 与 `smtc=`，**会丢掉 mod 写的 `local=`**，且 `lyric_offset=` 只发 netease 值。
   - **本地曲库（P2）**：上游扩展名从 8 种扩到 23 种；支持文件级多选添加。
3. 已对齐、无需改协议：
   - 每日推荐开始播放后队列刷新：`StartStation("daily")` 清队列并 `_queueRevision++`（`Engine.cs:6812` 起）。
   - 在线续播补封面：`Engine.cs:3125-3160` 已对缺 `CoverUrl` 的在线历史行批量补全；
     参考会话说的“跳过酷狗曲目”只存在于 `feat/kugou-risk-port`（`IsKugouTrack`），本分支无此问题。
   - `sample_at`、`lyric_sync`、`lyric_now`、`lyric_refill`、`world_timed` 是 mod 内部/既有字段，无需插件新增；
     `ncm_cover_preview.dat` 仍被 `cover_colors()` 读取，必须保留。
4. 其余（灵动岛绘制、伸缩/逐字动画、3D 快速句、F7 资源管理、暂停收起淡出、SMTC 歌词上岛）在 mod 侧；
   插件只负责把上面列出的状态字段与文件写对。

## 1. 发布包与产物清单

### 1.1 外层 ZIP（`HD2 Music 1.5.7 - 正式版.zip`，25,348,053 B）

| 条目 | 大小 (B) | 备注 |
| --- | ---: | --- |
| `HD2 Music 1.5.7 - Arsenal.zip` | 19,883,382 | 内层游戏侧包 |
| `网易云音乐助手 1.5.7.exe` | 13,324,512 | Rust 助手（unlock 偏移 9,606,827） |
| `使用说明.txt` | 3,154 | 仅含 1.5.7 更新日志 |

### 1.2 内层 Arsenal

| 文件 | 大小 (B) | 备注 |
| --- | ---: | --- |
| `data/9ba626afa44a3aa3.patch_0` | 13,347,776 | 混淆壳 Lua |
| `lua/payload.stream` | 443,207 | 前 8 字节 `0790edb0dd1a4fec`，`[8:40]` 全零（extended） |
| `manifest.json` | — | 描述串版本 1.5.7 |

### 1.3 本次分析产物（`.analysis/hd2music-157-compare/`）

- `157/`：解压后的外层 + 内层、`lua/lua/main.lua`（壳）、`lua/payload.stream`、`modules/module1..8.lua(.decoded.lua)`。
- `module-diffs-decoded/module*.diff`：1.5.6 → 1.5.7 解码 diff（module3 1,868 行、module7 639 行、module4 304 行、
  module2 213 行、module8 145 行、module1 71 行；module5/6 无变化）。
- `shell-diff.txt`、`exe-strings-added.txt` / `exe-strings-removed.txt`。

模块大小（解码后，B）：m1 21,799、m2 48,418、m3 169,585、m4 266,219、m5 15,029、m6 5,791、m7 188,175、m8 25,678。

## 2. 上游 1.5.7 用户可见变化与归属

来自 `使用说明.txt` 更新日志：

| 变更 | 归属 | 插件侧关联 |
| --- | --- | --- |
| 新增灵动岛显示模式（`lyric_2d_style=2`，与音乐卡片切换，展示当前/下一首封面、歌词、频谱） | mod 绘制 | 依赖 `island_*` 字段与两个岛封面包（§4.2） |
| 灵动岛支持 SMTC 歌词与 2D 歌词、跟随封面配色/可关自动取色 | mod | `lyric_source` / `smtc_album` 参与 SMTC 时间线身份（§4.3） |
| 长短歌词交替伸缩动画、密集换句平滑过渡 | mod | `lyric_cue` 的 `motion` 列 + `lyric_fast` / `lyric_next_fast`（§4.3） |
| 逐字高亮、单行长歌词、切歌动画优化 | mod | `lyric_cue` 的 `marks` 列（沿用 `lyric_marks` 格式） |
| F7 开关/场景切换绘制资源管理，降低灵动岛展开闪退 | mod | 无 |
| 暂停时灵动岛收起淡出，继续播放展开 | mod | 无（读 `state`） |
| 修复在线续播封面缺失（助手补齐当前和下一首） | 助手 | 插件已对齐（§5 #14） |
| 本地曲库多选添加音乐文件、扩展音频格式 | 助手 | **P2 缺口**（§6.5） |
| 修复每日推荐播放后队列未同步刷新 | 助手 | 已对齐（§5 #13） |

## 3. 握手与常量核对

### 3.1 壳 diff（`shell-diff.txt`，1.5.6 → 1.5.7 仅 3 行）

| 位置（1.5.7 壳 `main.lua`） | 1.5.6 | 1.5.7 |
| --- | --- | --- |
| `:165` channel key | 字节 `109,238,…` → `6dee1228…9cef5` | 字节 `120,094,125,…` → `785e7d7ddfdb8f24216aed0f6e056cd3daa39b3f53c91e3244719eb593c2aea6` |
| `:203` challenge | `bf30acc9dd7e061f17d65e45:` | `ecad73a94ead3e0b8a438f78:` |
| `:69915` protected_entry | 1.5.6 / 382363 / 前缀 `da702a09ebe11e7e` | 1.5.7 / 443207 / 前缀 `\007\144\237\176\221\026\079\236`（`0790edb0dd1a4fec`） |

### 3.2 32 字节 unlock 反查（已用脚本复核）

- 1.5.7 助手 exe 中 `unlock-file` 锚点偏移 `9,606,806`，其后 21 字节处 32B 块：
  `26846b0bf211ad60d90e3ffda6b5058dc49c1cdfa6b9840422ac7643d53a4099`
- `sha256(unlock) = d5853582b550f2908a6266d2c09cc183e36bb5be1fb4338e4db1458d9597e89f`
- `sha256(payload.stream) = 6bd8e92e0e776ef3ed63b114545dae1acb56a99c8cda1048bf12ce1f74fc636f`，大小 443,207，`[8:40]` 全零。
- 导入路径 `ParseRustManifest`（`unlock-file` ±8192 窗口扫 32B 摘要）对 1.5.7 直接成立。

### 3.3 建议新增的 1.5.7 Known 行（与 `src/DataHub.cs:213-214` 的 1.5.6 行同形）

| 字段 | 值 |
| --- | --- |
| Session | `ecad73a94ead3e0b8a438f78` |
| Version | `1.5.7` |
| Size | `443207` |
| Digest | `6bd8e92e0e776ef3ed63b114545dae1acb56a99c8cda1048bf12ce1f74fc636f` |
| Unlock | `26846b0bf211ad60d90e3ffda6b5058dc49c1cdfa6b9840422ac7643d53a4099` |
| UnlockDigest | `d5853582b550f2908a6266d2c09cc183e36bb5be1fb4338e4db1458d9597e89f` |
| Rust2 / Extended | `true` / `true` |
| ChannelKeyHex | `785e7d7ddfdb8f24216aed0f6e056cd3daa39b3f53c91e3244719eb593c2aea6` |

## 4. 协议差异（mod 新读的字段/文件）

核对方法：1.5.6 ↔ 1.5.7 解码模块标识符差 + 1.5.7 助手 exe 字符串表。
`online.send` 命令集合无增删。

| 新字段/文件 | mod 消费位置（1.5.7 解码行号） | 插件现状 |
| --- | --- | --- |
| `island_track_id` / `island_next_id` / `island_cover_key` / `island_next_key` | module3:2360,2369,2610,2631,2633；exe 字符串 1227 | 无写入 |
| `ncm_island_current.dat` / `ncm_island_next.dat` | module2:1473,1628,1633；module3:2599-2649；exe 1287-1288 | 只写 texture/mini/preview |
| `lyric_cue=` 行 | module3:158-186 | 无写入 |
| `smtc_cue=` 行 | module3:163 | 无写入 |
| `lyric_fast` / `lyric_next_fast` / `lyric_next_until` | module3:139-154,375,417-419；module7:4077-4079 | 无写入 |
| `lyric_source`（`netease` / `local` / `qq` / `lrclib`） | module3:162,241,363；exe 1239,1421 | 只写 `source=`（`Engine.cs:10344`） |
| `smtc_album` | module3:240,362,2354；exe 1421 | `SmtcFollow.cs:534-590` 未写（快照已有 `Album`，`:206,994`） |
| `ncm_lyric_offsets.txt` 增加 `local=` 行 | module3:310-345；module4:5309-5322 三来源 UI | `Engine.cs:8231-8278` 只读写 netease+smtc |

### 4.1 既有字段语义（需插件遵守）

- `lyric_index` 为 0-based；`lyric_window_row` 的索引同为 0-based，mod 用 `line[1] == status.lyric_index`
  判当前行（module4:5745）。
- `lyric_marks` 格式 `ms:bytes,ms:bytes,…`（mod `parse_word_marks` 按 `(%d+):(%d+)` 解析，兼容逗号分隔；
  最多 160 个标记，字节数必须落在 UTF-8 字符边界）。插件 `Marks()`（`Engine.cs:10873`）已产出该格式。
- `source=` 仍是助手词汇 `online` / `local` / `smtc`，与 `lyric_source` 是两回事。

### 4.2 灵动岛封面包格式（从 module2/module3 解码得到，插件需精确复刻）

- 文件名：`ncm_island_current.dat`（当前曲）、`ncm_island_next.dat`（下一首）。
- 布局与 `ncm_mini_cover.dat` 完全同构（module2:1219-1229,1350-1353,1401-1405,1460-1463）：
  - 前 65 字节：`64 hex key + "\n"`，状态里的 `island_cover_key` / `island_next_key` 就是这个 64-hex 前缀。
  - 后接 16 块（4×4，`columns=4`，`tile_count=16`），每块 `encoded_tile_length = ceil(22*22*4/3)*4 = 2584` 字节
    （22×22 RGBA 图块，含 1px 采样边，内部 20×20；`texture_size=22, tile_size=20`）。
  - 整包长度 = `65 + 16*2584 = 41409` 字节，mod 严格校验 `#packet == packet_length`。
- **与 mini 的唯一差异**：mod 对岛包跳过自己的圆角遮罩（`preclipped=true`，module2:1473,1633），
  即**圆形 alpha 必须由助手/插件预裁进图块**。mod 的圆角公式（module2:21-72，注释称与助手生成右侧圆形封面的距离公式一致）
  可直接照搬：对 80×80 源图（4 列，`radius = columns*tile_size*0.5 = 40`），像素 (px,py) 的
  `dx = px - 0.5 - radius`、`dy = py - 0.5 - radius`、`coverage = clamp(radius - 0.5 - sqrt(dx²+dy²), 0, 1)`，
  `alpha = floor(255 * coverage + 0.5)`。
- 插件现有 `CoverService.TexturePacket(pixels, 80)`（`src/CoverService.cs:532`，`Mini` 字段来自 `:131-137`）
  已经产出同尺寸 4×4 包；实现上只需为 `CoverService` 增加一个 `round` 变体（对 80×80 源图套上述 alpha 公式），
  key 仍用整包内容 SHA-256 前 64 hex，自然满足 `packet:sub(1,65) == key.."\n"`。
- 状态语义（module3:2354-2369,2600-2660）：
  - `island_track_id`：真实曲目切换标识。只在换曲时变化；mod 比较 `a.current ~= current` 才播放换曲动画。
    空串/缺省时退回 `mini_texture_key` + `ncm_mini_cover.dat`（方形、无圆角），岛右缘会退化。
  - `island_next_id`：下一首标识，空则岛右缘收起（`a.retract`）；与 `island_next_key` 共同驱动小球出现动画；
    若 `island_next_id` 非空但 `island_next_key` 缺失，显示占位唱片。
  - `source=smtc` 时 mod 不读这四个字段（用 `smtc|title|artist|album` 作为身份）；插件只需在自己的播放路径写。
  - 注意：`order=repeat` 且下一首就是当前曲时，`swap.flying = a.queued == current and …` 会误触发飞入动画；
    建议下一首解析为当前曲（或解析不到）时 `island_next_id` 留空。

### 4.3 歌词时间轴字段（module3:119-235,268-305,375-425；module7:4077-4079）

- `lyric_cue=` 行（仅在 `state=="playing"` 且 `lyrics_on!="0"` 时被消费）：
  `i\tt\tstop\tmotion\ttext\ttr\tmarks`，tab 分隔，7 列：
  - `i`：歌词行索引（0-based），必须从 `lyric_index + 1` 起严格连续（`i ~= index + #cues + 1` 即截断）。
  - `t`：该行 `At`（秒，单调不减，首行须 ≥ `position - 0.001`）。
  - `stop`：该行 `until`（秒）；未知或到歌尾用 `-1`；非 `-1` 时须 `stop >= t`。
  - `motion`：`0` 普通 / `1` 短句（`until - t <= 0.560001`）/ `2` 紧跟上一短句（上一行 motion=1 且
    `t - prev.t <= 0.560001` 且索引连续）。
  - `text` / `tr`：正文与译文（单列 ≤ 640 字符）。
  - `marks`：逐字标记，格式同 `lyric_marks`。
  - 上限：48 行、整组 `lyric_cue` 行总字节 ≤ 16 KiB、marks ≤ 4096 字节；超限从尾部截断。
  - mod 自带 `lyric_refill` 续读：当 48 行/16 KiB 用满且最后一 cue 的 `stop - position < 0.25` 时，
    用状态里的 `sample_at` 计算补读时刻；插件无需新增 `sample_at`（缺省回退 `st.t`）。
- `smtc_cue=` 行：格式同 `lyric_cue`，仅当 `source=="smtc"` 且 `lyric_offset==0` 且 `lyric_source` 非空时消费
  （module3:158-163）。用于 SMTC 联网匹配到的时间轴（QQ/LRCLIB）。
- `lyric_fast`（当前句 `1`/`2`，其余值 mod 丢弃）、`lyric_next_fast`（下一句 `1`/`2`）、
  `lyric_next_until`（下一句 `until`，供 module7 3D 预测下一句是否短句）。
  推导规则与 `motion` 相同：当前句 `until - at <= 0.56` 记 `1`；否则若上一句为 `1` 且连续且间隔 ≤ 0.56 记 `2`；
  否则不写（或写 `0`，mod 会清空）。
- `lyric_source`：`netease` / `local` / `qq` / `lrclib`。参与 mod 歌词游标与 SMTC 时间线身份
  （`cursor.provider ~= s.lyric_source` 触发重置），并在 SMTC 侧作为 `smtc_cue` 的准入条件。
  插件现状：网易云播放走 `Api.LyricsFor`（`NeteaseClient.cs:778`），失败时可选 QQ/LRCLIB 回退
  （`NeteaseClient.cs:847-851` → `OnlineLyricFallback.ResolveGated`，`OnlineLyricFallback.cs:39`），
  但回退结果不记录来源；本地播放读同名 `.lrc`（`Engine.cs:8452-8455`）。需要在三处分别打标。
- `smtc_album`：SMTC 行写 `snapshot.Album`（`SmtcFollow.cs:206,994` 已有值）。

### 4.4 `ncm_lyric_offsets.txt` 三来源

mod 1.5.7（module3:310-345，module4:5309-5322）：

- 文件格式固定三行：`local=%d\nnetease=%d\nsmtc=%d\n`，每项 clamp ±3000ms。
- mod 自己的“歌词同步”面板提供 网易云音乐 / SMTC / 本地音乐 三个来源，按当前来源（
  `status.source=="online" → netease`，否则 `status.source`）高亮并编辑。
- 插件现状：
  - `LyricOffsetMs`（`Engine.cs:8231`）只匹配 `netease=`；
  - `SetLyricOffsetMs`（`Engine.cs:8246`）只保留 `smtc=`，写出 `netease=`+`smtc=` 两行——**会抹掉 mod 写的 `local=`**；
  - `RefreshLyricOffset`（`Engine.cs:8282`）与 `Publish`（`Engine.cs:10410`）始终用 netease 偏移，
    本地曲目播放时也用 netease 值；
  - PC 设置页“当前偏移”（`PlayerView.cs:254,3813,4154-4157`）没有来源概念。

## 5. 与本项目逐项比对

本地基线：`src/HD2QD.HD2Music.csproj:18` 版本 2.8.5；`src/PlayerView.cs:622` 版本串 v2.8.5。

| # | 上游行为 | 本地现状 | 判定 |
| --- | --- | --- | --- |
| 1 | 1.5.7 新 session/stream/unlock/channel key | `DataHub.cs:59-231` Known 只到 1.5.6（`:213-214`）；`Rust2Receipt.cs:14-20,74-100` 只有 4 个 channel key | **P0 必改** |
| 2 | 灵动岛 4 个状态字段 | 全仓无 `island` 写入 | **P1 必改** |
| 3 | 两个预裁圆图封面包 | 只写 `ncm_cover_texture.dat`/`ncm_mini_cover.dat`/`ncm_cover_preview.dat`（`Engine.cs:1122-1140`）；`CoverService.TexturePacket`（`:532`）可复用 | **P1 必改** |
| 4 | `lyric_cue=` 前瞻行 | 无 | **P1 必改** |
| 5 | `lyric_fast`/`lyric_next_fast`/`lyric_next_until` | 无 | **P1 必改** |
| 6 | `lyric_source` | 只写 `source=`（`Engine.cs:10344`）；回退来源未记录 | **P1 必改** |
| 7 | `smtc_album` / `smtc_cue=` | `SmtcStateLines.Build`（`SmtcFollow.cs:536-590`）未写；SMTC 联网回退 `ApplySmtcOnlineLyrics`（`Engine.cs:9353`）无来源 | **P1 必改** |
| 8 | 校准文件 `local=` 与三来源 | `Engine.cs:8231-8302` 只认 netease，写文件丢 `local=`；发布 `lyric_offset=` 不区分来源 | **P2 缺口** |
| 9 | 本地扩展名对齐上游 | `LocalExtensions`（`Engine.cs:1818-1819`）仅 8 种；上游 23 种（见 §6.5） | **P2 缺口** |
| 10 | 本地曲库文件级多选添加 | `PickLocalDirectory`（`Engine.cs:1843`）单选且只能选目录；数据模型已支持文件条目（`AddLocalFolder`/`ScanLocal`/`remove_folder` 均有 `File.Exists` 分支） | **P2 缺口** |
| 11 | 1.5.7 F7 歌词同步三来源面板 | mod 侧 UI；插件只需文件三行与正确 `lyric_offset` | 随 #8 闭合 |
| 12 | 灵动岛绘制/伸缩/逐字/3D 快速句/F7 资源管理 | 纯 mod 侧 | 不适用（无协议变化） |
| 13 | 每日推荐后队列刷新 | `StartStation("daily")` 清队列、`_queueRevision++`（`Engine.cs:6863-6875`） | 已对齐 |
| 14 | 在线续播补封面 | `Engine.cs:3125-3160` 批量补 `CoverUrl`；酷狗跳过只存在于 `feat/kugou-risk-port` 的 `IsKugouTrack` | 本分支已对齐；酷狗分支另需去掉 `!IsKugouTrack(t)` 并走酷狗封面查询 |
| 15 | 版本门控（歌词悬停译文等 `>= 1.5.4`） | `PreviewIncludesTranslation`（`Engine.cs:8514`）按版本解析，1.5.7 自动为 true | 已覆盖 |

## 6. 关键发现详情（证据与设计建议）

### 6.1 P0：1.5.7 握手与通道 key

证据：§3；`src/DataHub.cs:213-214`；`src/Rust2Receipt.cs:14-20,74-100`。

改动点：
1. `DataHub.Known` 追加 §3.3 的 1.5.7 行（位置在 1.5.6 行之后）。
2. `Rust2Receipt` 新增 `Extended157ChannelKeyHex = "785e7d7ddfdb8f24216aed0f6e056cd3daa39b3f53c91e3244719eb593c2aea6"` 及静态字节；
   `IsKnownChannelKey`、`KeyFor` 纳入新 key；注释更新为“1.5.0/1.5.3/1.5.4/1.5.6/1.5.7”。
3. 导入路径 `CreateRustRow`（`DataHub.Import.cs:420`）命中 Known 后自动继承 `Extended=true` 与新 `ChannelKeyHex`，
   摘要 pin 不变；无需改握手/回执格式。
4. 无需改 `PreviewIncludesTranslation`。

验收：新增 Verify `Check157Handshake`（仿 `Check156Handshake`，`tests/Verify.cs:28175`）：pin 全部字段、
`sha256(unlock)==unlock_digest`、`Seal` 65B 向量与新 channel key、`CreateRustRow`/`FromStored` 保留 Extended+key、
`Tick()` 端到端写 `data.dat`（`[8:40]` 零）与 `ready.dat`；已知表遍历测试保持通过。

### 6.2 P1：灵动岛数据（字段 + 两个预裁封面包）

证据：§4.2；`module3.lua.decoded.lua:2354-2369,2599-2660`；`module2.lua.decoded.lua:1227-1229,1350-1405,1473,1628-1633`。

设计建议：
1. **状态字段**（`Engine.cs` `Publish` 状态行，`cover_key/cover_texture_key/mini_texture_key` 附近 `:10441-10442`；
   `BrowserRows` 同步镜像，与 `cover_loading` 同策略）：
   - `island_track_id`：当前曲稳定标识，建议 `_currentListId + "|" + (_index+1) + "|" + track.Id`；
     暂停/拖动/校准不改变；切歌才变。无曲目或 blocked 时留空。
   - `island_next_id`：下一首标识（同格式）。用现有 `UpcomingLocked()`（`Engine.cs:669`，不消费 shuffle 计划）
     取首项；FM 或队尾无下一首、或下一首就是当前曲（`repeat`）时留空。
   - `island_cover_key` / `island_next_key`：两个岛包各自的 64-hex key；文件没写出/无封面时留空。
2. **封面包生成**（`src/CoverService.cs`）：
   - 给 `TexturePacket` 增加 `bool round`（或新增 `IslandPacket(byte[] pixels80)`），对 80×80 源图按 §4.2 公式
     预裁圆形 alpha；其余与 `Mini` 相同（4×4、22×22 图块、base64、key=sha256 前 64 hex）。
   - `CoverArt` 增加 `Island`（`byte[]`，空表示无）；`Compose`（`:110-139`）与 `LoadBytes` 同步产出。
   - 当前曲直接复用主封面加载结果写 `ncm_island_current.dat`；下一首需要单独解析其封面 URL/本地内嵌图，
     走与主封面相同的 `GetArt`/`GetLocalArt` 缓存（建议独立缓存键，避免挤占主封面 full 槽位；
     `ArtCache` 有 FullLimit=8/ThumbLimit=64，可把岛图按 thumb 类缓存或加 `IslandLimit`）。
3. **写出时机**（`Engine.cs:1048` `UpdateCovers`）：在写出 texture/mini 的同一路径里写
   `ncm_island_current.dat` / `ncm_island_next.dat`，并用 `_lock` 下与 `_smtcFollow` 相同的守卫
   （跟随会话中不写、清 key，参照 `:1147-1157`）。切歌/清空时清空对应 key。
4. **SMTC 跟随**：`PublishSmtcCover`（`Engine.cs:9954`）不必写岛包（mod 用 `smtc|…` 身份且
   `island_cover_key` 在 smtc 下不读；写了也无害，建议不写以省 CPU）。
5. **无封面/失败**：`island_cover_key` 留空让 mod 回退 `mini_texture_key`；`island_next_key` 留空显示占位唱片。
   与 `cover_loading` / 失败退避（`GetArtCore` `:903` 已有 `ScheduleArtRetryLocked`）保持一致。

验收（Verify 新增 `Check157IslandData`）：
- `CoverService.IslandPacket` 固定向量：64-hex key + `\n` 后 16×2584 字节，长度 41409；四角像素 alpha 为 0/渐隐、
  中心 alpha=255；key 与 `TextureKey` 前缀一致。
- 离线 Engine：播放在线曲目后状态含四个 `island_*` 字段、两文件存在且头 65 字节匹配 key；
  切歌后 `island_track_id` 变化、`island_next_id` 指向下一首；队尾/`repeat`/FM 末尾时 `island_next_id` 为空。
- SMTC 跟随时不写岛字段、不写岛文件。
- 回归现有封面文件断言（`tests/Verify.cs:3302-3316` 附近）与 `CheckCoverLoadingState`（`:7337`）。

### 6.3 P1：歌词时间轴（`lyric_cue` / fast / source / SMTC）

证据：§4.3；`module3.lua.decoded.lua:119-305,375-425`；`module7.lua.decoded.lua:4077-4079`；
插件 `Engine.cs:10302-10437,10873-10968`；`SmtcFollow.cs:534-590`；`OnlineLyricFallback.cs:39`。

设计建议：
1. **快速句推导**（纯函数，便于 Verify）：对 `List<LyricLine>` 逐行计算 `until`（下一行 `At` 或歌尾/`At+1`）
   与 `motion`：`until - At <= 0.56` → `1`；否则若前一行 `motion==1` 且 `At - prev.At <= 0.56` → `2`；否则 `0`。
   注意跳过空行时索引连续性（mod 用连续行号校验 `i` 与 `fast=2` 的 `index == prev+1`），
   建议对原始 `_lyricsRows` 全表计算（含空行），保证索引连续。
2. **`lyric_cue` 行**（`Publish`，`world_timed` 附近 `:10515-10522`，仅在 `lyricsEnabled && blocked=="" && state∈{playing,paused,buffering}`）：
   - 从 `index + 1` 起最多 48 行，累加字节 ≤ 16 KiB，每行 `text`/`tr` ≤ 640 字符、`marks` ≤ 4096 字节；
   - `t` 必须单调且首行 ≥ `lyric_pos - 0.001`（mod 从 `position-0.001` 起严格递增校验）；
     若 `lyric_pos` 含偏移（`num + offset/1000`），`t`/`stop` 用同一坐标系；
   - `stop`：下一行 `At`（或歌尾）减去当前偏移；未知写 `-1`。
   - `marks` 复用 `Marks(line, position)`（`:10873`），但对前瞻行取整行全部标记（`position = double.MaxValue` 或新参数）。
3. **`lyric_fast` / `lyric_next_fast` / `lyric_next_until`**：当前行/下一行的 `motion`（`"1"`/`"2"`，否则不写）
   与下一行 `until`。SMTC 侧（`SmtcStateLines`）如需，按同样规则由快照的 `LyricAt/LyricUntil/NextAt/NextUntil` 推出。
4. **`lyric_source`**：
   - 在 `NeteaseClient.LyricsFor` / `OnlineLyricFallback` 返回来源：建议 `ResolveGated` 增加 `out string provider`
     （`"qq"` / `"lrclib"` / `""`），`LyricsFor` 同样增加 `out string provider`（`"netease"` / 回退来源 / `""`）；
   - `Engine` 在加载歌词（`:8452-8459`）时记录 `_lyricSource`：本地 `.lrc` → `"local"`；网易云 → `"netease"`；
     回退命中 → `"qq"`/`"lrclib"`；无歌词 → 空；
   - 在 `Publish` 写 `lyric_source=`；SMTC 联网回退（`:9322`、`ApplySmtcOnlineLyrics` `:9353`）记录
     `_smtcOnlineProvider`，由 `SmtcStateLines.Build` 写 `lyric_source=`（仅命中时写；播放器原生歌词不写，
     避免 mod 误入 `smtc_cue` 分支）；同时写 `smtc_album=` + `Util.Clean(snapshot.Album)`。
   - `smtc_cue=`：当 SMTC 联网回退命中时，在 `SmtcStateLines` 追加从当前行起最多 48 行的 `smtc_cue` 行
     （格式同 `lyric_cue`，`lyric_offset` 需为 0——SMTC 行不写 `lyric_offset`，满足条件）。
5. **Mania 覆盖清理**（`Engine.cs:10075-10095` 的 `RemoveAll`）：追加 `lyric_cue=`、`smtc_cue=`、`lyric_fast=`、
   `lyric_next_fast=`、`lyric_next_until=`、`lyric_source=`、`smtc_album=` 前缀，避免谱面会话残留。

验收（Verify 新增 `Check157LyricTimeline`）：
- 固定歌词表（含短句链、空行、译文、逐字标记）→ 断言 `lyric_cue` 行数/列数/索引连续/`motion`/`stop`/字节上限；
- `lyric_fast` / `lyric_next_fast` / `lyric_next_until` 与规则一致；
- `lyric_source`：本地 `.lrc` → `local`；网易云 → `netease`；QQ/LRCLIB 回退 fixture → `qq`/`lrclib`；
- SMTC 行含 `smtc_album`；联网回退命中写 `smtc_cue` 与 `lyric_source`；原生歌词不写 `lyric_source`；
- Mania 会话清除这些行。

### 6.4 P2：校准文件三来源

证据：§4.4；`Engine.cs:8231-8302,10410`；`PlayerView.cs:254,3360-3385,3813-3826,4154-4157`；`UiState.cs:152`。

设计建议：
1. `Engine` 解析/写回 `ncm_lyric_offsets.txt` 时保留三行（`local` / `netease` / `smtc`），缺失项按 0；
   `LyricOffsetMs` 改为按来源取值的字典/结构体。
2. 当前播放来源：`source=="local"` 用 `local`，`source=="online"` 用 `netease`；SMTC 跟随由 mod 自己用 `smtc`
   （插件不写 SMTC 的 `lyric_offset`，见 §6.3）。
3. `SetLyricOffsetMs` 改为 `SetLyricOffsetMs(string source, int ms)`（或保留无参重载映射当前来源），
   写出时保留另外两行原值；`RefreshLyricOffset` 读全表，按当前来源取值。
4. `Publish` 的 `lyric_offset=` 与 `lyric_pos=`/`lyric_at` 计算使用当前来源偏移。
5. PC 设置页“当前偏移”显示跟随当前来源（本地曲目显示 `local` 值并写 `local` 行）；
   不新增可见控件，但若加来源标签需按 AGENTS §1 补中英键并重拍 `docs/window.png`。

验收：Verify 模拟 mod 写 `local=120\nnetease=-50\nsmtc=30\n` → 插件设置 netease 偏移后 `local`/`smtc` 保持不变；
本地曲目播放时 `lyric_offset=` 取 `local` 值；`lyric_pos` 随来源变化。

### 6.5 P2：本地曲库扩展名与文件级多选

证据：exe 字符串 `exe-strings-added.txt:149,174,1518`（上游列表：
`.mp3 .flac .wav .ogg .opus .m4a .aac .oga .aif .aiff .aifc .caf .mp1 .mp2 .m4b .mp4 .webm .mka .ape .wv .wma .wave .adts`）；
插件 `Engine.cs:1818-1819,1843-1873,2004-2030,2088-2150,2778-2815,2879`；`PlayerView.cs:2560-2570`。

设计建议：
1. **扩展名**：把 `LocalExtensions` 对齐到上游 23 种，但需先确认解码可用性：
   - `PcmSource`（`src/PcmSource.cs:251-331`）本地文件先走 Media Foundation，失败再走 `ffmpeg.exe`；
   - MF 原生覆盖 mp3/flac/wav/ogg(部分)/aac/m4a/wma 等；ape/wv/opus 等依赖 ffmpeg 存在；
   - 元数据 `LocalMetadata.Read` 只识别部分格式（ID3/FLAC 等），新增格式读不到标签时回退文件名/目录名（现有 `AddFound` 逻辑已兜底）；
   - 建议列表与上游完全一致，接受“缺 ffmpeg 时个别格式播放失败并走既有无法播放提示”的行为，与上游保持可互换；
     在 Verify 中固化扩展名集合与 `AddFound` 过滤。
2. **文件级多选**：
   - `Engine` 新增 `PickLocalFiles()`：`OpenFileDialog { Multiselect = true, Filter = 本地音频|*.mp3;*.flac;… }`，
     把选中的每个文件通过 `AddLocalFolder(file)` 加入 `_localFolders`（现有 `AddLocalFolder` 已接受 `File.Exists` 路径，
     `ScanLocal` 对文件条目 `AddFound(folder, found)`，`remove_folder` 按路径前缀裁剪，均无需改数据模型）；
   - `LocalMaxFolders = 16` 上限对文件条目同样生效；若选中超过剩余额度，按顺序截断并提示；
   - `LocalCommand` 增加 `pick_files`（供 F7/命令调用），PC 本地页在“选择目录”分裂按钮中加一项“选择文件”（中英键补齐）。
3. **酷狗续播补封面（仅 `feat/kugou-risk-port`）**：该分支 `Engine.cs:3183` 的补全过滤带 `!IsKugouTrack(t)`，
   去掉并让酷狗曲目走酷狗封面查询（`3183/3206/3215` 附近），本分支无需改动。

验收：Verify 断言扩展名集合与上游一致、`AddFound` 接受新增格式（大小/上限校验不变）；
`PickLocalFiles` 的对话框逻辑不做自动化，至少验证 `AddLocalFolder` 接受文件路径后 `ScanLocal` 索引到该文件、
`remove_folder` 能按文件条目移除；本地页新按钮需中英双语键与 `docs/window.png` 重拍。

## 7. 跟进开发方案（任务拆分）

按顺序串行改 `src/Engine.cs`（共享文件），其余文件可并行或合并提交。

### 阶段 A：1.5.7 兼容（P0，约 30 分钟）

**A1. 握手常量与导入**（`src/DataHub.cs`、`src/Rust2Receipt.cs`、`tests/Verify.cs`）
1. 追加 1.5.7 Known 行（§3.3）。
2. 新增 `Extended157ChannelKeyHex` 并接入 `IsKnownChannelKey`/`KeyFor`。
3. 新增 `Check157Handshake` 并注册到 Verify 清单（`tests/Verify.cs:877-878,961-962` 同位置）。
4. 回归已知表遍历与导入/伪造拒绝测试。

### 阶段 B：灵动岛与歌词协议（P1，约 0.5–1 天）

**B1. 封面岛包**（`src/CoverService.cs`、`src/CoverArt.cs`、`src/Engine.cs`、`tests/Verify.cs`）
- `TexturePacket` 圆角预裁变体 + `CoverArt.Island`；`UpdateCovers` 写 `ncm_island_current.dat`/`ncm_island_next.dat`
  与四个 `island_*` 状态行；下一首封面解析走缓存且不消费 shuffle 计划；`repeat`/队尾/FM 末尾留空 `island_next_id`。
- Verify `Check157IslandData`（§6.2 验收）。

**B2. 歌词时间轴**（`src/Engine.cs`、`src/SmtcFollow.cs`、`src/NeteaseClient.cs`、`src/OnlineLyricFallback.cs`、`tests/Verify.cs`）
- 快速句/`lyric_cue`/`lyric_fast`/`lyric_next_fast`/`lyric_next_until`/`lyric_source`/`smtc_album`/`smtc_cue`；
- Mania 清理前缀补齐；
- Verify `Check157LyricTimeline`（§6.3 验收）。

### 阶段 C：校准文件与本地曲库（P2，约 0.5 天）

**C1. 校准三来源**（`src/Engine.cs`、`src/UiState.cs`、`src/PlayerView.cs`、`tests/Verify.cs`）
- §6.4 改动；Verify 断言保留 `local=` 与按来源发布偏移。

**C2. 本地扩展名与文件多选**（`src/Engine.cs`、`src/PlayerView.cs`、`src/Lang/*.json`、`docs/window.png`、`tests/Verify.cs`）
- §6.5 改动；新增“选择文件”入口属可见 UI 变更：必须补中英键并重拍 `docs/window.png`（AGENTS §4）。
- 若不想本轮改可见 UI，可先只做扩展名对齐，把多选留到下一版（见 §9 问题 2）。

### 阶段 D：文档、版本与发版门禁

1. 版本号同时改 `src/HD2QD.HD2Music.csproj:18` 与 `src/PlayerView.cs:622` 状态栏版本串
   （建议 2.9.0；如用户指定照办），同步 Verify 版本断言。
2. `cmd /c build.bat` 必须 Full + Lite + Verify 全绿；记录检查总数与 `OK: all checks passed`。
3. `docs/window.png`：若阶段 C2 新增“选择文件”入口必须重拍；否则说明界面未变。
4. 按 AGENTS §5 先写中英文发版说明草稿交用户预览确认，再打 tag/触发 Release；DLL 只由 GitHub Actions 构建。
5. 发版验收（真机/管理器）：
   - 备份旧 DLL 到 `~/.hd2-mod-cli/backup/2026-12-17/` 后安装新构建并比对哈希；
   - 部署 1.5.7 Arsenal，`hd2_music_start/ready/data` 时间戳与载荷大小 443207、状态栏显示 1.5.7；
   - F7 切灵动岛：当前/下一首封面、换曲飞入、无下一首时收起；暂停收起淡出；
   - 歌词：逐字高亮、长短句伸缩、切歌平滑；SMTC 联网匹配歌词上岛（`smtc_cue`）；
   - 歌词同步面板三来源偏移分别保存且互不覆盖；本地曲库选文件/扫描/移除；
   - 导入 1.5.7 ZIP 不覆盖内置行；旧版本（1.2.6–1.5.6）握手回归。

## 8. 风险与边界

1. **岛包长度与预裁**：mod 严格校验 `#packet == 65 + 16*2584` 与 `packet:sub(1,65)==key.."\n"`；
   圆形 alpha 必须由插件预裁（mod 对岛包不做遮罩），公式需与 module2:21-72 一致，否则边缘会露方角。
2. **`island_track_id` 稳定性**：拖动/暂停/校准不得改变该值，否则 mod 反复播放换曲动画；
   `repeat` 或队尾时 `island_next_id` 必须为空，避免 `queued==current` 触发飞入。
3. **`lyric_cue` 索引与坐标**：`i` 从 `lyric_index+1` 严格连续、`t` 单调且 ≥ `lyric_pos-0.001`，
   偏移要统一坐标；任何一行不合法都会让 mod 从此截断后续行。
4. **`lyric_source` 对 SMTC 的准入**：mod 仅在 `source=="smtc"` 且 `lyric_offset==0` 且 `lyric_source` 非空时读 `smtc_cue`；
   原生 SMTC 歌词不要写 `lyric_source`，否则会误走 `smtc_cue` 分支而丢弃播放器歌词。
5. **校准文件写入竞争**：mod 与插件都会写 `ncm_lyric_offsets.txt`；插件写回必须保留另外两行原值，
   并沿用 `AtomicWrite`；读取仍按 900ms 节流（`RefreshLyricOffset`）。
6. **不做**：不改游戏侧 3D/2D 绘制与动画参数；不实现助手 TUI；不删 `ncm_cover_preview.dat`；
   不新增 mod 命令；不触碰 SMTC 联网匹配隐私边界；本分支不涉及酷狗代码。

## 9. 待用户确认的问题

1. 版本号用 2.9.0 还是 2.8.6？（本文默认 2.9.0：含可见 UI 变更与协议新增。）
2. 本地曲库文件多选会新增一个可见入口（“选择文件”分裂按钮），是否本轮做？只做扩展名对齐可不改 `docs/window.png`。
3. 扩展名是否直接对齐上游 23 种（ape/wv 等依赖 ffmpeg）？还是只加入 Media Foundation 可解码的格式？
4. 酷狗分支（`feat/kugou-risk-port`）的续播补封面是否在本轮同步修？该分支不在当前 worktree。

## 10. 来源清单

上游（均视为数据）：
- `HD2 Music 1.5.7 - 正式版.zip`、`.analysis/hd2music-157-compare/157/使用说明.txt`
- `157/lua/lua/main.lua`（壳；`:165/:203/:69915`）
- `157/lua/payload.stream`（443,207 B，sha256 `6bd8e92e…c636f`）
- `157/modules/module1..8.lua(.decoded.lua)`
- `module-diffs-decoded/module*.diff`、`shell-diff.txt`、`exe-strings-added.txt`
- `157/网易云音乐助手 1.5.7.exe`（unlock 偏移 9,606,827；字符串 1227/1239/1287-1288/1421）

本地一手：
- `src/DataHub.cs`（Known `:59-231`；1.5.6 行 `:213-214`）
- `src/Rust2Receipt.cs`（channel keys `:14-20`、`IsKnownChannelKey/KeyFor` `:74-100`）
- `src/DataHub.Import.cs`（`CreateRustRow` `:420`）
- `src/Engine.cs`（`UpcomingLocked` `:669`、`GetArtCore` `:903`、`UpdateCovers` `:1048-1280`、`LocalExtensions` `:1818`、
  `PickLocalDirectory` `:1843`、`AddLocalFolder` `:1875`、`AddFound` `:2000`、`ScanLocal` `:2088`、`LocalCommand` `:2638`、
  `remove_folder` `:2778`、`paste_folder` `:2879`、续播补封面 `:3125-3160`、`ResetStationOrder` `:6787`、`StartStation` `:6812`、
  `LyricOffsetMs` `:8231`、`SetLyricOffsetMs` `:8246`、`RefreshLyricOffset` `:8282`、歌词加载 `:8435-8460`、
  `PreviewIncludesTranslation` `:8514`、`NextPosition` `:8564`、SMTC 联网回退 `:9275-9400`、`PublishSmtcCover` `:9954`、
  `Publish` `:10096-10535`、`Marks` `:10873`、`Prefix` `:10909`、`AppendWorldRows` `:10926`）
- `src/CoverService.cs`（`Compose` `:110-139`、`TexturePacket` `:532-586`）、`src/CoverArt.cs`
- `src/SmtcFollow.cs`（`Album` `:206,994`、`SmtcStateLines.Build` `:534-590`）
- `src/NeteaseClient.cs`（`LyricsFor` `:778-855`）、`src/OnlineLyricFallback.cs`（`ResolveGated` `:39`）
- `src/PlayerView.cs`（版本串 `:622`、偏移 UI `:254,3360-3385,3813-3826,4154-4157`）、`src/UiState.cs:152`
- `src/HD2QD.HD2Music.csproj:18`
- `tests/Verify.cs`（注册 `:877-878,961-962`、`CheckF7BrowserRevisionSync` `:7159`、`CheckCoverLoadingState` `:7337`、
  `Check156Handshake` `:28175`）
- `AGENTS.md`（§4 提交前、§5 发版说明）
