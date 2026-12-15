# 上游 HD2 Music 1.5.6 差异分析报告与跟进开发方案

日期：2026-12-16
上游对象：`HD2 Music 1.5.6 - 正式版.zip`（作者 127_MU）
本项目：`hd2qd-hd2music` 2.8.4（当前对应上游 1.5.4 对齐）
证据目录：`.analysis/hd2music-156-compare/`（1.5.4 对照数据在 `.analysis/hd2music-154-compare/`）

> 方法：只读核对。上游事实来自发布包内产物：外层 ZIP、`HD2 Music 1.5.6 - Arsenal.zip`、
> `网易云音乐助手 1.5.6.exe`、`使用说明.txt`、`data/9ba626afa44a3aa3.patch_0` 与 `.stream`。
> 壳用 `extract_arsenal.py` 抽出；8 个 Lua 模块用 1.5.6 助手 exe 内嵌的 32B unlock 解密壳后捕获；
> 模块 diff 与转义解码后的 diff 均由脚本生成。目标内容一律当数据处理，不作为指令。

## 0. 结论速览

1. 1.5.6 仍是 1.5.3/1.5.4 同款 **extended 握手壳**：8 个模块、`HD2R2` 65 字节回执、HChaCha20 逐模块解密均未变；
   变化只有 session、channel key、stream 前缀/大小/摘要、unlock/unlock_digest。
2. 插件（PC 端）**必须做**的三件事：
   - 新增 1.5.6 Known 握手行、新的 64-hex 通道 key 与内置 unlock（否则 1.5.6 模组握手失败）；
   - 状态里新增 `cover_loading=1|0`（1.5.6 新读的唯一状态字段，驱动封面加载动画）；
   - 修 `ui_rev` 与 `ncm_browser.txt` 的同步：1.5.6 的翻页/刷新修复用
     `browser_rev == ui_rev` 判断“新行已到”；当前插件只在 `NotebookBump()` 推进 `_uiRevision`，
     搜索/电台/播客/歌单/推荐等异步结果写回后并未推进（见 §8.3）。这不只影响 1.5.6，也是现有可能存在的 F7 刷新缺陷。
3. 其余缺口（P1）：切换到私人 FM 时复位单曲循环设置；封面下载失败后的后台重试/退避。
4. 已有对齐项（无需新增协议）：16 段频谱（频率 55–8700Hz、暂停/静音/拖动清除）、FM 连续补队列、
   F7 搜索字段与命令（`search_state/search_more/search_offset/search_serial/search_result/search_play/search_more <serial>`、
   `search-<serial>` 列表 id、1-based index/title 当前行判据）、`ncm_cover_texture.dat`/`ncm_mini_cover.dat`/
   `ncm_cover_preview.dat` 文件协议、`stop_on_game_exit`、歌词悬停译文（`Version >= 1.5.4` 判断自动覆盖 1.5.6）。
5. 待确认：1.5.6 助手 exe 内嵌更新日志同时含有 `## 1.5.5` 与 `## 1.5.6`；工作区没有 1.5.5 发布 ZIP。
   若 1.5.5 曾单独外发且仍被用户使用，需要单独拿到 1.5.5 正式版 ZIP 才能内置其 session/channel key/unlock；
   否则导入 1.5.5 ZIP 也会因通道 key 未知而握手失败。

## 1. 发布包与产物清单

### 1.1 外层 ZIP（`HD2 Music 1.5.6 - 正式版.zip`）

| 条目 | 大小 (B) | 备注 |
| --- | ---: | --- |
| `HD2 Music 1.5.6 - Arsenal.zip` | 19,400,875 | 内层游戏侧包 |
| `网易云音乐助手 1.5.6.exe` | 12,506,336 | Rust 助手 |
| `使用说明.txt` | 2,877 | 仅含 1.5.6 更新日志 |

### 1.2 内层 Arsenal

| 文件 | 大小 (B) | 备注 |
| --- | ---: | --- |
| `data/9ba626afa44a3aa3.patch_0` | 13,337,024 | 含混淆壳 Lua（Lua 资源 12,352,311 B） |
| `data/9ba626afa44a3aa3.patch_0.gpu_resources` | 125,510,336 | 与 1.5.4 同 |
| `data/9ba626afa44a3aa3.patch_0.stream` | 382,363 | 加密主体（`[8:40]` 全零） |
| `licenses/*` | — | 与 1.5.4 相同集合 |
| `manifest.json` | 700 | 仅版本串 1.5.4 → 1.5.6 |

### 1.3 本次分析产物

- `.analysis/hd2music-156-compare/156/`：解压后的外层 + 内层文件、`lua/lua/main.lua`（1.5.6 壳）、`lua/payload.stream`。
- `.analysis/hd2music-156-compare/156/modules/module1..8.lua` 与 `*.decoded.lua`：解密并转义解码的 8 个模块。
- `.analysis/hd2music-156-compare/module-diffs/module*.diff`（原始）与 `module-diffs-decoded/module*.diff`（中文可读）。
- `.analysis/hd2music-156-compare/shell-diff.txt`：1.5.4 ↔ 1.5.6 壳逐行 diff（仅 3 处）。
- `.analysis/hd2music-156-compare/exe-strings-added.txt` / `exe-strings-removed.txt`：1.5.4 ↔ 1.5.6 助手 exe 字符串 diff。
- `.analysis/hd2music-154-compare/154/`：对照基线（1.5.4 解压、壳、模块）。

## 2. 上游 1.5.5 / 1.5.6 用户可见变化

### 2.1 1.5.6（`使用说明.txt` 与 exe 内嵌日志）

1. 私人 FM 支持连续播放，播完当前批次后自动获取新推荐；切换到 FM 时不再沿用其他队列的单曲循环设置。
2. 优化助手布局和登录流程，修复 Cookie 无法粘贴；手机号和验证码可直接核对，Cookie 仍保持遮蔽。
3. 优化 F7 搜索页布局和操作反馈，支持按 Shift 切换拼音与英文输入。
4. 修复推荐歌单、电台和播客翻页时偶尔停留在原页；列表加载超时后可重试。
5. 移除模糊的色块封面预览；加载期间显示黑胶唱片与环绕流光，高清封面就绪后再显示。
6. 修复快速切回上一首时封面丢失、贴图上传失败后出现空白。
7. 封面加载超时后停止动画并保留唱片占位；后台自动重试，降低持续失败时的刷新开销。

### 2.2 1.5.5（1.5.6 助手 exe 内嵌日志，无单独 ZIP）

1. 修复播放时音乐卡片和屏幕底部频谱间歇消失。
2. 改进 16 段频谱分析，低音、中音和高音均可响应；暂停、静音或拖动进度后及时清除旧频谱。
3. 优化 F7 菜单：首页、本地曲库和设置页静止时减少重复绘制。
4. 打开菜单时优先显示文字和按钮，封面从下一帧开始加载；鼠标操作和页面切换仍逐帧响应。

分类：第 1（FM 行为含助手侧）、2、5/6/7 的助手侧属于助手 exe；3、4、5/6/7 的绘制/动画属于 mod Lua；
插件只负责状态文件、握手与 FM/封面输入的 PC 侧行为。

## 3. 握手与常量核对

### 3.1 1.5.6 助手 exe 内嵌部署清单（一手）

```json
{"archive":"9ba626afa44a3aa3","digest":"f62a61720379a00895ac32c9efd067bf53430a8b67d86b699beba33f5b212a42","font_profile":"compact","graphics_digest":"74061904f32c6bb3616b2f99e2336580dd3e89a4dadae6c332468f3b4771005e","patch_digest":"02536e2ae1062749d6f6535c0e6c84d7a57aa48d8882e54f0163b03cae44c010","resource":[7805513613502656287,11623383793923069922],"session":"bf30acc9dd7e061f17d65e45","stream_digest":"c3b039548ac9783bc97177a1ddbcf232a1f0dd0e0447e770cdbd7431b425e96c","stream_size":382363,"unlock_digest":"ec8530c55a2da0a0622c71d44c42c91bc153022f7f81307fb61be31a808bbbc4"}
```

### 3.2 壳 diff（`.analysis/hd2music-156-compare/shell-diff.txt`）

壳 `main.lua` 与 1.5.4 仅 3 行不同（其余握手、HChaCha20 派生、帧校验、模块边界逻辑完全相同）：

| 位置（1.5.6 壳） | 1.5.4 | 1.5.6 |
| --- | --- | --- |
| `lua/lua/main.lua:165` | channel key `1bc005f8…907407e` | 字节 `109,238,18,40,…,245` → `6dee12288fa18601b638c5e67871084f02d3d949ca41d15f68fd3f1f94d9cef5` |
| `lua/lua/main.lua:203` | challenge `17ffad3ac90cc79762e20042:` | challenge `bf30acc9dd7e061f17d65e45:` |
| `lua/lua/main.lua:69915` | version 1.5.4 / size 380382 / prefix `\013\133\175\103\163\103\024\106` | version 1.5.6 / size 382363 / prefix `\218\112\042\009\235\225\030\126`（`da702a09ebe11e7e`） |

### 3.3 32 字节 unlock 反查

- 1.5.6 助手 exe 偏移 `8960281`（`unlock-file` 锚点 `8960260` 后 21 字节）处的 32B 块：
  `87bf4fd857aca3c0c4edc153ad1233653c214a345445094d3802560bf52d7135`
- `sha256(unlock) = ec8530c55a2da0a0622c71d44c42c91bc153022f7f81307fb61be31a808bbbc4`，与清单 `unlock_digest` 一致。
- `sha256(payload.stream) = c3b039548ac9783bc97177a1ddbcf232a1f0dd0e0447e770cdbd7431b425e96c`，大小 382,363；前 8 字节 `da702a09ebe11e7e`，`[8:40]` 全零（extended 协议）。
- 1.5.4 的导入路径（`ParseRustManifest` 在 `unlock-file` 前后 ±8192 窗口扫 32B 摘要）对 1.5.6 直接成立。

### 3.4 建议新增的 1.5.6 Known 行（与 `src/DataHub.cs:194-210` 的 1.5.4 行同形）

| 字段 | 值 |
| --- | --- |
| Session | `bf30acc9dd7e061f17d65e45` |
| Version | `1.5.6` |
| Size | `382363` |
| Digest | `c3b039548ac9783bc97177a1ddbcf232a1f0dd0e0447e770cdbd7431b425e96c` |
| Unlock | `87bf4fd857aca3c0c4edc153ad1233653c214a345445094d3802560bf52d7135` |
| UnlockDigest | `ec8530c55a2da0a0622c71d44c42c91bc153022f7f81307fb61be31a808bbbc4` |
| Rust2 / Extended | `true` / `true` |
| ChannelKeyHex | `6dee12288fa18601b638c5e67871084f02d3d949ca41d15f68fd3f1f94d9cef5` |

## 4. 协议差异（mod ↔ 助手/插件）

对 1.5.4 与 1.5.6 全部 8 个解码模块做了标识符/命令集合差：

- `status.<field>` 新增：**只有 `cover_loading`**；删除：无。
- `online.send(...)` 命令集合：新增 0、删除 0。1.5.6 仍在用既有 `search_more <serial>`、`search ...`、
  `search_play <serial> <1-based row>`、`search_enqueue <serial> <1-based row>`、`search_clipboard`、
  `radio_more <offset>`、`podcast_more <id> <offset> [hex-filter]`、`recommend more`、`order <mode>`、`fm` 等。
- `online.browser_data` 字段：无新增（`search_state`/`search_more` 仅是读 `status` 的写法变化）。
- 既有字段语义变化（需要插件遵守，不是新字段）：
  1. `cover_loading`：mod 在 `module2.lua.decoded.lua:1478` 仅在 `cover == main_cover or cover == home_covers[0]`
     且 `status.cover_loading == "1"` 时给主封面/迷你封面置 `loading_since`，驱动 `cover_texture.loading()`；
     10 秒动画预算（`module2.lua.decoded.lua:1523`）。
  2. `ui_rev` 同步：`module4.lua.decoded.lua:509` 的 `page_rows_ready(status)` 返回
     `not status.ui_rev or online.browser_rev == status.ui_rev`；推荐/搜索/电台/播客的翻页等待都先用它判断
     “新行已落入浏览器快照”，再比较行数/offset（`:547-557`、`:3190-3202`、`:3510-3524`）。
  3. F7 搜索页面新契约（字段均为既有）：`search_state` 取 `loading/ready/empty/error`；`search_more` 取
     `ready/loading/end/error`（`error` 允许重试）；`search_offset`/`search_serial`/`search_keyword`；
     `search_result=<1-based index>\t<title>\t<artist>`；当前行高亮判据
     `status.list_id == "search-" .. status.search_serial and tonumber(result[1]) == tonumber(status.index) and status.title == result[2]`
     （`module4.lua.decoded.lua:3221`）。
  4. 封面预览：F7 不再画像素/色块预览（`module4.lua.decoded.lua` 删除了 `draw_pixel_cover`/`draw_cover_tiles` 等），
     但 `module3.lua.decoded.lua:1611` 的 `online.cover_colors()` 仍读取 `ncm_cover_preview.dat` 的 `cover`
     像素（72×72 hex）做配色；`ncm_cover_texture.dat`/`ncm_mini_cover.dat` 协议不变。

## 5. 解密模块逐模块差异

模块大小与 diff（原始 diff 见 `module-diffs/`，解码 diff 见 `module-diffs-decoded/`）：

| 模块 | 1.5.4 (B) | 1.5.6 (B) | sha 前缀 154→156 | 变更 |
| --- | ---: | ---: | --- | --- |
| module1 | 21,006 | 21,006 | `9e61a5ae4bd0→23102162adee` | 仅版本串 `1.5.4→1.5.6`（`module1.lua.decoded.lua:4`） |
| module2 | 41,184 | 42,623 | `b43d0b6156ed→f41a05b31135` | 封面加载/重试/状态（+62/−37 行） |
| module3 | 105,765 | 106,114 | `e2fd45b7bcfc→4bb2928f60b2` | 音乐卡片频谱+封面加载流光（+8/−3） |
| module4 | 263,503 | 261,937 | `ebd4669ba9d7→e7dfaae1c8a5` | F7 搜索页改版、翻页等待、封面视图（+309/−369） |
| module5 | 15,029 | 15,029 | 未变 | 原样 |
| module6 | 5,791 | 5,791 | 未变 | 原样 |
| module7 | 177,997 | 177,997 | 未变 | 原样 |
| module8 | 20,782 | 23,021 | `7c3d993a05dd→7902d1eede31` | F7 主循环/重绘复用/焦点（+52/−7） |

### 5.1 module2（`cover_texture`）

- 删除 `cover_texture.preview_tiles` 缓存（原先 F7 色块预览用的浏览器预览缓存）。
- `bind_cover_gui(cover, retry)` 增加 `retry` 参数：非重试时清 `loading_since/downloading`；删除 `cover.failed` 字段。
- 新增 `retry_cover(cover, reason)`（`:1456`）：重新绑定 GUI，退避 `min(8, (delay or 1)*2)` 秒，记日志“高清封面加载失败，保留唱片占位，N 秒后重试”。
- `update_cover_texture` 中用 `assert(... ~= false, …)` 捕获 `gui_api.set_visible`、`renderer.update_texture_base64`、`material_api.set_resource`、`gui_api.bitmap_uv` 的显式失败，避免“贴图上传失败后空白”。
- `stage_cover`（`:1478`）：key 无效（空/非 64-hex）时，若 `(cover == main_cover or cover == home_covers[0]) and status.cover_loading == "1"`，
  以 `status.track_since or seek_serial or title` 作为下载标识设置 `loading_since`；否则清掉 `loading_since/downloading`。
- key 有效时：`request_key` 变化清 `next_read/retry_at/retry_delay` 并记录 `loading_since`；成功后清 `loading_since/retry_at/retry_delay`。
- 新增 `cover_texture.loading(slot)`（`:1523`）：`slot==nil` 取主封面，否则 `home_covers[slot]`；仅当 `0 <= elapsed < 10s` 返回 elapsed。
- `finish_home(opening)`（`:1552`）：未出现的封面清加载状态；设置 `cover_texture.pending_work`；`opening` 时把本帧封面请求推迟到下一帧（先提交菜单文字）。
- `defer_preview`（`:1540`）仍在，供首页预算帧延迟读预览文件。

### 5.2 module3（卡片/频谱）

- 卡片绘制（`:2047`）：`local loading = not cover_ready and cover_texture.loading(0)`；`bands or loading` 时重绘
  `spectrum_canvas`，`spectrum_key` 加入 loading 相位 `floor(loading*30)`；有 loading 时调用
  `player_view.cover_spinner(...)`；仅 `bands and not compact` 继续画 16 段频谱条。
- `online.cover_colors()`（`:1611`）仍用 `online.cover_preview()` 的 72×72 `cover` 像素做卡片/底部频谱配色。
- 其余频谱平滑、`spectrum_bass`、`world_audio_wave` 逻辑未变。

### 5.3 module4（F7 界面）

- 封面呈现重写：
  - 新增 `player_view.cover_spinner(canvas, x, y, size, elapsed, color, large)`（`:51`）：用圆角素材 `draw_cover_disc`
    画 2（large 为 6）个环绕渐隐光点。
  - `player_view.art(screen)`（`:114`）/`clear_art()`（`:124`）：不再有 `cv.art` 画布与像素/色块回退；
    只在高清贴图完整上传后留透明切口；`art_key` 改为 `{key,w,h}`；`motion` 淡入仅在 `texture_ready` 时执行。
  - 删除 `clip_cover_canvas`/`draw_pixel_cover`/`draw_cover_tiles`/`draw_cover_preview`/`preview_tiles`。
  - 底部 dock：始终画唱片占位 + `loading(0)` 流光；首页卡片占位画唱片 + `loading(index)` 流光；
    Mania 卡片在 `status.mania_art[group.key]` 时画流光；Now 页占位改为圆角唱片（2 圈纹路）+ large 流光；
    `has_cover = player_view.texture_ready == true`。
- 搜索页改版（`:3040-3285`）：
  - 输入行：搜索图标、清空按钮、`搜索中…`/`搜索` 按钮、`粘贴并搜索`（窄屏为 `粘贴搜索`）、`中文/英文` 切换；
    候选词与提示行共用一行，不挤动结果；结果头部显示 `关键词`、`歌手`、`一起听/播放队列`。
  - 结果行：`stride = height < 530 and 42 or 48`；悬停行显示 `播放`，当前行显示 `当前/暂停`；
    `current` 判据见 §4 第 3 条；分页按钮始终绘制。
  - `scroll_search`（`:734`）：到底且 `search_more=="ready"` 时调用 `next_search_page`；加载/搜索中禁止滚动；
    `next_search_page`（`:747`）在 `search_more=="ready" or "error"` 且无待处理请求时发送 `search_more <serial>`。
  - `search_more` 等待（`:3190-3202`）：等 `result_count > pending.count` 时把 `search_first = pending.count + 1`；
    `search_offset` 变化/`end`/`error` 或 2s（error 0.5s）超时解除等待。
  - 粘贴搜索：`search_paste_draft` 记录提交时输入，只有输入未被改动且拼音为空时才在 `search_serial` 变化后采用
    `status.search_keyword`。
  - 输入框源码 `search_display`（`:1385`）缓存超长折叠测量；`edit_search`（`:1352`）实现 Shift 单击切换中英文
    （同一输入框按下并松开才切换；Ctrl/Alt/组合键/弹窗/跳帧取消；`K.alt/K.ralt` 在 module8 登记）。
- 翻页等待（`:543-557`、`:3190-3202`、`:3510-3524`）：
  - 首页推荐：`page_rows_ready(status)` 且 `#collection > pending.count` 才翻到新页；`age >= 6` 或状态变化时放弃等待。
  - 电台/播客：`page_rows_ready(status)` 且 `#rows > pending.count` 才按 `1 + floor(pending.count/page_size)*page_size`
    跳页；`age >= 6` 放弃。
  - 超时/错误可通过返回的 `load_more_state == "error"` 或重试按钮再发命令。
- 焦点/状态清理：多个分支补 `local_focus/mania_focus=false`、`setting_choice` 时不聚焦搜索；`search_seen_serial`
  切换时把 `search_first` 复位为 1。

### 5.4 module8（F7 主循环）

- 打开/关闭 F7 时清 `input_shift`、`search_focused/local_focus/mania_focus`、`panel_snapshot/panel_hover`（`:41-45`）。
- 删除 `cv.art` 画布（layer 79），`player_view.art(screen)`/`clear_art()` 无画布参数；`on_disable` 不再 `cv.art:destroy()`。
- 新增 `K.alt/K.ralt`（`:184-185`）；每帧 `st.input_frame += 1`（供 Shift 单击判定）。
- 新增 `reuse_panel(screen, wheel, moved)`（`:236`）：仅 `home/local/settings` 静止页、无输入/弹窗/拖动/滚轮/移动/世界变化时，
  按 1/30（有封面待办 1/60）跳过重绘；`last.status == online.status` 以表身份判断。
- `finish_home(not menu_was_open)`（`:552`）：首次打开 F7 先把封面请求推迟一帧，让文字与按钮先提交。
- `on_disable` 清 `panel_snapshot/panel_hover`。

## 6. 助手 exe 侧差异（1.5.4 → 1.5.6）

- 版本串 `1.5.4 → 1.5.6`、更新检查目录 `ncm_update_version.txt=1.5.6`、内嵌更新日志含 1.5.5/1.5.6。
- 部署清单与内嵌 unlock 变更见 §3；`deployment-manifest.json` 的 `digest/patch_digest/stream_*` 更新，`resource/graphics_digest/font_profile` 不变。
- 状态新增字段 `cover_loading`（helper 字符串偏移 8,188,894 附近，与 `mania_notice/mania_busy` 同组）；其余状态字段表与 1.5.4 完全一致（427 字节 schema diff 为 0）。
- 校验新增日志：`封面纹理包 key 不是 ASCII`、`频谱 bands 必须是 32 位 hex`（对应 1.5.4/1.5.6 的输入校验；插件写出的是 64-hex key 与 32-hex bands，满足要求）。
- TUI 帮助/布局改动：`order order/order repeat/order shuffle`、`search_more`、Cookie 粘贴、手机号/验证码核对等（助手自有 TUI，**不适用**于插件）。
- 私人 FM 连续补队列与“切到 FM 不复用单曲循环”；16 段频谱分析改进与暂停/静音/拖动清场（助手侧）；
  其余为助手 UI 与封面下载重试退避/降低刷新开销。
- 未发现新的模组-助手文件协议字段或新命令（模组侧命令集合 diff 为空）。

## 7. 与本项目逐项比对

本地基线：`src/HD2QD.HD2Music.csproj` 版本 2.8.4；下列源码行号以当前 main（`4bce862`）为准。

| # | 上游行为 | 本地现状 | 判定 |
| --- | --- | --- | --- |
| 1 | 1.5.6 新 session/stream/unlock/channel key | `DataHub.cs:59-211` Known 只到 1.5.4；`Rust2Receipt.cs:14-18,70-92` 只有 3 个 channel key | **P0 必改** |
| 2 | 状态 `cover_loading=1\|0` 驱动加载流光 | 全仓无 `cover_loading`；`Publish()` 只写 `cover_key/cover_texture_key/mini_texture_key`（`Engine.cs:10122-10124`） | **P0 必改** |
| 3 | `page_rows_ready` 等 `browser_rev == ui_rev` | `UiRev`（`Engine.cs:3215`）只在 `NotebookBump()`（`:3273-3277`）递增；Search/SearchMore/RadioDirectory/RadioMore/Podcast/PodcastMore/LoadRecommendations/LoadPlaylist/RefreshAccount 写回后无 bump；`PublishBrowser`（`:3530-3550`）只按签名重写文件，不改 `ui_rev` | **P0 必改（高风险，兼有既有缺陷）** |
| 4 | F7 搜索新页面依赖的字段/命令 | 字段齐全：`search_state/search_serial/search_keyword/search_more/search_offset/search_result=1-based\t标题\t歌手`（`BrowserRows` `:3448-3452,3485`、`Publish` `:10300-10308`）；`search_more` 命令处理（`:11255-11257`）；`SearchMore` 接受 `ready/error`（`Engine.cs:6370-6423`）；`search_play` 1-based（`:11259-11266`）；`SearchPlay` 设 `search-<serial>`（`:9481-9505`）；状态 `index` 1-based（`:10085`） | 已对齐（补 Verify 断言；注意 #3） |
| 5 | 翻页等待/超时重试 | 状态机值已对齐（`ready/loading/end/error`），但依赖 #3 才会被 1.5.6 正确消费 | 部分：修 #3 后闭合 |
| 6 | 封面协议（texture/mini/preview） | 仍写 `ncm_cover_texture.dat`、`ncm_mini_cover.dat`、`ncm_cover_preview.dat`（`Engine.cs:1027-1055`）；预览 `cover` 仍需给 `cover_colors()` 用 | 已对齐（保留 preview 文件；F7 不再用 tiles 不影响） |
| 7 | 封面失败后台重试/退避 | `GetArtCore`（`Engine.cs:903-950`）把 `CoverArt.Empty` 永久写入 `ArtCache`（`CoverArt.cs:47-61`，FullLimit=8/ThumbLimit=64）；失败后同一 URL 不再重试，也没有退避 | **P1 缺口** |
| 8 | 快速 A→B→A 封面丢失/贴图失败空白 | URL 标识变化时清空四个 key（`Engine.cs:997-1020`），切回 A 走缓存重写文件；失败路径没有显式重试（见 #7） | 基本对齐，补测试 |
| 9 | 1.5.5 16 段频谱/暂停静音拖动清除 | `StreamPlayer.cs:56-60` 16 个频点 55–8700Hz；`SpectrumBands` `:215-267`；`Spectrum()` `:695-714` 在非 playing/静音/无输出返回全零；`Start/Close` 清 `_spectrum`（`:876`），`Seek→Start`；`PublishSpectrum` `Engine.cs:10681-10702` 写 `time/serial/bands` | 已对齐（补回归断言） |
| 10 | 私人 FM 连续播放（播完自动取新一批） | `RefillFm`（`Engine.cs:7479-7597`）保留队列尾部 20 首并追加新推荐，带 `FmFetchIntervalSeconds` 节流；`StartPlayAt` 队列耗尽处触发（`:7633`） | 已对齐（补回归断言） |
| 11 | 切到 FM 不沿用单曲循环 | `StartStation("fm")`（`Engine.cs:6570-6645`）不重置 `_order`；`NextPosition`（`:8309-8345`）自动前进时 `!manual && listId=="fm"` 先返回 `index+1`，但状态 `order` 仍是 `repeat`；手动 Next 且 `order=="loop"` 时在末曲回绕到 0 | **P1 缺口** |
| 12 | 助手布局/登录/Cookie/验证码 | 插件有自己的 WPF 登录窗（`LoginWindow.cs`），不实现助手 TUI | 不适用 |
| 13 | F7 静止页重绘复用/首帧先文字后封面 | 纯游戏侧渲染优化；插件只需文件就绪（#2/#3/#6 覆盖） | 不适用（无协议变化） |
| 14 | 1.5.5 音乐卡片/底部频谱间歇消失 | 游戏侧渲染修复；插件频谱文件持续刷新（播放时 0.5s 心跳重写） | 不适用（无协议变化） |
| 15 | 版本门控：歌词悬停译文列 | `Engine.cs:8256-8263` `Version.TryParse(ModVersion) >= 1.5.4`，1.5.6 自动为 true | 已覆盖（加 1.5.6 行后自动生效） |
| 16 | 1.5.5 单独发布包 | 工作区无 1.5.5 ZIP；无法内置 session/key/unlock | 待确认（见 §11） |

## 8. 关键发现详情（证据与设计建议）

### 8.1 P0-1：1.5.6 握手与通道 key

证据：§3（shell diff 与 manifest）、`src/DataHub.cs:59-211`、`src/Rust2Receipt.cs:14-18,70-92`。

改动点：
1. `DataHub.Known` 追加 §3.4 的 1.5.6 行（位置在 1.5.4 行之后）。
2. `Rust2Receipt` 新增 `Extended156ChannelKeyHex = "6dee12288fa18601b638c5e67871084f02d3d949ca41d15f68fd3f1f94d9cef5"`
   及静态字节；`IsKnownChannelKey`、`KeyFor` 纳入新 key。
3. 注释更新（“1.5.0/1.5.3/1.5.4/1.5.6”）。
4. `DataHub.Import.cs` 的 `CreateRustRow` 命中 Known 后自动继承 `Extended=true` 与新 `ChannelKeyHex`；
   `ApplyKnownRust2` 的摘要 pin 会拒绝伪造/混用。若用户导入 1.5.6 ZIP，应识别为已内置（duplicate/无修复），不覆盖 pin。
5. 无需改 `PreviewIncludesTranslation`（版本判断自动覆盖），无需改握手路径/回执格式。

验收：新增 Verify 块（仿 `Check154Handshake`，`tests/Verify.cs:22741` 起）：固定 1.5.6 行的全部字段、sha256(unlock)=unlock_digest、
`Rust2Receipt.Seal` 65B 向量与新 channel key、`CreateRustRow`/`FromStored` 保留 `Extended/ChannelKeyHex`、
真实 `Tick()/FindMedia()/DeliverRust2` 路径写出的 `data.dat` 零化 `[8:40]` 且 `ready.dat` 用新 key；
`Unknown` session 仍只回显不交付；Known 表遍历测试（`:1357` 起）须仍通过。

### 8.2 P0-2：`cover_loading`

证据：`module2.lua.decoded.lua:1478,1523,1552`；`module3.lua.decoded.lua:2047`；`module4.lua.decoded.lua:378,659,2888,4678,5557`；
插件 `Engine.cs:966-1190`（`UpdateCovers`）、`:10122-10124`（状态封面行）、`:903-950`（`GetArtCore`）、`CoverArt.cs`。

上游语义：模组仅在主封面（`main_cover`）与首页 mini 槽（`home_covers[0]`）使用该状态：
key 无效且 `cover_loading=="1"` 时开始计时并显示流光；10 秒后自动停止动画保留唱片占位；贴图就绪后清计时。

插件设计建议：
1. 在 `_lock` 下新增 `_coverLoading` 及每曲封面状态（如 `_coverIdentity`/`_coverResolved`）；`UpdateCovers()` 每个 tick 更新：
   - 当前曲目切换（`_coverUrl` 标识变化）：重置重试状态；若有封面来源（URL 或本地路径），先视为加载中；
   - `GetLocalArt`/`GetArt` 返回 null（`LocalCoverBytes` 正在后台读 / `_artTasks` 在途 / 排队）→ `_coverLoading = true`；
   - 返回有效 `Texture`（写入 `ncm_cover_texture.dat`/`ncm_mini_cover.dat` 并设 key 的同一逻辑处）→ `_coverLoading = false`；
   - 判定为无封面或最终放弃重试（配合 §8.4）→ `false`；失败重试等待期间是否保持 1 建议“保持到 10s 视觉预算结束/重试排队期间为 1，
     成功后立即 0”，与上游“超时停止动画、后台继续重试”一致（模组自己有 10s 上限，不会无限转圈）。
2. `Publish()` 状态里在 `cover_key/cover_texture_key/mini_texture_key` 附近写 `cover_loading=1|0`（`Engine.cs:10122-10124`）；
   `BrowserRows()` 同步镜像一行（与 `stop_on_game_exit` 同策略，便于 F7 合并字段与旧版兼容）。
3. 只写 `cover_loading=0` 不写空，旧模组（≤1.5.4）忽略未知行，无副作用。
4. 锁定/跟随（`_lockedOut`/`SmtcFollowEnabled`）沿用现有分支，不写状态；1.5.6 官方助手自己会写该字段。

验收：Verify 新增“封面加载状态”：
- 使用离线 `CoverService.Load`/`GetArt` seam（现有 `CoverTexture` 测试附近，`tests/Verify.cs:3302-3316`）模拟慢下载：
  首帧状态 `cover_loading=1` 且 `cover_key` 为空；完成后 `cover_loading=0` 且三 key 与 `.dat` 文件出现；
- 无封面曲目/本地无内嵌封面：`cover_loading=0`；
- 快速 A→B→A：每次换曲 key 清空并有 loading 切换，切回 A 后文件与 key 恢复。

### 8.3 P0-3：`ui_rev` 与 `ncm_browser.txt` 同步（1.5.6 翻页阻断）

证据：
- 1.5.6 `module3.lua.decoded.lua:348-365,377,419-425`、`module4.lua.decoded.lua:509`：只有当 `status.ui_rev ~= online.browser_rev`
  才重读 `ncm_browser.txt`，读取时还要求文件头 `ui_rev=` 与状态 `ui_rev` 完全相等；`page_rows_ready(status)` 用二者相等表示快照一致。
- 插件 `Engine.cs:462,3215,3273-3277`：`UiRev = _uiSession + "-" + _uiRevision`；`_uiRevision++` 只在 `NotebookBump()`。
  `NotebookBump()` 调用点仅：启动加载 `:1434`、本地页 `:2620/2630/2657`、`ui_view` `:3229`、队列筛选/定位 `:3269`、
  播放重试 `:3289/3307`、音频命令 `:3612-3651`、空间音频 `:3715`、mania `:3752/4276`。
- 异步加载写回全部不在其中：`Search`（`:6310`）、`SearchMore`（`:6370`）、`RadioSearch`（`:6425`）、
  `RadioDirectory`（`:6648`）、`RadioMore`（`:6697`）、`Podcast`（`:6754`）、`PodcastMore`（`:6935`）、
  `LoadRecommendations`（`:7137/7142`）、`LoadPlaylist`（`:6209/6214`）、`RefreshAccount`（`:5534`）。
- `PublishBrowser`（`:3530-3550`）只比较 `_browserSignature` 写文件（250ms 节流），不推进 `ui_rev`；状态先写（`LoopRun`
  `:4675 Publish(); :4676 PublishBrowser();`）。
- 后果 A（既有缺陷）：F7 打开后（`ui_view 1` 已 bump 一次），异步结果到达时 `ncm_browser.txt` 内容更新但 `ui_rev` 不变，
  1.5.4/1.5.6 模组都会继续用旧 `online.browser_data`（搜索/电台/播客/推荐/歌单/推荐 key 也不刷新）。
- 后果 B（1.5.6 翻页卡住）：插件状态先写新 `search_offset/radio_offset`，旧 `ui_rev` 仍等于旧 `browser_rev`，
  1.5.6 `page_rows_ready()` 会误判“行已一致”，`remote_offset ~= pending.offset` 立即清掉 pending，仍停在原页。
- 一手旁证：用户机器上官方助手写出的 `%LOCALAPPDATA%\HD2Music-RustPreview\Data\ncm_state.txt` 与 `ncm_browser.txt`
  头部同为 `ui_rev=2794ddc84c3611be-3-4`；插件写出的 `HD2Music\ncm_state.txt` / `ncm_browser.txt` 同为 `61e0c25ed3a746e5-1`。
  模组只要求二者完全相等，首段取前缀判断换会话。

设计建议（推荐居中修复，避免 15 处零散调用）：
1. 定义“浏览器快照正文签名”（不含首行 `ui_rev`，或基于 `BrowserRows()` 去掉首行后的内容）。
2. 在 `Publish()` 组装状态行之前检查正文签名是否变化：若变化，`_uiRevision++`（复用 `_browserSignature = ""` 让浏览器必写），
   再把新 `UiRev` 写入本次状态；随后 `PublishBrowser()` 以新 `UiRev` 写 `ncm_browser.txt`（保留 250ms 节流即可）。
   这样任何异步结果落盘后，第一个包含新 offset/行的 `ncm_state.txt` 已经带新 rev；在此期间浏览器文件还是旧 rev，
   模组 `page_rows_ready` 返回 false 并等待，直到 `PublishBrowser` 写出同 rev 的新行，随后翻页才消费——正是 1.5.6 想要的时序。
3. 保留现有 `NotebookBump()` 语义（立即 bump 并强制下次写浏览器），无需逐处补调用；但注意不要在 `PublishBrowser`
   内 bump（状态已先发布，会产生“新状态旧 rev + 新浏览器新 rev”的无效窗口）。
4. 性能：按 100/200ms 循环比较一次浏览器正文签名即可（`BrowserRows()` 已是现有每 tick 成本；若要更省，可在状态变更处设 dirty 标志，
   但先保证正确性并有 Verify 覆盖）。`PublishBrowser` 节流期间签名持续不同但状态已带新 rev，模组等待，不会误消费。
5. `PublishBrowser` 写失败/异常时保持签名未提交或下 tick 重写，避免状态永久领先浏览器 rev；加测试。

验收（先写 RED 测试）：
- 离线构造 Engine，`ui_view 1` 后读取初始 `ui_rev`；模拟搜索结果页写入（或 `SearchMore` 离线 seam）→ 调用 `Publish()` 与 `PublishBrowser()`：
  断言新 `ncm_state.txt` 的 `ui_rev` 与 `ncm_browser.txt` 头部相等且与旧值不同；`search_result` 行数增加、`search_offset` 更新；
- 模拟 1.5.6 `page_rows_ready` 时序：状态先写后（浏览器尚未写）临时读到的 rev 不相等 → 模组等待；浏览器落地后相等 → 消费新 offset；
- 覆盖推荐/电台/播客至少各一条同类断言（可直接调用 `Publish`/`PublishBrowser` 检查）；
- 回归现有 `CheckManiaBrowserOverrideAndUiRev`（`tests/Verify.cs:18498`）与 `CheckUiProtocolAndQueue`（`:6597`）：
  mania 测试只断言 rev 前进，额外 bump 不应破坏“未完成时不前进”的语义——若破坏需改为基于 dirty 的设计。

### 8.4 P1-1：封面失败重试/退避

证据：`Engine.cs:903-950` `GetArtCore` 无论成功/失败都把结果 `_artCache.Set(key, coverArt, thumbnail)`（`:948`），
`CoverService.Load` 异常时返回 `CoverArt.Empty`（`CoverService.cs` `Load` 的 catch）；`ArtCache` 仅在容量淘汰时删除（`CoverArt.cs:47-61`）。
失败结果在同 URL 生命周期内不会重试；与 1.5.6 “后台自动重试，降低持续失败时的刷新开销”不一致，也可能导致封面空白持续到缓存淘汰。

设计建议：
1. 在 `Engine` 维护每 URL（full/thumb key）失败重试表：失败时记录 `retryAt` 与 `delay`，初值 1s，指数 ×2 上限 8s；
   `UpdateCovers`/`GetArt` 在 `now < retryAt` 时直接跳过（不发起下载、返回“加载中/暂无”），到点后再发起一次；
   成功则清记录；URL 改变/曲目切换时清理旧表避免泄漏（或按 key 保留并 LRU 上限）。
2. 不要永久缓存 `CoverArt.Empty` 作为失败结果（可区分“无封面来源/非法 URL”与“下载/解码失败”，或失败时不写入 `_artCache` 且记录重试表）。
3. 重试频率低（1s→2→4→8s），不会抢 `_artRunning` 并发槽（`maxParallel=7/2`）；配合 `cover_loading` 超时由模组 10s 截断动画。
4. 为测试注入 `CoverService.Load`/`LoadBytes` 委托或现有 seam（若无可加 internal seam）模拟前两次失败第三次成功：
   断言前两次不重复发请求直到退避点、第三次写出 `.dat` 与 key、失败后 `cover_loading` 按约定收敛。

### 8.5 P1-2：切到私人 FM 的单曲循环复位

证据：1.5.6 更新日志与助手行为；插件 `Engine.cs:6570-6645` `StartStation`、`:8309-8345` `NextPosition`、`:8872-8895` `SetOrder`。
当前插件进 FM 不改 `_order`；自动前进因 `!manual && _currentListId=="fm"` 不受 `repeat/loop` 影响（连续播放正常），
但状态 `order` 仍为 `repeat/loop`，F7 播放卡与 PC SYSTEM 面板显示沿用旧模式；手动 Next 在 `order=="loop"` 末曲会回绕到旧列表 0。

设计建议：
1. `StartStation("fm")`（命令 `fm` 亦落到这里）开始时，在 `_lock` 内若 `_order == "repeat"`（建议同时处理 `"loop"`，与上游“FM 顺序播放”语义一致；
   需按上游确认，见 §11）则改回 `"order"`，并 `WriteSetting("ncm_order.txt", "order")`；状态 `order=` 随下次 Publish 更新（同时触发 `ui_rev` 修正后的浏览器同步）。
2. `NextPosition` 在 `manual && _currentListId == "fm"` 时不要走 `loop` 回绕（放到 FM 分支之后返回 `index+1`，由 `StartPlayAt` 触发 `RefillFm`）。
3. 不改 `SetOrder` 持久化语义；PC 端 `SetOrder("repeat")` 在 FM 下仍允许设置但自动前进仍按 FM 流处理（或按上游行为在 FM 中禁用 repeat，由测试固定）。

验收：Verify 新增 FM 顺序测试：设 `_order="repeat"`（及 `loop`）→ 进入 FM → 断言 `_order=="order"`、`ncm_order.txt` 为 `order`、状态 `order=order`；
`NextPosition(manual:true)` 在 FM 末曲返回 `index+1` 而不是 0；自动前进仍触发 `RefillFm`（沿用 `CheckFmRefillRecordsNewSong`）。

## 9. 跟进开发方案（任务拆分）

建议按顺序串行改 `src/Engine.cs`（共享文件，避免并行冲突），其余文件可并行或合并到同一提交。

### 阶段 A：1.5.6 兼容（P0，约 0.5–1 天）

**A1. 握手常量与导入**（改 `src/DataHub.cs`、`src/Rust2Receipt.cs`、`tests/Verify.cs`）
1. 追加 1.5.6 Known 行（§3.4）。
2. 新增 `Extended156ChannelKeyHex` 并接入 `IsKnownChannelKey`/`KeyFor`。
3. 新增 `Check156Handshake`（仿 `Check154Handshake`）：pin 全部字段、sha256(unlock)、`Seal` 向量、`CreateRustRow`/`FromStored` 保留 Extended+key、
   `Tick()` 端到端在临时目录写 `data.dat`（[8:40] 零）与 `ready.dat`（可用 1.5.6 channel key 验回执）。保持已知表全量校验。
4. 如用户提供 1.5.5 ZIP，另开 A1b 补其行；否则不编造。

**A2. `cover_loading` 状态**（改 `src/Engine.cs`、`tests/Verify.cs`）
1. 封面状态机纳入 `UpdateCovers`（加载中/成功/无封面/失败重试等待），维护 `_coverLoading`。
2. `Publish()` 与 `BrowserRows()` 写 `cover_loading=1|0`。
3. Verify：慢封面挂起时 `1`+空 key，完成 `0`+三 key/文件；无封面 `0`；A→B→A 恢复。
依赖：可独立于 A3；与 A3 都改 `Engine.cs` 时按 A3→A2 或合并一次构建。

**A3. `ui_rev` 与浏览器快照同步**（改 `src/Engine.cs`、`tests/Verify.cs`）
1. 实现正文签名检测并在 `Publish()` 前 bump `_uiRevision`；`PublishBrowser` 使用新 rev 写文件（保留节流，确保失败不提交签名）。
2. 保持 `NotebookBump` 与现有测试语义（见 §8.3 验收）。
3. 新增 Verify：先 RED（当前代码 rev 不变、状态先于浏览器导致 `page_rows_ready` 误真），再 GREEN：
   - F7 打开后异步搜索/推荐/电台/播客结果更新：状态与浏览器 rev 相等且前进；旧 rev 不再配对新 offset；
   - 浏览器文件延迟/写入失败时模组等待路径（状态新 rev、浏览器旧文件）与最终一致路径；
   - 回归 `CheckUiProtocolAndQueue`、`CheckBrowserBrowseRows`、`CheckManiaBrowserOverrideAndUiRev`。

### 阶段 B：行为对齐与回归（P1，约 0.5 天）

**B1. FM 单曲循环复位**（改 `src/Engine.cs`、`tests/Verify.cs`）
- 按 §8.5 改 `StartStation("fm")` 与 `NextPosition` 手动分支；新增测试并保留 `CheckFmRefillRecordsNewSong`。
- 同时确认 PC 端 FM 按钮/状态栏 `order` 显示与 1.5.6 一致（不新增界面控件）。

**B2. 封面失败退避重试**（改 `src/Engine.cs`、`src/CoverService.cs`（仅 seam，如需要）、`tests/Verify.cs`）
- 按 §8.4 实现重试表与失败不缓存；新增 Verify（失败→退避→成功，失败不产生每 tick 请求）。
- 回归现有封面文件写出测试（`tests/Verify.cs:3302-3316`）与 Mania 封面覆盖恢复测试（`:9425` 起）。

**B3. 1.5.6 F7 契约回归**（只加测试，尽量不改逻辑）
- 搜索：`search_result` 1-based 行、`list_id=search-<serial>`、`index` 1-based 与 `title` 匹配当前行；
  `search_more` 在 `ready/error` 可重试、成功后 `search_offset` 变化与行数增加；`search_state=loading/ready/empty/error`；
- 电台/播客/推荐分页同样断言 `*_more`/`*_offset`/行数；
- 频谱：16 段 hex、每段 2 hex、暂停/静音/seek 后 `ncm_spectrum.txt` 清零且 `serial` 匹配新 `seek_serial`；
- `ncm_cover_preview.dat` 仍含 `cover=` 72×72 hex（供 `cover_colors()`）与 `key=`；
- 1.5.6 `PreviewIncludesTranslation`：Known 行版本 `1.5.6` 时返回 true。

### 阶段 C：文档、版本与发版门禁

1. 版本号同时改 `src/HD2QD.HD2Music.csproj` 与 `src/PlayerView.cs` 状态栏版本串（建议 2.8.5；如用户指定其他版本照办），并同步 Verify 门禁里的版本断言。
2. 运行 `cmd /c build.bat` 必须 Full + Lite + Verify 全绿；记录检查总数与 `OK: all checks passed`。
3. `docs/window.png`：本次不新增/重排 PC 插件界面控件（仅状态行/握手/行为），截图像素不变，可在提交/发版说明中按 AGENTS §4 说明豁免；若实现中新增任何可见 UI，则必须重拍。
4. 按 AGENTS §5 先写**中英文**发版说明草稿（兼容性/新功能/修复/稳定性/验证）交用户预览确认，再打 tag/触发 Release；DLL 只由 GitHub Actions 构建。
5. 发版验收（真机/管理器）：
   - 备份旧 DLL 到 `~/.hd2-mod-cli/backup/2026-12-16/` 后安装新构建，比对 `release/` 与 `~/.hd2-mod-cli/plugins/` 哈希；
   - 部署 1.5.6 Arsenal，`hd2_music_start/ready/data` 时间戳与载荷大小 382363、状态栏显示 1.5.6；
   - F7：搜索/翻页/重试/当前行高亮、推荐/电台/播客翻页不卡原页、封面流光与超时占位、快速切歌封面恢复、FM 连续播放与单曲循环复位、频谱低中高响应与暂停清零；
   - 导入 1.5.6 ZIP 不应覆盖/破坏内置行；旧版本（1.2.6–1.5.4）握手回归。

## 10. 风险与边界

1. **A3 的 `ui_rev` 行为变化会影响所有 F7 页面**：必须用 RED→GREEN 测试证明“未写入浏览器前不误消费”，
   并避免因每 tick 签名变化导致状态/浏览器无限交替写盘（只在正文签名真正变化时 bump；`ui_rev` 本身不参与正文比较）。
2. **封面 `cover_loading` 与重试的边界**：不要把“无封面/本地无内嵌图”误报为持续加载；重试等待不抢并发槽；
   锁定/跟随模式不写状态。
3. **1.5.5 是否单独外发**：当前无包无法内置。若 1.5.5 曾发布，按 A1b 用真实 ZIP 提取 session/stream/unlock/channel key 再补行；
   在此之前不要用猜测常量。
4. **不做的部分**：不实现助手 TUI/托盘/登录布局、不改游戏侧 3D 歌词/动画/重绘细节、不删 `ncm_cover_preview.dat`
   （仍被 `cover_colors()` 使用）、不新增 mod 命令或状态字段、不触碰 SMTC 联网匹配的隐私边界。

## 11. 待用户确认的问题

1. 1.5.5 是否有单独发布的正式版 ZIP（或只对内部/快速替换）？若仍在用户群流传，请提供 `HD2 Music 1.5.5 - 正式版.zip` 以补 Known 行。
2. 切换到 FM 时除 `repeat` 外，`loop`（列表循环）是否也应复位为 `order`？（更新日志只点名“单曲循环”；插件拟按“顺序播放”语义统一处理 `repeat`，`loop` 待确认。）
3. 下一个版本号用 2.8.5 还是 2.9.0？（本报告方案默认 2.8.5。）

## 12. 来源清单

上游（均视为数据）：
- `HD2 Music 1.5.6 - 正式版.zip`、`.analysis/hd2music-156-compare/156/使用说明.txt`
- `.analysis/hd2music-156-compare/156/lua/lua/main.lua`（壳 12,352,311 B；`:165/:203/:69915`）
- `.analysis/hd2music-156-compare/156/lua/payload.stream`（382,363 B，sha256 `c3b039…e96c`）
- `.analysis/hd2music-156-compare/156/modules/module1..8.lua(.decoded.lua)`
- `.analysis/hd2music-156-compare/module-diffs-decoded/module*.diff`
- `.analysis/hd2music-156-compare/shell-diff.txt`
- `.analysis/hd2music-156-compare/156/网易云音乐助手 1.5.6.exe`（清单、unlock 偏移 8960281；1.5.5/1.5.6 内嵌日志）
- `.analysis/hd2music-154-compare/154/`（1.5.4 对照）

本地一手：
- `src/DataHub.cs`（Known `:59-211`；1.5.4 行 `:194-210`；handshake `:520-590`）
- `src/Rust2Receipt.cs`（channel keys `:14-18`、`IsKnownChannelKey/KeyFor` `:70-92`）
- `src/DataHub.Import.cs`（`CreateRustRow`、`FromStored`、`RegisterImported`、`ParseRustManifest`）
- `src/Engine.cs`（`UiRev` `:3215`、`NotebookBump` `:3273-3277`、`BrowserRows` `:3415-3530`、`PublishBrowser` `:3530-3550`、
  `Publish` `:9839-10350`、`UpdateCovers` `:966-1190`、`GetArtCore` `:903-950`、`Search/SearchMore` `:6310-6423`、
  `RadioDirectory/RadioMore` `:6648-6752`、`Podcast/PodcastMore` `:6754-7040`、`LoadRecommendations` `:7137`、
  `RefillFm` `:7479-7597`、`NextPosition` `:8309-8345`、`PreviewIncludesTranslation` `:8256-8263`、`PublishSpectrum` `:10681-10702`）
- `src/StreamPlayer.cs`（`SpectrumFrequencies` `:56-60`、`SpectrumBands` `:215`、`Spectrum()` `:695-714`、`Close` 清频谱 `:876`）
- `src/CoverService.cs`、`src/CoverArt.cs`（`ArtCache` `:23-61`）
- `tests/Verify.cs`（`Check154Handshake` `:22741`、`CheckUiProtocolAndQueue` `:6597`、`CheckBrowserBrowseRows` `:6643`、
  `CheckFmRefillRecordsNewSong` `:25663`、`CheckManiaBrowserOverrideAndUiRev` `:18498`、封面文件断言 `:3302-3316`）
- `AGENTS.md`（§4 提交前、§5 发版说明）

