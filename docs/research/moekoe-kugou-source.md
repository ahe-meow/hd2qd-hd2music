# 酷狗在线音源可行性调研：MoeKoeMusic 实现拆解与 hd2qd-hd2music 接入评估

日期：2026-12-17
范围：只做调研与方案评估，不改动播放/在线层代码。

## 1. 结论摘要

**能，且可复用的核心不是 MoeKoeMusic 本体，而是它内嵌的 `kugoumusicapi`（MIT）。**

- MoeKoeMusic（GPL-2.0-only，Electron + Vue）已不再支持网易云，现在是一个纯酷狗客户端；它的酷狗能力来自依赖 `github:MakcRe/KuGouMusicApi#43136d7`（MIT，`package.json:58`），通过 Electron IPC 直接调用其模块（`electron/util/kugouapi/createRequest.js:30`、`electron/services/kugouApiService.js`）。
- `kugoumusicapi` 就是一套纯 HTTP 协议封装：`https://gateway.kugou.com` + `x-router` 头路由到各业务域，参数用 MD5 签名，返回 JSON。没有 Node 专属运行时依赖，可以按协议在 C# 里重写子集（类似现有 `NeteaseClient` + `Weapi` 的做法），不需要引入 Node 子进程或外部服务。
- 酷狗侧要移植的密码学只有：MD5 签名（`util/helper.js`）、KRC 歌词解码（base64 → 去 4 字节头 → 16 字节 XOR → zlib，`util/util.js:130`），以及设备注册用到的 AES-CBC + RSA PKCS#1 v1.5（`util/crypto.js:264/315`，可先不做，见 §6 待验证）。
- **主要工作量不在“调通酷狗接口”，而在把插件从“单音源写死网易云”改成“音源可识别/可分发”**：`Track` 没有来源字段、`NeteaseClient` 是具体类且 Engine 有 20+ 处直接调用、历史/歌单/房间点歌都假设网易云 ID 格式（详见 §4）。
- 三条路线（曲库互补 / 同时使用 / 完整切换）都能做，但成本、兼容面差异很大，建议先做“搜索页可选酷狗 + 混排队列”的互补最小版验证链路，再决定是否扩展到同时使用或完整切换（详见 §7）。

## 2. 证据基线

| 仓库 | 快照 | License | 用途 |
|---|---|---|---|
| `MoeKoeMusic/MoeKoeMusic` | `51a00fd5b0c0d88db23e9303943f49bf03c680ba`（2026-12-16，v1.7.3） | GPL-2.0-only（`package.json:30`） | 酷狗接入方式、前端调用路径、风控交互 |
| `MakcRe/KuGouMusicApi` | `43136d7efbdecf46db9f15669237f082a70e2e6d`（2026-12-02，v1.6.3），即 MoeKoeMusic 锁定的提交 | MIT（`LICENSE`） | 接口路径、签名、设备身份、KRC 解码、音质判定 |
| 本仓库 `hd2qd-hd2music` | 工作区 `main`（`10e82b5`，工作区另有未提交改动） | MIT（`LICENSE`） | 接入点与差距 |

说明：调研用克隆副本位于系统临时目录 `/tmp/moekoe-research/`，未写入本仓库；本文件中的行号均指上述提交。

## 3. MoeKoeMusic 酷狗实现拆解

### 3.1 架构：协议客户端内嵌进主进程

- 启动时 `electron/util/kugouapi/init.js:7` 按设置把 `process.env.platform` 设为 `lite`（设置里选“概念版”时）或空（标准版）。
- 渲染进程统一走 `src/utils/request.js` 的 `get/post`；检测到 `window.kugouapi` 时改走 `requestBuiltinApiResponse`（`request.js:103,124,127`），把 URL 路径和参数发给主进程。
- 主进程 `createRequest(path, payload)` 把路径 `/search/lyric` 转成模块名 `search_lyric`（`createRequest.js:6,30`），把设备 Cookie 与调用方 Cookie（含 `Authorization` 头解析出的 token/userid/dfid 等）合并后调用 `kugoumusicapi` 模块（`createRequest.js:44-60`）。
- 设备身份在本地生成：`uuid`(GUID) + `dev`(随机 10 位) + `mac` 固定 + `mid = calculateMid(uuid)`（把 MD5 hex 当大整数转十进制，`util/util.js:175`）+ `webgl` 随机指纹（`deviceUtil.js:6-15`）；`dfid` 来自 `/register/dev`（`src/stores/store.js:37-40`，App 启动时调用）。
- `docker/app.js` 还提供独立 HTTP 服务模式（`kugoumusicapi` 的 express 包装），说明协议层可以脱离 Electron 运行。

### 3.2 请求协议（C# 可逐项照搬）

公共层见 `kugoumusicapi/util/request.js` `createRequest`：

- 基础地址：`https://gateway.kugou.com`，各业务通过请求头 `x-router` 指定实际服务域（如 `complexsearch.kugou.com`、`trackercdn.kugou.com`、`cloudlist.service.kugou.com`）。
- 默认参数（`request.js:113-122`）：`dfid`、`mid`、`uuid`、`appid`、`clientver`、`clienttime`（秒）+ 登录后的 `token`、`userid`。标准版 `appid=1005, clientver=20489`；概念版 lite `appid=3116, clientver=11440`（`util/config.json`）。
- 默认请求头（`request.js:103`）：`dfid`、`clienttime`、`mid`、`kg-rc: 1`、`kg-thash: 5d816a0`、`kg-rec: 1`、`kg-rf: ...`；Android UA 为 `Android15-1070-11083-46-0-DiscoveryDRADProtocol-wifi`（`request.js:164`）。没有 `Referer` 要求，也没有网易云那种域名白名单式 Cookie。
- 签名（`util/helper.js`）：
  - Android 签名（默认，`encryptType: 'android'`）：把所有参数按 key 排序拼 `k=v`，连同 JSON 请求体，整体 `MD5(盐 + 拼接串 + data + 盐)`（`helper.js:61-89`）。盐标准版 `OIlwieks28dk2k092lksi2UIkp`，概念版 `LnT6xpN3khm36zse0QzvmgTZ3waWdRSA`（`helper.js:63`）。
  - Web 签名（登录二维码接口用）：`MD5('NVPh5oo715z5DIWAeQlhMDsWXXQV4hwt' + 排序串 + data + 盐)`（`helper.js:40-47`）。
  - `signKey`：`MD5(hash + 盐 + appid + mid + userid)`，`/song/url` 的 `encryptKey: true` 用它（`helper.js:157-161`、`request.js:134`）。
  - `signParamsKey`：`MD5(appid + 盐 + clientver + data)`，歌单推荐 `top/playlist` 用它（`helper.js:190-201`、`module/top_playlist.js:24`）。
- 响应判定：HTTP 200 且 `body.status === 0` 或 `error_code != 0` 视为失败（`request.js:232-238`）；失败响应里可带 `ssa-code` 头，客户端会再生成 `sid/edt` 附到响应体（`request.js:219-243`，见 §3.7）。

### 3.3 接口清单（MoeKoeMusic 实际调用过的子集）

| 能力 | 模块（`kugoumusicapi/module/`） | 端点 / 路由 | 关键参数 |
|---|---|---|---|
| 歌曲搜索 | `search.js:27-31` | `GET /v2/search/song`，`x-router: complexsearch.kugou.com` | `keyword, page, pagesize, platform=AndroidFilter, iscorrection=1, privilegefilter=0, area_code=1, dopicfull=1`；lite 加 `clientver=201` |
| 歌词候选搜索 | `search_lyric.js:18-24` | `GET https://lyrics.kugou.com/v1/search` | 直连 lyrics 域，`clearDefaultParams`、`notSign: true`；`hash, duration, keyword, album_audio_id, lrctxt=1, man=no` |
| 歌词下载 | `lyric.js:16-26` | `GET https://lyrics.kugou.com/download` | `ver=1, client=android, id, accesskey, fmt=krc, charset=utf8` |
| 播放地址 | `song_url.js:43-49` | `GET /v5/url`，`x-router: trackercdn.kugou.com` | `hash, album_id, album_audio_id, quality, free_part, IsFreePart, cmd=26, behavior=play, ...`；`encryptKey: true`、`notSign: true` |
| 音质/权益 | `privilege_lite.js` | `POST /v2/get_res_privilege/lite`，`x-router: media.store.kugou.com` | `hash + album_id` 列表，返回各音质 `obtainable/need_vip/status` 与对应音质 hash |
| 歌单详情 | `playlist_detail.js:11-19` | `POST /v3/get_list_info`，`x-router: pubsongs.kugou.com` | `data: [{global_collection_id}]` + userid/token |
| 歌单曲目 | `playlist_track_all.js:19` | `GET /pubsongs/v2/get_other_list_file_nofilt` | `global_collection_id, page, pagesize, begin_idx, plat=1, type=1, mode=1` |
| 用户歌单 | `user_playlist.js:17-24` | `POST /v7/get_all_list`，`x-router: cloudlist.service.kugou.com` | `userid, token, total_ver=979, type=2, page, pagesize` |
| 每日推荐 | `everyday_recommend.js:3-8` | `POST /everyday_song_recommend`，`x-router: everydayrec.service.kugou.com` | `platform=ios` |
| 推荐歌单 | `top_playlist.js:37-42` | `POST /v2/special_recommend`，`x-router: specialrec.service.kugou.com` | `appid, mid, clienttime, key=signParamsKey(ts), special_recommend{...}, page, pagesize` |
| 排行榜 | `rank_list.js` / `rank_audio.js` | `/ocean/v6/rank/list`、`POST /openapi/kmr/v2/rank/audio` | 前端 `Rank` 页使用 |
| 二维码登录 | `login_qr_key.js`、`login_qr_create.js`、`login_qr_check.js` | `GET https://login-user.kugou.com/v2/qrcode`（web 签名）；二维码内容 `https://h5.kugou.com/apps/loginQRCode/html/index.html?qrcode=<key>`；`GET /v2/get_userinfo_qrcode`（web 签名，`plat=4, appid, srcappid, qrcode, dev`） | 状态 0 过期 / 1 待扫 / 2 待确认 / 4 成功，成功时 `data.token`、`data.userid`（`login_qr_check.js:25-29`） |
| 设备注册 | `register_dev.js:104-124` | `POST https://userservice.kugou.com/risk/v3/r_register_dev` | AES-CBC 请求体 + RSA 包 `p`，响应解密返回 `data.dfid` |

前端实际调用证据：搜索 `src/views/Search.vue:205`、播放 `src/components/player/songQueue/OnlineMusicQueue.js:124,160`、歌词 `src/components/player/LyricsHandler.js:61,71`、每日推荐/推荐歌单 `src/views/Home.vue:117,125`、二维码登录 `src/views/Login.vue:303,308,339`、设备注册 `src/stores/store.js:40`。

### 3.4 播放地址与音质策略（`OnlineMusicQueue.js`）

- 搜索行歌曲身份：`hash`（优先 `HQFileHash || SQFileHash || FileHash`，`Search.vue:158`）、`OriSongName`/`SongName`、`SingerName`、`Image`（含 `{size}` 占位符，前端替换成 480，`Search.vue:160`）、`Duration`（秒，`Search.vue:116`）。歌单曲目字段为 `hash/name/author/cover/timelen`（`OnlineMusicQueue.js:330-336`）。
- 未登录：`/song/url` 带 `free_part=1`（`OnlineMusicQueue.js:123-124`），付费/VIP 曲目只能拿到试听片段。
- 已登录：先 `GET /privilege/lite?hash=` 取每档音质可用性与对应 hash，再按用户音质偏好从高到低逐个用候选 hash 请求 `/song/url`，成功且 `extName != 'mp4'` 且 `url[0]` 非空即采用（`OnlineMusicQueue.js:133-190`）。
- 音质档位：`['128','320','flac','high','viper_atmos','viper_clear','viper_tape']`（`OnlineMusicQueue.js:5`），即标准/高品/FLAC/Hi-Res/蝰蛇全景声·超清·母带。`privilege_lite.js` 注释说明：128/320 对概念版可用 ogg 版本；蝰蛇三档需超级 VIP；概念版“免费听”允许非 VIP 获取付费曲目的 128 档。
- 响应字段：`body.status`（1 成功，2 登录失效，3 无版权）、`url[0]`、`extName`、`timeLength`（秒）、`volume/volume_gain/volume_peak`（响度归一化，可选）。
- 当前实现不校验音频 CDN 域名、不做试听片段识别（仅靠 `free_part` 参数和 `status`），C# 侧需要补上自己的白名单与试听判定。

### 3.5 歌词

- 两步：`GET https://lyrics.kugou.com/v1/search?hash=<hash>` 取 `candidates[]`，再用候选的 `id + accesskey` 请求 `GET https://lyrics.kugou.com/download?...&fmt=krc&decode=true`（`LyricsHandler.js:61,71`）。
- KRC 解码（`kugoumusicapi/util/util.js:130-154`；`module/lyric.js:26` 在 `decode=true` 且 `contenttype==0` 时调用）：base64 解码 → 跳过前 4 字节 → 按 16 字节固定 key `[64,71,97,119,94,50,116,71,81,54,49,45,206,210,110,105]` 循环 XOR → zlib inflate → UTF-8 文本。C# 用 `MD5`/`DeflateStream`（注意 pako.inflate 是 zlib 包装，需跳过 2 字节头或换 zlib 实现）+ 循环 XOR 即可，无隐藏密码学。
- KRC 文本结构：有时间标签行 `[start,duration]<offset,duration,0>字...` 的逐字歌词，也有 `[language:<base64>]` 元数据；语言元数据 base64 解码后是 JSON，`content[].type == 1` 为翻译、`0` 为音译（`LyricsHandler.js:89-110`）。逐字时间与现有网易云 YRC 类似，可映射进现有 `LyricLine`/`LyricWord`，但需要新写 KRC 解析器（现有 `Lyrics.WordLyrics` 只认 YRC，`Lyrics.cs:55`）。
- 本仓库已有 `OnlineLyricFallback`（QQ 音乐 → LRCLIB，`OnlineLyricFallback.cs:30`），酷狗缺词时可直接复用。

### 3.6 登录与设备注册

- 二维码登录三步：`/login/qr/key` → 前端把 `key` 编成 h5 登录页 URL 生成二维码（本仓库已有自绘二维码的 `QrCode.cs`/`QrCodeGenerator`，可复用）→ 轮询 `/login/qr/check?key=`；返回 `data.status == 4` 时得到 `token`、`userid`（`login_qr_check.js:25-29`）。此外 kugoumusicapi 还有手机验证码/账号密码/微信/QQ 登录模块（`login_cellphone.js`、`captcha_sent.js`、`login.js` 等），MoeKoeMusic 用到了账号密码和短信（`Login.vue:210,238,268`）。
- 设备身份：`mid/dev/uuid/mac/webgl` 本地生成（§3.1）；`dfid` 需调 `/register/dev`（AES-CBC 请求体 + RSA PKCS#1 v1.5 包装会话串，响应同样 AES 解密，`register_dev.js:104-124`、`util/crypto.js:264,315`）。MoeKoeMusic 在 App 启动时就调用一次（`App.vue:34`）。**请求公共层允许 `dfid` 缺省为 `'-'`（`request.js:92`），但未登录/无 dfid 是否触发风控尚未实测**，列为 §8 的验证项。
- 与网易云的差异：酷狗凭据是 `token + userid + dfid + t1` 一组值（需要时还有 `KUGOU_API_*` 设备字段），没有网易云那种 `MUSIC_U` Cookie；登录态失效表现为 `status == 2`（`OnlineMusicQueue.js:271-273`），不是 HTTP 401。

### 3.7 风控（接入时最需要克制的部分）

- 酷狗服务端会通过响应头 `ssa-code` 或 `error_code == 20028` 触发二次安全验证（滑块/验证码类）：`kugoumusicapi` 在失败响应里附上 `sid/edt` 行为指纹（`request.js:219-243`），其 `util/generate_simulate.js` 自述用途是“生成模拟的用户行为指纹数据……绕过酷狗的行为检测机制”（`generate_simulate.js:5-17`，内含从 WASM 提取的 RSA 公钥）。
- MoeKoeMusic 前端对这个错误的处理是弹出 `RiskVerifyModal` 让用户完成验证后重试（`src/utils/riskVerify.js:32-36`、`request.js:113-119`）。
- 建议：本插件**不移植 `generate_simulate.js` 的行为指纹伪造**，只做“识别风控 → 状态栏如实报错 → 退避”，把验证责任留给用户（重试/稍后/去登录）。否则既脆弱（密钥和指纹算法随酷狗更新失效）也有账号风险。
- `kugoumusicapi/util/request.js:106-110` 会把调用方 IP 透传进 `X-Real-IP/X-Forwarded-For`；本插件是本地单用户客户端，不需要也不应移植这两行。

## 4. 本仓库现状与接入差距（全部为当前源码证据）

### 4.1 在线层是网易云专用且无抽象

| 位置 | 事实 |
|---|---|
| `src/Engine.cs:172` | `public NeteaseClient Api;` —— 具体类字段，不是接口 |
| `src/Engine.cs:1445` | `Api = new NeteaseClient(new Session(Path.Combine(Root, "ncm_session.json")));` |
| `src/NeteaseClient.cs:22-1018` | 搜索 `SearchTracksPage:475`、歌单 `Tracks:339`、推荐 `Recommendations:381`/`RecommendationPage:498`、电台 `SearchRadios:550`/`RadioDirectory:626`/`RadioPrograms:646`、播放地址 `Stream:700`/`PreferredStream:755`、歌词 `LyricsFor:778`、歌曲详情 `TrackNames:870`、扫码 `Qr:126`/`Scan:139`、短信 `SendSms:937`/`ValidateSms:947` 全在一个类里 |
| `src/Weapi.cs:79-94` | `params/encSecKey` 加密；`RsaEncrypt:62-75` 已有 BigInteger 模幂模式，酷狗的设备注册 RSA 可沿用同一手法 |
| `src/HttpJson.cs:128` | 发送层写死 `Referer = "https://music.163.com/"`，酷狗需要不同的头集合，需独立 transport 或给 `HttpJson` 加参数 |
| `src/Session.cs:27-37,155-160,173` | 登录态按 `MUSIC_U`/`MUSIC_A` 判断；`Absorb` 只收 4 个固定 Cookie；Cookie 域写死 `.music.163.com` |
| `src/Engine.cs:6554,6613` | 搜索页 -> `Api.SearchTracksPage` |
| `src/Engine.cs:6306,6483` | 歌单 -> `Api.Tracks` |
| `src/Engine.cs:6670,6917,6974,7117,7268` | 电台目录/搜索/节目 -> `Api.*Radio*` |
| `src/Engine.cs:7428-7429` | 推荐歌单 -> `Api.RecommendationPage`/`Recommendations` |
| `src/Engine.cs:7654,7941` | 预取/播放 -> `Api.PreferredStream(track.Id, quality)` |
| `src/Engine.cs:8458` | 歌词 -> `Api.LyricsFor(song, stillCurrent)` |
| `src/Engine.Room.cs:394,528` | 房间点歌按 ID 调 `Api.TrackNames(...)` 反查歌曲，酷狗 ID 无法解析 |

### 4.2 数据模型与 ID 假设

- `src/Track.cs:5-40`：字段 `Id/Title/Artist/Album/Duration/CoverUrl/LocalPath/CoverBytes/CoverStamp/PublishTime`，**没有来源字段**；本地曲目用 `LocalPath != ""` 区分（`src/Engine.cs:7940-7942` 据此在 `Api.PreferredStream` 与本地路径间二选一；`src/Engine.cs:8445-8458` 本地读同名 `.lrc`，在线走 `Api.LyricsFor`）。
- 队列持久化 `ncm_queue.json`（`src/Engine.cs:310`）、历史 `ncm_playback_history.json`（`src/Engine.cs:2932`）都直接序列化 `Track`，加来源字段必须兼容旧文件默认值。
- `src/Engine.cs:3055-3059` `PlayableHistoryId`：只接受“24 位 hex（本地）或 1–18 位数字（网易云）”。酷狗 hash 是 32 位 hex，会被最近播放/历史回放拒绝。
- `src/Engine.cs:2909-2914` `local_music play <24hex>` 只认 24 位 hex；`src/Engine.cs:3055` 注释说明 1.3.9 版 mod 的 `gmatch` 对 `recent_missing` 行要求 24 位 hex（`src/Engine.cs:3577`）。
- 歌单/电台 ID 纯数字校验：`src/NeteaseClient.cs:431,525,593`；酷狗歌单 ID 是 `global_collection_id` 字符串，直接复用会被过滤掉。
- F7 浏览行 `recent_track=<id>\t<title>\t<artist>`（`src/Engine.cs:3568-3572`）会原样带 ID；F7 回传 `history_play <id>` 经 `Command` → `HistoryCommand`（`src/Engine.cs:3074,3201`）。酷狗曲目入最近播放要么扩展 ID 规则并带来源前缀，要么限制酷狗曲目不进历史。
- `src/RoomProtocol.cs:572` 房间队列 cue 只有 `Track`（歌曲 ID）字段，没有来源；房间点歌要在协议里加来源或用带前缀的 ID，且所有参与者都得能解析该来源。

### 4.3 网络白名单、封面与音质

- 播放地址白名单：`src/NeteaseClient.cs:747-751` 只放行 `music.163.com`/`music.126.net` 及其子域。酷狗 `/song/url` 返回的是 tracker CDN 域名（未在本次调研中实测具体 Host，见 §8），必须按来源放行。
- 封面白名单：`src/CoverService.cs:156-157` 同样只放行 `*.music.126.net`/`*.music.163.com`；酷狗封面 `Image` 是带 `{size}` 占位符的 URL（`Search.vue:160` 替换为 480），需要先把占位符替换再放行酷狗图片域。
- 音质：`src/Engine.cs:5319` 读 `ncm_quality_pick.txt`，档位常量 `NeteaseClient.QualityLevels`（`src/NeteaseClient.cs:28`）是 `standard/higher/exhigh/lossless/hires`；酷狗是 `128/320/flac/high/viper_*`，需要独立的档位映射与持久化（按 `*_pick.txt` 约定新增，如 `ncm_kg_quality_pick.txt` 或按来源拆文件）。

### 4.4 登录、助手锁与界面

- 登录窗 `src/LoginWindow.cs`、`src/Engine.cs:5974,6153,9794` 多处直接读写 `ncm_session.json`；扫码/短信流程在 `NeteaseClient.cs:126-183,937-964`，全是网易云端点。酷狗需要自己的凭据文件（如 `kg_session.json`）与登录 UI 分支。
- 助手锁：`src/Engine.cs:1787-1800` `SendCommand` 在“网易云在线助手占锁”时把命令转发给助手的 `ncm_cmd_*.txt`；助手只认网易云（README“在线助手已接管播放”一节）。酷狗曲目在助手占锁时无法播放，必须先让插件持有锁或对酷狗曲目禁用播放并提示。
- 页面结构：`src/PlayerView.cs:2357` LIBRARY、`:2475,2591` SEARCH、`:2658` QUEUE、`:2828` RADIO / PODCAST、`:3328` SETTINGS；界面文字需同时进 `src/Lang/zh-CN.json` 与 `src/Lang/en.json`（AGENTS.md §1）。
- 状态文件 `ncm_state.txt`/`ncm_browser.txt`/`ncm_spectrum.txt` 对 mod 而言基本与来源无关（标题/歌手/歌词/封面键/进度），改动的风险点是带 ID 的行（§4.2）和 `playlist` 名称列。
- 测试：`tests/Verify.cs`（单文件断言程序，含离线 fixture 与注入式 transport，如 `NeteaseClient.QrRequestSource:43`、`OnlineLyricFallback.Resolve(send)`）；酷狗客户端应按同样方式留 `Func<...>` 注入缝以便离线验证签名与解析。

## 5. 可复用性评估（按 C# 移植成本）

### 5.1 可直接照协议重写（MIT，允许移植并保留声明）

| 组件 | 来源 | C# 做法 | 规模 |
|---|---|---|---|
| 签名族（Android/Web/signKey/signParamsKey） | `kugoumusicapi/util/helper.js:40-201` | `MD5.Create()` + 字符串拼接；加固定向量测试（签名是纯函数，最适合做 Verify 断言） | ~80 行 |
| 公共请求层（默认参数/头/网关/`x-router`/错误判定） | `util/request.js:87-268` | 新增 `KugouClient` 内的 `Call(path, moduleEndpoint, ...)`；**不要改 `HttpJson.Send` 的网易云 Referer，另写酷狗 transport**（可复用 `HttpProxyHelper`/body cap 逻辑） | ~150 行 |
| 搜索 | `module/search.js` | `SearchSongsPage` 解析 `data.lists`（`FileHash/HQFileHash/SQFileHash/OriSongName/SingerName/Image/Duration/AlbumID/AlbumName` 等） | ~60 行 |
| 播放地址 + 音质 | `module/song_url.js`、`module/privilege_lite.js`、`OnlineMusicQueue.js:114-190` | `Stream(hash, quality)` → `PreferredStream` 按档位回退；未登录 `free_part=1`，登录后先 `privilege/lite` 取候选 hash；校验 URL scheme/host | ~150 行 |
| 歌词 | `module/search_lyric.js`、`module/lyric.js`、`util/util.js:130-154` | `SearchLyric(hash)` → `Lyric(id, accesskey, fmt=krc, decode=true)`；KRC 解码 = `Convert.FromBase64String` → 跳过 4 字节 → 循环 XOR 16 字节 key → zlib inflate（`DeflateStream` 需跳过 zlib 2 字节头或用现有解压手段）；再写 KRC 文本解析成 `LyricLine/LyricWord`（`[language:]` 翻译/音译） | ~200 行（解码 ~30，解析 ~120） |
| 歌单 | `module/playlist_detail.js`、`playlist_track_all.js`、`user_playlist.js` | `PlaylistDetail(global_collection_id)`、`PlaylistTracks(id, page)`（每页 300，MoeKoeMusic 翻 4 页）、`UserPlaylists(page)` | ~120 行 |
| 登录/设备 | `module/login_qr_*.js`、`deviceUtil.js`、`util/util.js:175` | 二维码 key/轮询 + 本地生成 `mid/dev/uuid/mac/webgl`（`calculateMid` 用 `BigInteger.Parse(md5Hex, HexNumber)`）；`/register/dev`（AES-CBC + RSA PKCS#1 v1.5）可第二步再做，先验证无 dfid 是否可用 | ~80 行（不含 register/dev） |

结论：客户端本身与现有 `NeteaseClient.cs`（1018 行）同量级，不需要 Node/外部进程，接口少、规整。

### 5.2 必须新写的插件集成层（真正的工作量）

1. 来源标识：`Track.Source`（`netease`/`kugou`，旧队列/历史缺省按 `netease`），所有序列化点（`QueueSnapshot`、`ncm_playback_history.json`、MusicStats、房间队列）。
2. 在线层分发：把 Engine 里 20+ 处 `Api.*`（§4.1）收敛为按 `track.Source` 选择客户端；建议先加一个薄的 `OnlineSource`/`MusicSource` 路由（或 `switch`），不要一开始大重构成接口。
3. 白名单按源放行：`NeteaseClient.Stream` 的 host 校验（`NeteaseClient.cs:747-751`）改为各自客户端内部校验；`CoverService.cs:156-157` 增加酷狗封面域，并先替换 `{size}` 占位符。
4. ID 规则：`PlayableHistoryId`（`Engine.cs:3057`）扩展到酷狗 hash（建议队列/历史内以 `kg:` 前缀或 `Source+Id` 保存，避免 24hex/数字规则冲突）；歌单 ID 纯数字校验（`NeteaseClient.cs:431,525,593`）只属于酷狗歌单路径之外。
5. KRC 解析 → 现有逐字歌词渲染；缺词时复用 `OnlineLyricFallback`。
6. 音质档位映射与持久化（按 `*_pick.txt` 约定；切换来源时恢复各自上次音质）。
7. UI：搜索页来源切换（或“双源合并搜索”）、登录入口分支、来源相关的状态栏文案；全部要中英双语键（AGENTS.md §1）。
8. 测试：`tests/Verify.cs` 增加签名固定向量、KRC 解码/解析 fixture、搜索/播放/歌词 JSON fixture、ID 规则、封面 URL 占位符替换。

### 5.3 不可复用/不建议移植

- MoeKoeMusic 的 Vue/Electron 界面、`electron/util/kugouapi/createRequest.js` 的 IPC 壳、`axios/crypto-js/node-forge/pako/qrcode` 依赖。
- `kugoumusicapi/util/generate_simulate.js`（行为指纹伪造）与 `request.js` 的 IP 透传头。
- MoeKoeMusic 本体源码（GPL-2.0-only）不要复制；只借鉴调用顺序与字段名。`kugoumusicapi` 为 MIT，移植算法/参数表时在 `THIRD-PARTY-NOTICES.md` 加一段署名与 MIT 文本即可（与本仓库 MIT 兼容）。

## 6. 风险与限制

1. **非官方接口与风控**：接口、签名盐、版本号都是逆向所得，随时可能变；服务端会下发 `ssa-code`/`20028` 风控（见 §3.7），请求过频或环境异常时酷狗可能要求验证码/滑块。本插件不做绕过，只做退避与如实提示；这会造成“偶发不可用”，必须设计好错误文案与重试节奏。
2. **登录与权益边界**：未登录 `free_part=1` 对 VIP 曲目只能拿试听片段（必须识别并拒绝或明确标注，不能静默当完整曲目播）；完整 VIP 曲目依赖用户自己的酷狗账号/概念版权益（`privilege_lite.js` 注释说明蝰蛇档需超级 VIP、概念版“免费听”仅 128 档）。账号风控/封禁风险由用户账号承担，需在界面与 README 说明。
3. **协议/条款风险**：`kugoumusicapi` README 免责声明明确“仅供学习”“尊重版权”“24 小时内清除版权数据”。发版说明与设置页应说明第三方非官方接口性质；不要内置任何账号、密钥之外的绕过手段。
4. **功能不对等**：网易云的“电台 / 播客”（`RADIO / PODCAST` 页、`RadioPrograms`）在 MoeKoeMusic 里没有对应实现；`kugoumusicapi` 有 `longaudio_*`（长音频/有声）模块但 MoeKoeMusic 未使用、未验证。私人 FM 也只在 `kugoumusicapi` 有 `fm_*` 模块、MoeKoeMusic 未接入。酷狗能稳定对应的是：搜索、歌单（公开/用户）、每日推荐、推荐歌单、排行榜、歌词。
5. **音频格式**：概念版 128/320 返回 ogg 版本（`privilege_lite.js` 注释），标准版是 mp3/flac；`StreamPlayer` 走 Media Foundation，本地列表虽支持 `.ogg/.opus`，但流式 ogg 是否能被 MF 直接解码依赖系统 Web Media Extensions，需要实测；不稳时按现有规则回退 ffmpeg 或改用标准版 mp3/flac 档位。
6. **房间/助手锁兼容**：助手锁（`SendCommand`）只服务网易云助手，酷狗曲目必须在插件持锁时才能播；`TOGETHER` 房间点歌按 ID 反查（`Engine.Room.cs:394,528`），支持酷狗需要协议加来源且要求房间内所有人都有酷狗凭据/客户端版本一致。建议首版明确“房间点歌/助手接管仅支持网易云”。
7. **mod 浏览行兼容**：`ncm_browser.txt` 的 `recent_track` 带原始 ID、`qmatch` 要求 24hex 的约束（`Engine.cs:3577`）意味着酷狗 ID 进入这些行前要验证 1.3.9/1.5.x mod 的 gmatch 是否放行 32hex/前缀，否则只能让酷狗曲目不写 `recent_track`。
8. **工作区状态**：调研时本仓库工作区有未提交改动（`src/Room.cs` 等 18 个文件），本调研未触碰；实施前需先确认这些改动的归属。

## 7. 三种接入路线与建议

| 维度 | A. 曲库互补（最小） | B. 同时使用（双源并行） | C. 完整切换（单在线源） |
|---|---|---|---|
| 用户可见 | 网易云保持现状；搜索可切到酷狗（或“无结果时自动查酷狗”）；酷狗结果可播可入队；歌词/封面/最近播放支持酷狗 | 搜索、歌单、推荐等页面都可选来源；网易云与酷狗各自登录；一个队列可混排两源；各源独立音质 | 设置里“在线音源：网易云 / 酷狗”单选；切换后整个在线层（库/搜索/推荐/登录/音质/文案）按所选源工作 |
| 核心改动 | `Track.Source` + 分发层 + `KugouClient`（搜索/播放/歌词）+ 白名单 + 历史 ID 规则 + 搜索页来源切换 + 双语 | A + 双凭据与双登录 + 歌单/用户歌单/推荐接入 + 多页面来源切换 + 队列/浏览行带来源 | B + 源级会话隔离（列表/推荐/搜索状态按源重建）+ 设置卡 + 各源登录页签；酷狗不支持的电台/播客给明确说明 |
| 不做/限制 | 无酷狗歌单/推荐/登录（先用匿名 free_part，VIP 曲目只提示不可播）；房间/助手锁仅网易云 | 房间点歌需扩展协议（首版可限定网易云）；助手锁时酷狗不可播 | 同 B；酷狗没有网易云电台/播客对应物，切到酷狗后该页为空态说明 |
| 代码量级 | ~1 个新客户端（~600-900 行）+ Engine/UI 缝隙（~300 行）+ Verify 断言 | A + 在线层抽象 + 多页面 UI（显著大于 A） | B + 设置与状态重建（若 B 抽象干净，C 主要是 UI 与状态重置） |
| 预估（顺利时） | 2–3 天实现 + 1 天真机/真实接口验证 | 1–1.5 周实现 + 2–3 天真机验证 | 2–3 周实现 + 验证（含 KRC/ogg/历史/房间边界） |
| 风险 | 低：网易云路径几乎不动 | 中：双源状态、ID 校验、浏览行、UI 回归 | 中高：全量在线层回归 |

**建议**：先做 A 并同步做 §8 的接口实测（1 天内能判断酷狗通路是否稳定）；A 验证通过后按 B 扩展示例页面和双登录；C 在 B 的来源抽象稳定后只是补设置开关与状态重置，不必先做。这样每一步都有可演示的增量，失败也能停在“搜索可播酷狗”而不破坏网易云。

## 8. 实施前必须实测的 Spike（真实网络，1 天内可完成）

1. 匿名 `GET /v5/url?hash=<FileHash>&free_part=1`（带 §3.2 默认参数与本地生成设备字段）是否返回可用 `url[0]`、Host/scheme 是什么、完整曲目与 VIP 试听片段如何区分（`timeLength`/`fileSize`/`status` 字段）。
2. `dfid` 省略为 `-` 或本地随机是否被风控（`ssa-code`/`20028`）；是否必须实现 `/register/dev`（决定要不要移植 AES+RSA 注册）。
3. `GET /v2/search/song?keyword=...&page=1&pagesize=25` 的返回结构（`data.lists` 字段、`data.total`、`FileHash`/`HQFileHash`/`SQFileHash` 与 `privilege/lite` 候选的对应关系、封面临时域与 `{size}` 占位）。
4. KRC 解码样本：`search/lyric?hash=` → `lyric?...&fmt=krc&decode=true` 拿到的 `decodeContent` 中时间标签/逐字标签/`[language:]` 翻译，对照现有 `Lyrics.WordLyrics` 与 `LyricLine`。
5. 概念版 ogg（128/320）与标准版 mp3/flac 在 `StreamPlayer`（Media Foundation）下能否直接播放；不能时 ffmpeg 回退是否覆盖。
6. 歌单 `global_collection_id` 格式与 `playlist/track/all` 返回字段（是否每个曲目都有 `hash/name/author/cover/timelen`）。
7. mod 1.3.9/1.5.x 对 `ncm_browser.txt` 中 32 位 hex ID 的接受度（决定酷狗曲目能否进入最近播放行）。

## 9. 证据索引

- 酷狗协议（kugoumusicapi@43136d7）：
  - `util/request.js:87-268`（公共参数/头/签名选择/SSA/错误码）、`:286-408`（cloudlist 加密协议）
  - `util/helper.js:40-201`（Web/Android/signKey/signParamsKey 签名）
  - `util/config.json`（appid/clientver/概念版常量）
  - `util/util.js:130-154`（KRC 解码）、`:175-186`（calculateMid）
  - `util/crypto.js:264,315`（rsaEncrypt2 / playlistAesEncrypt）
  - `module/search.js:27-31`、`song_url.js:43-49`、`privilege_lite.js`、`search_lyric.js:18-24`、`lyric.js:16-26`、`playlist_detail.js:11-19`、`playlist_track_all.js:19`、`user_playlist.js:17-24`、`everyday_recommend.js:3-8`、`top_playlist.js:37-42`、`login_qr_key.js`、`login_qr_check.js:25-29`、`register_dev.js:104-124`
  - `util/generate_simulate.js:5-17`（行为指纹伪造，不建议移植）
- MoeKoeMusic@51a00fd（v1.7.3，GPL-2.0-only）：
  - `package.json:12,30,58`（lite 启动命令、License、kugoumusicapi 依赖锁定）
  - `electron/util/kugouapi/init.js:7`、`createRequest.js:6-60`、`deviceUtil.js:6-15`、`electron/services/kugouApiService.js`
  - `src/utils/request.js:103-130`、`src/stores/store.js:37-40`
  - `src/views/Search.vue:156-161,205`、`src/components/player/songQueue/OnlineMusicQueue.js:5,123-190,294-298`、`src/components/player/LyricsHandler.js:61,71,89-110`、`src/views/Login.vue:303,308,339`、`src/views/Home.vue:117,125`
  - `src/utils/riskVerify.js:32-36`
- 本仓库接入点：
  - `src/Engine.cs:172,1445,310,2932,3055-3059,2909-2914,3565-3572,3577,5974,6153,9794,6554,6613,6306,6483,6670,6917,6974,7117,7268,7428-7429,7654,7941,8445-8458,5319,9111,9123,1787,11050,11137`
  - `src/NeteaseClient.cs:22-1018,28,43,126-183,431,525,593,747-751,937-964`
  - `src/Weapi.cs:62-94`、`src/HttpJson.cs:128`、`src/Session.cs:27-37,155-160,173`、`src/Track.cs:5-40`、`src/CoverService.cs:156-157`、`src/Engine.Room.cs:394,528`、`src/RoomProtocol.cs:572`、`src/Lyrics.cs:55`、`src/OnlineLyricFallback.cs:30`、`src/PlayerView.cs:2357,2475,2591,2658,2828,3328`、`src/UiState.cs:150`、`tests/Verify.cs`
