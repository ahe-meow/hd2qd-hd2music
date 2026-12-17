# Kugou Parity Gaps Design (login / data / history / lyrics / risk)

Date: 2026-12-17
Branch: `feat/kugou-risk-port`

## Goal

Close the remaining gaps between the NetEase and Kugou online sources that the 2026-12-17
inventory listed under 登录差异, 数据与历史, 歌词与风控. Feature gaps stay out of scope:
private FM, RADIO/PODCAST, TOGETHER room and the online-helper lock remain NetEase-only
(explicitly accepted limitations).

Non-goals: private FM for Kugou, Kugou radio/podcast, room protocol changes, helper-lock
handoff, TOTP/device-approval flows, new settings switches.

## Constraints

- AGENTS.md §1: every visible string in both `src/Lang/zh-CN.json` and `src/Lang/en.json`.
- AGENTS.md §2: only Theme/Ui.xaml tokens and controls; same-height rows; 92px setting labels.
- AGENTS.md §3: one state source (`UiState` / `RoomView`); dialogs read snapshots; Engine owns
  all network work on its worker.
- No new NuGet packages; net48, framework assemblies only.
- Offline Verify assertions for every new pure function and request shape (injected sender).

## 1. Login parity (登录差异)

| Gap | Fix |
|---|---|
| NetEase has no account+password tab | Add `password` tab to the NetEase side of `LoginWindow` and `Engine.NeteasePasswordLogin(account, password)` using weapi `/api/login` (`username` = phone or email, `password` = md5 hex, `rememberLogin=true`). Same `AcceptSession` generation guard as cookie login. Error codes map to `SmsLoginError`-style messages; -462 / QR-verification codes show the existing "网易云要求安全验证…请在官网登录" wording. |
| Kugou has no cookie/token paste tab | Add `令牌` (token) tab to the Kugou side: `userid` + `token` inputs -> `KugouClient.LoginByToken(userid, token)` ported from `module/login_token.js` (`POST http://login.user.kugou.com/v5/login_by_token`, lite AES keys for `p3`, `t1/t2`, decrypted `secu_params`). This is the Kugou equivalent of the NetEase cookie tab. |
| Kugou SMS rejects `+86 138…` | `Engine.KugouSendSms` / `KugouLoginBySms` strip an optional `+86 ` prefix; any other explicit country code is rejected with a bilingual notice. |
| 34175 multi-account only tells the user to use password login | Keep the `info_list` accounts (nickname / grade / userid) in `UiState.KugouAccounts`, store the last SMS phone+code, and let the SMS panel show one button per account -> `Engine.KugouChooseAccount(userid)` re-runs `LoginByVerifyCode(phone, code, userId)`. |
| Title-bar account tooltip hardcodes "登录网易云" | Follow `SearchSource`: `登录酷狗` when Kugou. |
| Kugou QR poll swallows exceptions | Set `_kgQrNotice = "暂时无法查询酷狗扫码状态：" + ex.Message` behind the existing generation guard, mirroring NetEase. |

## 2. Data and history (数据与历史)

- `RecentEntry` gains `CoverUrl`, `Album`, `Duration`; `RecordHistory` copies them, `WriteHistory`
  / `LoadHistory` persist them in `ncm_playback_history.json` (missing keys default to ""/0, old
  files stay readable), `PlayFromHistory` kugou branch rebuilds the full `Track`.
- New `KugouClient.AudioInfo(IEnumerable<string> hashes)` ported from `module/audio.js`
  (`POST kmr.service.kugou.com/v1/audio/audio`, `data:[{hash,audio_id:0}]`, `key=signParamsKey`)
  and `KugouClient.AudioDetail(IEnumerable<string> audioIds)` from `module/krm_audio.js`
  (`POST gateway /kmr/v2/audio`, `x-router: openapi.kugou.com`, `KG-TID: 238`,
  `fields: base,album_info,authors.base`). Live probe showed `/v1/audio/audio` carries
  `audio_name`/`timelength`/all hash variants but no album or cover, so the detail call by
  `audio_id` supplies `songname/author_name/album_name/cover`. `Engine.ParseKugouAudioMetadata`
  maps every hash variant of an info row to a `Track` keyed by that variant and falls back to
  the `audio_name` split when the detail row is absent.
- `Engine.KugouTrackNames(hashes)`: batched lookup used for (a) `PlayFromHistory` when a kugou
  recent row lacks cover/album/duration and (b) the `history continue` backfill, replacing the
  `!IsKugouTrack(t)` exclusion. Failures fall back to the stored fields (never block playback).

## 3. Lyrics (歌词)

- `LyricLine.Romanization` new field.
- `Lyrics.Krc`: `[language:]` JSON content `type == 1` -> `Translation` (existing), `type == 0`
  -> `Romanization` (join each line's parts).
- `NeteaseClient.LyricsFor`: add `rv: 0, yrv: 0` to `/api/song/lyric/v1`, read `romalrc` (then
  `yromalrc`) and pass it through `Lyrics.Build(wordText, text, translationText, romanizationText)`
  (same `Nearest` timing logic as translation).
- UI: the lyric sheet in `PlayerView` renders a third muted line when `Romanization` is non-empty.
  Mod state rows (`ncm_state.txt`) stay unchanged; the mod has no romanization slot.

## 4. Risk verification (风控)

- Detection: `KugouApiException` whose `Response.SsaCode` is non-empty or `Code == 20028`.
- `Engine.HandleKugouRisk(Exception ex, Func<bool> stillCurrent, Action retry)` returns true when
  the exception is a Kugou risk challenge: stores `_kgRiskEventId`, `_kgRiskRetry`,
  `_kgRiskStillCurrent`, stage `preparing`, notice "酷狗要求安全验证，请完成验证后重试", and posts
  `Kugou.GetVerifyInfo(eventId)`.
  The response's `data.v_type` / `data.txappid` set the stage:
  - `32` (SMS): stage `need_code`, prompt "请输入短信验证码".
  - `23` (Tencent captcha): stage `need_captcha`; Engine writes `RiskPagePath` (a small local
    HTML in Root that loads `TCaptcha.js`, opens the captcha with `txappid`, and on success
    shows + copies `KGCodeTX|{"ticket":…,"randstr":…,"txappid":…}`) and opens it in the default
    browser.

  Retry rules:
  - One slot: a newer risk event replaces the pending one (new event id + retry).
  - `stillCurrent` is the operation's own guard captured at hook time (`PlayEpochCurrent` for
    playback, `_searchSerial` + keyword + source for search, `_kgAuthGeneration` for login,
    preview id for playlist browse, `_recommendSerial` for recommendations, daily epoch). After
    verification succeeds, the retry runs only if `stillCurrent()` is still true; otherwise it
    is dropped and only the notice is cleared.
  - `KugouRiskCancel()` and closing the dialog clear the slot and drop the retry.
  - A retry that hits risk again stores a fresh event and reopens the dialog (each round needs
    a user action, so no cap is needed).
  - Mix prefetch (`Task.Run` in `UpdateMix`) never raises a dialog: a risk failure there just
    fails the prefetch; the synchronous `StartPlayAt` path will raise it when the song starts.

  UI entry points are new `UiState` fields: `KugouRiskEventId`, `KugouRiskStage`,
  `KugouRiskType`, `KugouRiskNotice` (the verify page is written to `Root/kg_verify.html` by
  `Engine.OpenKugouRiskPage()`).
- `Engine.KugouRiskSubmit(string code)` -> `Kugou.SideDt(eventId, type, code)`; on success the
  risk state clears and the stored retry action is posted; failures set stage `failed` with a
  notice and keep the dialog open. `Engine.KugouRiskCancel()` clears state and drops the retry.
- Hook `HandleKugouRisk` in the catch blocks of: `Search`, `SearchMore`, `PreviewPlaylist`,
  `LoadPlaylist`, `LoadRecommendations`, `StartKugouStation` (daily), `RefreshKugouAccount` /
  `KugouUserPlaylists`, `StartPlayAt` (`KugouStream`), and the Kugou login calls
  (`BeginKugouQrLogin`, `PollKugouLogin`, `KugouSendSms`, `KugouLoginBySms`,
  `KugouLoginByPassword`, `KugouTokenLogin`). Each stores the retry that re-invokes the same
  operation behind its own `stillCurrent` guard.
- `KugouTrackNames` backfill never blocks playback and never opens the dialog: on any failure
  (including risk) it falls back to the stored fields.
- New `RiskWindow` (owned small window, same chrome as `LoginWindow`): shows stage text, one
  input + submit for `need_code`/`need_captcha` (with "重新打开验证页" button for captcha), and
  取消. `PlayerView` opens it when `KugouRiskEventId` becomes non-empty and closes it when the
  id clears.
- `RegisterDev` wiring: on `Engine.Start`, if the lite slot has no `dfid`, a background
  best-effort `Kugou.RegisterDev()` runs once (exceptions logged, never surfaced).

## Approaches considered

- Risk verify UI: (a) owned `RiskWindow` (picked — works from any page and from background
  prefetch), (b) reuse the settings sheet overlay (hidden when the sheet is closed; wrong
  surface for a blocking challenge), (c) status-bar notice only (cannot submit a code).
- Tencent captcha (v_type 23) inside WPF: (a) local HTML page + default browser + paste the
  `KGCodeTX|…` string back (picked — no WebView2 dependency, TCaptcha.js needs a real browser),
  (b) embedded `WebBrowser` IE control (TCaptcha.js does not support IE11 mode),
  (c) skip v_type 23 (leaves half the challenges unanswerable).
- Login parity: (a) NetEase password tab + Kugou token tab (picked — symmetric fallbacks),
  (b) NetEase password only (leaves "Kugou has no cookie tab" open), (c) leave both (status quo).

## New visible strings (zh-CN / en)

| Key | en |
|---|---|
| 安全验证 | Security verification |
| 酷狗要求安全验证，请完成验证后重试 | Kugou requires security verification. Complete it and retry. |
| 正在获取酷狗验证信息… | Loading Kugou verification info… |
| 请输入短信验证码 | Enter the SMS code |
| 请在浏览器完成验证，然后把显示的验证字符串粘贴到这里 | Complete the verification in the browser, then paste the code string shown here |
| 重新打开验证页 | Reopen verification page |
| 提交验证 | Submit verification |
| 取消 | Cancel |
| 正在提交验证… | Submitting verification… |
| 酷狗验证成功，正在重试… | Kugou verification passed. Retrying… |
| 酷狗验证失败： | Kugou verification failed: |
| 无法获取酷狗验证信息： | Could not load Kugou verification info: |
| 登录酷狗 | Sign in to Kugou |
| 暂时无法查询酷狗扫码状态： | Could not check Kugou QR status: |
| 酷狗短信登录仅支持中国大陆手机号（+86） | Kugou SMS sign-in supports mainland China (+86) numbers only |
| 令牌 | Token |
| userid | userid |
| token | token |
| 粘贴酷狗账号的 userid 和 token | Paste the Kugou account userid and token |
| 请输入 userid 和 token | Enter userid and token |
| 账号密码 | Account password (existing key) |
| 手机号 / 邮箱 | Phone / email |
| 网易云登录失败： | NetEase sign-in failed: |
| 请检查账号或密码 | Check the account or password |
| 请先输入账号和密码 | Enter the account and password first |
| 该手机号关联多个账号，请选择要登录的账号 | This phone number is linked to multiple accounts. Choose one to sign in. |
| 验证页已打开 | Verification page opened |
| 酷狗令牌登录 | Kugou token sign-in (window hint) |

## Verification

- `cmd /c build.bat` Full + Lite + Verify all green.
- New Verify assertions: KRC type 0/1 split; `Lyrics.Build` romanization timing; `AudioInfo`
  request shape via injected sender; `LoginByToken` request shape; risk event detection helper;
  `+86` phone normalization; NetEase password request shape (seam); new wiring/string checks.
- Manual: real account checks for NetEase password login, Kugou token login, multi-account
  picker, recent-play cover/duration, KKUGOU risk prompt when triggered.
