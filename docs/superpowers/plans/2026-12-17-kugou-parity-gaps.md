# Kugou Parity Gaps Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Close the remaining NetEase/Kugou gaps in login, recent-play data, playback history, lyrics and risk verification.

**Architecture:** Additive changes on the Kugou branch: two new `KugouClient` endpoints (`AudioInfo` / `AudioDetail`) plus a pure metadata parser feed history backfill; `RecentEntry` carries cover/album/duration; `LyricLine` gains `Romanization` fed by KRC `type 0` and NetEase `romalrc`; NetEase gets a password login tab and Kugou a token login tab; Kugou SMS supports `+86` and a 34175 account picker; risk challenges (`ssa-code` / 20028) are routed through `Engine.HandleKugouRisk` into a new owned `RiskWindow` backed by `GetVerifyInfo` / `SideDt`.

**Tech Stack:** C# (net48, WPF), framework assemblies only, JavaScriptSerializer via `Util`, offline reflection-based `tests/Verify.cs`.

**Spec:** `docs/superpowers/specs/2026-12-17-kugou-parity-gaps-design.md`

## Global Constraints

- net48, `<LangVersion>latest</LangVersion>`, framework assemblies only; no new NuGet packages.
- Every visible string must exist in both `src/Lang/zh-CN.json` (value = the key literal) and `src/Lang/en.json` (real English, never equal to the key for listed visible keys). Duplicate keys are forbidden (lang parity gate).
- One state source: `UiState` snapshot; UI threads read snapshots only; networking runs on the Engine worker through `Post(...)`.
- Theme/Ui.xaml tokens only; no new colors; Yellow is the only accent.
- Verify stays offline: injected senders (`MakeKugouSender`) or pure helpers; never hit the network in tests.
- Verification command: `cmd /c build.bat` — must end with `OK: all checks passed` (non-zero exit on any fail).
- Commit after each task; do not bump the plugin version; do not touch unrelated files.
- Kugou upstream reference (MIT, commit `43136d7`): `/tmp/moekoe-research/kugoumusicapi`.

## Review Focus

1. **Stale risk retry** after the listener changed song, search, or login while the verify window is open -> retry must be dropped, never hijack newer playback (Task 7 `stillCurrent` + Task 8 hooks).
2. **Old `ncm_playback_history.json`** without `cover`/`album`/`duration`, mixed NetEase/Kugou ids -> loads with defaults and `PlayFromHistory` still plays (Task 2).
3. **Kugou `/v1/audio/audio` hash variants**: the response row's `hash` is the 128 hash while the requested hash may be `hash_flac`; unknown hash must fall back silently to stored fields (Task 1 parser, Task 2 caller).
4. **KRC `[language:]` with only `type 0` or malformed base64** -> romanization parsed or silently skipped; lyrics still load (Task 3).
5. **Risk page / login error edges**: `txappid` with quotes/tags is stripped before it reaches `RiskPageHtml` (Task 7); NetEase password login non-JSON / error code becomes an `SmsLoginError`-style notice and preserves the old session (Task 4); Kugou token login with non-object `secu_params` stores the token or reports failure without corrupting the slot (Task 5).

---

### Task 1: Kugou audio metadata endpoints and parser

**Files:**
- Modify: `src/KugouClient.cs` (after `EverydayRecommend`, before `QrKey`)
- Modify: `src/Engine.cs` (after `KugouEverydayTracks`, before `KugouUserPlaylists`)
- Test: `tests/Verify.cs` (`CheckKugouMedia`, before its final `Pass(...)`)

**Interfaces:**
- Consumes: `BuildRequest(...)`, `Send(...)`, `KugouCrypto.SignParamsKey(data, appid, clientver, lite)`, `Util.Obj/List/Str/Long/Double`.
- Produces:
  - `KugouClient.AudioInfo(IEnumerable<string> hashes)` -> `Dictionary<string, object>`: POST `http://kmr.service.kugou.com/v1/audio/audio`, body `{appid, clienttime:<unix ms>, clientver, data:[{hash:<lower>, audio_id:0}], dfid:<slot.Dfid or "-">, key:<SignParamsKey(unixMs, AppId, ClientVer, Lite)>, mid:<Device.Mid>}` plus `token`/`userid` when the slot has them; `encryptType "android"`, `xRouter "kmr.service.kugou.com"`, extra header `Content-Type: application/json`.
  - `KugouClient.AudioDetail(IEnumerable<string> audioIds)` -> `Dictionary<string, object>`: POST `https://gateway.kugou.com/kmr/v2/audio`, body `{data:[{entity_id:<long>}], fields:"base,album_info,authors.base"}`, android, `xRouter "openapi.kugou.com"`, extra headers `KG-TID: 238`, `Content-Type: application/json`.
  - `Engine.ParseKugouAudioMetadata(Dictionary<string, object> infoBody, Dictionary<string, object> detailBody)` `internal static` -> `Dictionary<string, Track>` keyed by every lowercased hash variant (`hash`, `hash_128`, `hash_320`, `hash_flac`, `hash_high`, `hash_ape`, `hash_super`) present on each `infoBody.data[]` row. Row fields: `audio_id`, `audio_name` (`"Artist - Title"` split on first `" - "`), `timelength` (ms). Detail rows keyed by `base.album_audio_id` (string) supply `base.songname`, `base.author_name`, `base.album_name`, `album_info.cover` (`{size}` -> `480`); detail wins over `audio_name` when non-empty. Every returned `Track` has `Source = "kugou"`, `Id = <hash key>`, `Duration = timelength / 1000.0`.

- [ ] **Step 1: Write the failing assertions in `CheckKugouMedia`**

Before the existing final `Pass("kugou KRC decode/parse and search/url/lyric request shapes pass");`, add:

```csharp
var recAudio = new List<object>();
Delegate audioSender = MakeKugouSender(asm, rq =>
{
    recAudio.Add(rq);
    Type rt8 = asm.GetType("Hd2Qd.HD2Music.KugouResponse");
    object r8 = Activator.CreateInstance(rt8);
    rt8.GetField("HttpStatus").SetValue(r8, 200);
    rt8.GetField("Ok").SetValue(r8, true);
    rt8.GetField("RawText").SetValue(r8, "{\"status\":1,\"data\":[]}");
    rt8.GetField("Body").SetValue(r8, new Dictionary<string, object> { { "status", 1 }, { "data", new List<object>() } });
    return r8;
});
object ac = ct.GetConstructors()[0].Invoke(new object[] { dev, false, tmp, audioSender });
ct.GetMethod("AudioInfo", BindingFlags.Public | BindingFlags.Instance).Invoke(ac, new object[] { new[] { "B04ED0F01ABBB62B9D22EC4616ED8AFE" } });
string aiUrl = (string)recAudio[0].GetType().GetField("Url").GetValue(recAudio[0]);
string aiBody = (string)recAudio[0].GetType().GetField("Body").GetValue(recAudio[0]);
string aiRouter = ((Dictionary<string, string>)recAudio[0].GetType().GetField("Headers").GetValue(recAudio[0]))["x-router"];
if (!aiUrl.StartsWith("http://kmr.service.kugou.com/v1/audio/audio?") || aiRouter != "kmr.service.kugou.com"
    || !aiBody.Contains("\"hash\":\"b04ed0f01abbb62b9d22ec4616ed8afe\"") || !aiBody.Contains("\"audio_id\":0")
    || !aiBody.Contains("\"key\":") || !aiBody.Contains("\"clienttime\":")) { Fail("kugou audio/audio request wrong: " + aiUrl + " " + aiBody); return; }
recAudio.Clear();
ct.GetMethod("AudioDetail", BindingFlags.Public | BindingFlags.Instance).Invoke(ac, new object[] { new[] { "116175816" } });
string adUrl = (string)recAudio[0].GetType().GetField("Url").GetValue(recAudio[0]);
string adBody = (string)recAudio[0].GetType().GetField("Body").GetValue(recAudio[0]);
var adHeaders = (Dictionary<string, string>)recAudio[0].GetType().GetField("Headers").GetValue(recAudio[0]);
if (!adUrl.StartsWith("https://gateway.kugou.com/kmr/v2/audio?") || adHeaders["x-router"] != "openapi.kugou.com"
    || adHeaders["KG-TID"] != "238" || !adBody.Contains("\"entity_id\":116175816")
    || !adBody.Contains("\"fields\":\"base,album_info,authors.base\"")) { Fail("kugou kmr/v2/audio request wrong: " + adUrl + " " + adBody); return; }
Type engineT = asm.GetType("Hd2Qd.HD2Music.Engine", true);
MethodInfo parseAudio = engineT.GetMethod("ParseKugouAudioMetadata", BindingFlags.NonPublic | BindingFlags.Static);
if (parseAudio == null) { Fail("Engine.ParseKugouAudioMetadata is missing"); return; }
var infoBody = new Dictionary<string, object>
{
    { "status", 1 },
    { "data", new List<object> { new Dictionary<string, object> {
        { "hash", "f7efefaae7cbc945b51398046861033f" },
        { "hash_flac", "b04ed0f01abbb62b9d22ec4616ed8afe" },
        { "audio_id", "116175816" }, { "audio_name", "韩可可 - 失眠的夜 (女版)" }, { "timelength", "205270" } } } }
};
var detailBody = new Dictionary<string, object>
{
    { "status", 1 },
    { "data", new List<object> { new Dictionary<string, object> {
        { "base", new Dictionary<string, object> { { "album_audio_id", 116175816 }, { "songname", "Johnny B. Goode" }, { "author_name", "The Beach Boys" }, { "album_name", "Wonderworld Of Hits" } } },
        { "album_info", new Dictionary<string, object> { { "cover", "http://imge.kugou.com/stdmusic/{size}/20190129/x.jpg" } } } } } }
};
var parsedAudio = parseAudio.Invoke(null, new object[] { infoBody, detailBody }) as Dictionary<string, Track>;
if (parsedAudio == null || !parsedAudio.ContainsKey("b04ed0f01abbb62b9d22ec4616ed8afe") || !parsedAudio.ContainsKey("f7efefaae7cbc945b51398046861033f"))
{ Fail("kugou audio metadata must map every hash variant of the row"); return; }
Track audioRow = parsedAudio["b04ed0f01abbb62b9d22ec4616ed8afe"];
if (audioRow.Source != "kugou" || audioRow.Id != "b04ed0f01abbb62b9d22ec4616ed8afe" || audioRow.Title != "Johnny B. Goode"
    || audioRow.Artist != "The Beach Boys" || audioRow.Album != "Wonderworld Of Hits"
    || Math.Abs(audioRow.Duration - 205.27) > 0.01
    || audioRow.CoverUrl != "http://imge.kugou.com/stdmusic/480/20190129/x.jpg")
{ Fail("kugou audio metadata parse mismatch: " + audioRow.Title + " / " + audioRow.Artist + " / " + audioRow.CoverUrl + " / " + audioRow.Duration); return; }
var infoOnly = parseAudio.Invoke(null, new object[] { infoBody, new Dictionary<string, object> { { "status", 1 }, { "data", new List<object>() } } }) as Dictionary<string, Track>;
if (infoOnly == null || !infoOnly.TryGetValue("f7efefaae7cbc945b51398046861033f", out Track fallbackRow)
    || fallbackRow.Title != "失眠的夜 (女版)" || fallbackRow.Artist != "韩可可" || fallbackRow.Album != ""
    || fallbackRow.CoverUrl != "" || Math.Abs(fallbackRow.Duration - 205.27) > 0.01)
{ Fail("kugou audio metadata must fall back to audio_name split when kmr detail is empty"); return; }
```

- [ ] **Step 2: Run `cmd /c build.bat` and confirm the new failure**

Expected: `FAIL kugou audio/audio request wrong` (or `Engine.ParseKugouAudioMetadata is missing`).

- [ ] **Step 3: Add `AudioInfo` / `AudioDetail` to `KugouClient.cs`**

Follow the existing `EverydayRecommend`/`TopPlaylists` style. `AudioInfo` builds the body exactly as the Interfaces block states (lite appid/clientver from `AppId`/`ClientVer`; `key` from `KugouCrypto.SignParamsKey(unixMs, AppId, ClientVer, Lite)`), `AudioDetail` builds the `kmr/v2/audio` body. Both `return Send(request, "<path>").Body;`.

- [ ] **Step 4: Add `Engine.ParseKugouAudioMetadata`**

Insert after `KugouEverydayTracks`. Read `Util.List(infoBody["data"])` and `Util.List(detailBody["data"])`; build the detail map keyed by `Util.Str(base, "album_audio_id")`; for each info row register every non-empty hash variant field lowercased to a `Track`; fall back to the `audio_name` split when detail fields are empty. Never throw on missing keys.

- [ ] **Step 5: Run `cmd /c build.bat`**

Expected: `OK: all checks passed`.

- [ ] **Step 6: Commit**

```bash
git add src/KugouClient.cs src/Engine.cs tests/Verify.cs
git commit -m "feat: add Kugou audio hash lookup endpoints and metadata parser"
```

---

### Task 2: Recent-play metadata persistence and backfill

**Files:**
- Modify: `src/Engine.cs` (`RecentEntry`, `LoadHistory`, `WriteHistory`, `RecordHistory`, `PlayFromHistory`, `history continue` backfill, new `KugouTrackNames`)
- Test: `tests/Verify.cs` (`CheckKugouWiring`)

**Interfaces:**
- Consumes: `KugouClient.AudioInfo`, `KugouClient.AudioDetail`, `Engine.ParseKugouAudioMetadata` (Task 1).
- Produces:
  - `RecentEntry` fields `CoverUrl`, `Album`, `Duration`.
  - `Engine.KugouTrackNames(IEnumerable<string> hashes)` `internal` -> `Dictionary<string, Track>`: one `Kugou.AudioInfo(hashes)` call, collect `audio_id` strings from `body["data"][]`, one `Kugou.AudioDetail(ids)` call when ids exist, return `ParseKugouAudioMetadata(info, detail)`. Empty input -> empty dictionary; exceptions propagate to callers.
  - `history continue` backfill fills NetEase rows via `Api.TrackNames` and Kugou rows via `KugouTrackNames`; both wrapped so failures are ignored.

- [ ] **Step 1: Add failing tests to `CheckKugouWiring`**

```csharp
// recent history entries carry cover/album/duration through disk roundtrip
object eng = engineOf(asm);
string tmpRoot = Path.Combine(Path.GetTempPath(), "hd2qd-kghist-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tmpRoot);
try
{
    engineType.GetField("Root").SetValue(eng, tmpRoot);
    engineType.GetField("_historyAt", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(eng, DateTime.MinValue);
    var histTrack = new Track { Id = "b04ed0f01abbb62b9d22ec4616ed8afe", Title = "T", Artist = "A", Album = "Al", Duration = 123.4, CoverUrl = "http://imge.kugou.com/x.jpg", Source = "kugou" };
    engineType.GetMethod("RecordHistory", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(eng, new object[] { histTrack, false });
    string histFile = Path.Combine(tmpRoot, "ncm_playback_history.json");
    if (!File.Exists(histFile)) { Fail("history file was not written to the temp root"); return; }
    string histText = File.ReadAllText(histFile);
    if (!histText.Contains("\"cover\":\"http://imge.kugou.com/x.jpg\"") || !histText.Contains("\"album\":\"Al\"") || !histText.Contains("\"duration\":123.4"))
    { Fail("recent history rows must persist cover/album/duration: " + histText); return; }
    engineType.GetField("_historyAt", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(eng, DateTime.MinValue);
    engineType.GetMethod("LoadHistory", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(eng, null);
    var recentList = (System.Collections.IList)engineType.GetField("_recent", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(eng);
    if (recentList.Count != 1) { Fail("LoadHistory did not read the recent row: " + recentList.Count); return; }
    object re = recentList[0];
    var reT = re.GetType();
    if ((string)reT.GetField("CoverUrl").GetValue(re) != "http://imge.kugou.com/x.jpg"
        || (string)reT.GetField("Album").GetValue(re) != "Al"
        || Math.Abs((double)reT.GetField("Duration").GetValue(re) - 123.4) > 0.01)
    { Fail("LoadHistory dropped cover/album/duration"); return; }
    // older history files lack the new keys; they must load with defaults
    File.WriteAllText(histFile, "{\"version\":1,\"checkpoint\":null,\"recent\":[{\"id\":\"123\",\"title\":\"t\",\"artist\":\"a\",\"path\":\"\",\"source\":\"kugou\"}]}");
    engineType.GetMethod("LoadHistory", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(eng, null);
    recentList = (System.Collections.IList)engineType.GetField("_recent", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(eng);
    if (recentList.Count != 1)
    { Fail("LoadHistory dropped an old-format recent row: " + recentList.Count); return; }
    re = recentList[0];
    if ((string)reT.GetField("CoverUrl").GetValue(re) != "" || (string)reT.GetField("Album").GetValue(re) != ""
        || (double)reT.GetField("Duration").GetValue(re) != 0.0)
    { Fail("old history rows must default missing cover/album/duration"); return; }
}
finally { try { Directory.Delete(tmpRoot, true); } catch { } }
if (!engine.Contains("KugouTrackNames(") || !engine.Contains("\"cover\", x.CoverUrl")
    || !engine.Contains("\"album\", x.Album") || !engine.Contains("\"duration\", x.Duration"))
{ Fail("kugou history wiring: KugouTrackNames or recent metadata persistence is missing"); return; }
```

(`engine` is the already-loaded `Engine.cs` text variable in `CheckKugouWiring`.)

- [ ] **Step 2: Run `cmd /c build.bat`**

Expected: `FAIL recent history rows must persist cover/album/duration`.

- [ ] **Step 3: Implement the history changes in `Engine.cs`**

- `RecentEntry`: add `public string CoverUrl = ""; public string Album = ""; public double Duration;`.
- `RecordHistory`: copy `CoverUrl = track.CoverUrl ?? ""`, `Album = track.Album ?? ""`, `Duration = track.Duration`.
- `WriteHistory`: recent row dictionary gains `{ "cover", x.CoverUrl }, { "album", x.Album }, { "duration", x.Duration }`.
- `LoadHistory`: read `CoverUrl = Util.Str(item, "cover") ?? ""`, `Album = Util.Str(item, "album") ?? ""`, `Duration = Util.Double(item, "duration", 0.0)`.
- `PlayFromHistory` Kugou branch: build `new Track { Id = item.Id, Title = item.Title, Artist = item.Artist, Album = item.Album, Duration = item.Duration, CoverUrl = item.CoverUrl, Source = "kugou" }`; if `CoverUrl` empty or `Duration <= 0` or `Album` empty, call `KugouTrackNames(new[] { item.Id })` in try/catch and fill missing fields when a row is returned.
- `history continue` backfill: keep the NetEase `Api.TrackNames` lookup for `!IsKugouTrack(t)`; add `t => IsKugouTrack(t) && string.IsNullOrEmpty(t.CoverUrl) && PlayableHistoryId(t.Id)` -> `KugouTrackNames(ids)` filling `CoverUrl`/`Album`/`Duration` when missing; wrap separately so a Kugou failure never blocks the queue.
- Add `KugouTrackNames` (internal) after `KugouEverydayTracks` as specified in Interfaces. Tracks already having metadata skip the lookup.

- [ ] **Step 4: Run `cmd /c build.bat`**

Expected: `OK: all checks passed`.

- [ ] **Step 5: Commit**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "fix: remember recent-play metadata and backfill Kugou history rows"
```

---

### Task 3: Lyrics romanization

**Files:**
- Modify: `src/LyricLine.cs`
- Modify: `src/Lyrics.cs` (`Build`, `Krc`, `KrcTranslation`)
- Modify: `src/NeteaseClient.cs` (`LyricsFor`)
- Modify: `src/PlayerView.cs` (`RefreshLyricSheet` and the active-row tag loop)
- Test: `tests/Verify.cs` (`CheckKugouMedia`, `CheckKugouWiring`)

**Interfaces:**
- Consumes: existing `Lyrics.Timed`, `Lyrics.Nearest`, `KugouClient.LyricsFor`.
- Produces:
  - `LyricLine.Romanization` (`public string Romanization = "";`).
  - `Lyrics.Krc(string text)` fills `Translation` from `[language:]` `type == 1` and `Romanization` from `type == 0` (type 0 line arrays are joined with no separator; type 1 keeps first part as today).
  - `Lyrics.Build(string wordText, string text, string translationText, string romanizationText = null)` assigns `Romanization = Nearest(Timed(romanizationText), line.At)` for both word-lyrics and plain-lrc branches.
  - `NeteaseClient.LyricsFor` asks `/api/song/lyric/v1` with extra params `{ "rv", 0 }, { "yrv", 0 }`, reads `romalrc.lyric` then `yromalrc.lyric`, passes it as the 4th argument to `Lyrics.Build`.

- [ ] **Step 1: Add failing assertions**

In `CheckKugouMedia`, after the existing `Krc` assertions (the fixture's `[language:]` already contains type 0 `[["ni hao"],["zai jian"]]`), add:

```csharp
if ((string)l0.GetType().GetField("Romanization").GetValue(l0) != "ni hao"
    || (string)l1.GetType().GetField("Romanization").GetValue(l1) != "zai jian")
{ Fail("kugou Krc must fill Romanization from language type 0"); return; }
Type lyrT = asm.GetType("Hd2Qd.HD2Music.Lyrics", true);
var built = (System.Collections.IList)lyrT.GetMethod("Build", BindingFlags.Public | BindingFlags.Static)
    .Invoke(null, new object[] { "[1000,1000](0,500,0)好", "", "[00:01.00]好", "[00:01.00]hao" });
if (built == null || built.Count != 1
    || (string)built[0].GetType().GetField("Translation").GetValue(built[0]) != "好"
    || (string)built[0].GetType().GetField("Romanization").GetValue(built[0]) != "hao")
{ Fail("Lyrics.Build must assign romanization by time"); return; }
var badRows = (System.Collections.IList)lyrT.GetMethod("Krc", BindingFlags.Public | BindingFlags.Static)
    .Invoke(null, new object[] { "[language:!!!]\r\n[1000,500]<0,500,0>x\r\n" });
if (badRows == null || badRows.Count != 1
    || (string)badRows[0].GetType().GetField("Translation").GetValue(badRows[0]) != ""
    || (string)badRows[0].GetType().GetField("Romanization").GetValue(badRows[0]) != "")
{ Fail("Krc must skip malformed language metadata without dropping lines"); return; }
```

In `CheckKugouWiring`, assert:

```csharp
string neteaseSource = File.ReadAllText(SourceOf("src", "NeteaseClient.cs"));
string viewSource = File.ReadAllText(SourceOf("src", "PlayerView.cs"));
if (!neteaseSource.Contains("\"rv\", 0") || !neteaseSource.Contains("romalrc") || !neteaseSource.Contains("yromalrc")
    || !viewSource.Contains("line.Romanization"))
{ Fail("lyric romanization wiring missing in NeteaseClient or PlayerView"); return; }
```

- [ ] **Step 2: Run `cmd /c build.bat`**

Expected: `FAIL kugou media` / `kugou media check threw ...` because `LyricLine.Romanization` or `Lyrics.Build`'s 4-argument shape is not there yet.

- [ ] **Step 3: Implement `Lyrics.cs` / `LyricLine.cs`**

- Add the field to `LyricLine`.
- Replace `KrcTranslation(string base64)` with `static List<string> KrcLanguage(string base64, long type, bool joinParts)`; iterate `root["content"]` sections, match `Util.Long(section, "type", -1L) == type`; for each entry of `lyricContent`: string -> add; list -> add `parts[0]` or `string.Concat(parts)` per `joinParts`.
- In `Krc`: parse `[language:]` once; compute `translation = KrcLanguage(b64, 1, false)` and `romanization = KrcLanguage(b64, 0, true)`; after sorting assign `lines[i].Translation` and `lines[i].Romanization`.
- Update `Build` signature and both assignment branches (`item.Translation = ...; item.Romanization = romanizationText == null ? "" : Nearest(romaRows, item.At);`).

- [ ] **Step 4: Implement `NeteaseClient.LyricsFor` romanization**

Add the two params to the `/api/song/lyric/v1` payload, extract `roma` as specified, pass to `Lyrics.Build`. Do not change the fallback conditions (`rows.Count == 0` online fallback stays).

- [ ] **Step 5: Implement the PlayerView lyric-sheet line**

In `RefreshLyricSheet` after `translation`, add a `TextBlock romanization` (Text `line.Romanization ?? ""`, `FontSize = 12.5 * _lyricFontScale`, `Foreground = Theme.Muted`, `Opacity = 0.68`, wrap, centered, `Visibility = string.IsNullOrEmpty(line.Romanization) ? Visibility.Collapsed : Visibility.Visible`, `Margin = new Thickness(0.0, 0.0, 0.0, 2.0)`), append to `words`, and extend the row tag to `new TextBlock[] { at, text, translation, romanization }`. In the active-row loop where `blocks[2]` is styled, add `blocks[3].FontSize = (active ? 14.0 : 12.5) * _lyricFontScale;` and `blocks[3].Foreground = Theme.Muted;`.

- [ ] **Step 6: Run `cmd /c build.bat`**

Expected: `OK: all checks passed`.

- [ ] **Step 7: Commit**

```bash
git add src/LyricLine.cs src/Lyrics.cs src/NeteaseClient.cs src/PlayerView.cs tests/Verify.cs
git commit -m "feat: parse KRC romanization and NetEase romalrc into lyric rows"
```

---

### Task 4: NetEase account-password login

**Files:**
- Modify: `src/NeteaseClient.cs` (near `SendSms`/`ValidateSms`)
- Modify: `src/Engine.cs` (fields near `_cookieNotice`; property near `CookieNotice`; `Snapshot`; new `NeteasePasswordLogin`)
- Modify: `src/UiState.cs` (new `PasswordNotice`)
- Modify: `src/LoginWindow.cs` (NetEase `password` tab + panel + Update)
- Modify: `src/Lang/zh-CN.json`, `src/Lang/en.json`
- Test: `tests/Verify.cs` (`CheckKugouWiring`)

**Interfaces:**
- Produces:
  - `NeteaseClient.PasswordPayload(string account, string password)` `internal static` -> `Dictionary<string, object>`: `username` = trimmed account, `password` = lowercase md5 hex (`KugouCrypto.Md5Hex(password)`), `rememberLogin` = `"true"`.
  - `NeteaseClient.PasswordLogin(Session candidate, string account, string password)` -> `void`; throws `SmsLoginError` on failure. Seeds cookies with a best-effort GET `https://music.163.com/` on `candidate`, POSTs `Weapi.Params(PasswordPayload(...), candidate.Csrf)` to `"https://music.163.com" + Weapi.Path("/api/login")`, maps `code == 200` + `candidate.LoggedIn` to success, `-460`/`QrVerification` keys to `"网易云要求安全验证（<code>），请在官网登录"`, anything else (including non-JSON, `ArgumentException`) to `"网易云登录失败：请检查账号或密码" + (code.HasValue ? "（<code>）" : "")`.
  - `Engine.NeteasePasswordLogin(string account, string password)`: empty input -> `_passwordNotice = "请先输入账号和密码"`; otherwise bump `_authGeneration`, set `"正在登录…"`, post worker: `PasswordLogin` -> `Account()` (require Uid) -> `Playlists` (best-effort) -> `AcceptSession(generation, candidate, accountInfo, lists)` -> `_passwordNotice = "登录成功"`; on any exception set `_passwordNotice = ex.Message` behind the generation check.
  - `Engine.PasswordNotice` property (same shape as `CookieNotice`); `UiState.PasswordNotice`.

- [ ] **Step 1: Add failing assertions to `CheckKugouWiring`**

```csharp
Type neteaseT = asm.GetType("Hd2Qd.HD2Music.NeteaseClient", true);
MethodInfo payload = neteaseT.GetMethod("PasswordPayload", BindingFlags.NonPublic | BindingFlags.Static);
if (payload == null) { Fail("NeteaseClient.PasswordPayload is missing"); return; }
var pp = payload.Invoke(null, new object[] { " user@example.com ", "secret" }) as Dictionary<string, object>;
if (pp == null || (string)pp["username"] != "user@example.com" || (string)pp["password"] != "5ebe2294ecd0e0f08eab7690d2a6ee69" || (string)pp["rememberLogin"] != "true")
{ Fail("NeteaseClient.PasswordPayload must md5 the password and trim the account"); return; }
string neteaseText = File.ReadAllText(SourceOf("src", "NeteaseClient.cs"));
string loginText = File.ReadAllText(SourceOf("src", "LoginWindow.cs"));
if (!neteaseText.Contains("PasswordLogin(") || !neteaseText.Contains("/api/login")
    || !engine.Contains("NeteasePasswordLogin(") || !loginText.Contains("Tab(\"password\""))
{ Fail("NetEase password login wiring is missing"); return; }
```

- [ ] **Step 2: Add the bilingual keys to both `src/Lang/zh-CN.json` and `src/Lang/en.json`**

zh-CN (value = key): `"使用网易云账号密码登录。"`, `"手机号 / 邮箱"`, `"请先输入账号和密码"`, `"网易云登录失败：请检查账号或密码"`.
en: `"使用网易云账号密码登录。"`: `"Sign in with your NetEase account password."`, `"手机号 / 邮箱"`: `"Phone / email"`, `"请先输入账号和密码"`: `"Enter the account and password first"`, `"网易云登录失败：请检查账号或密码"`: `"NetEase sign-in failed: check the account or password"`.

- [ ] **Step 3: Run `cmd /c build.bat`**

Expected: `FAIL NeteaseClient.PasswordPayload is missing`.

- [ ] **Step 4: Implement `PasswordPayload` + `PasswordLogin` in `NeteaseClient.cs`**

Place before `SendSms`. Reuse the error-message pattern from `SmsRequest`/`ValidateSms` (`QrVerification` map, `SmsLoginError`). For the cookie seed: `try { HttpJson.Send("https://music.163.com/", candidate, null, "GET"); } catch { }`.

- [ ] **Step 5: Wire Engine state and login**

Add `_passwordNotice`, `PasswordNotice`, Snapshot field, and `NeteasePasswordLogin` as in Interfaces (copy the `CookieLogin` worker shape).

- [ ] **Step 6: Add the LoginWindow tab and panel**

In the constructor: `tabs.Children.Add(Tab("password", "账号密码"));`, `_nePassPanel = BuildNeteasePasswordPanel();`, add to `neteasePanels`. Panel fields: hint label `"使用网易云账号密码登录。"`; `_nePassUser` (`Style = Theme.S("Input")`, `Height = 38.0`, `Tag = "手机号 / 邮箱"`); `_nePassPassword` (`Tag = "密码"`, same height, 10px top margin); `SmallButton("登录", delegate { _engine.NeteasePasswordLogin(_nePassUser.Text, _nePassPassword.Text); })`; `_nePassStatus` (11pt yellow, wrap). `ShowTab`: toggle `_nePassPanel.Visibility` and focus `_nePassUser` for `"password"`. `Update`: `if (_nePassStatus != null) _nePassStatus.Text = I18n.Text(_engine.PasswordNotice);`.

- [ ] **Step 7: Run `cmd /c build.bat`**

Expected: `OK: all checks passed` (the lang parity and login-window build gates cover the new panel and keys).

- [ ] **Step 8: Commit**

```bash
git add src/NeteaseClient.cs src/Engine.cs src/UiState.cs src/LoginWindow.cs src/Lang/zh-CN.json src/Lang/en.json tests/Verify.cs
git commit -m "feat: add NetEase account-password sign-in tab"
```

---

### Task 5: Kugou token login

**Files:**
- Modify: `src/KugouClient.cs` (near `LoginByPassword`; add AES key constants next to the Lite T1/T2 constants)
- Modify: `src/Engine.cs` (new `KugouTokenLogin`)
- Modify: `src/LoginWindow.cs` (Kugou `kugou-token` tab + panel + Update)
- Modify: `src/Lang/zh-CN.json`, `src/Lang/en.json`
- Test: `tests/Verify.cs` (`CheckKugouMedia`, `CheckKugouWiring`)

**Interfaces:**
- Consumes: `KugouCrypto.CryptoAesEncryptWithKey`, `KugouCrypto.CryptoAesEncryptHexWithIv`, `KugouCrypto.CryptoRsaEncrypt`, `AdoptLoginData`, `KugouLoginOutcome`.
- Produces: `KugouClient.LoginByToken(string userId, string token)` -> `Dictionary<string, object>` ported from `module/login_token.js`:
  - constants: standard `key = 90b8382a1bb4ccdcf063102053fd75b8`, `iv = f063102053fd75b8`; lite `key = c24f74ca2820225badc01946dba4fdf7`, `iv = adc01946dba4fdf7`; T1/T2 keys already in the class.
  - `dateNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()`; `effectiveToken = string.IsNullOrEmpty(token) ? slot.Token : token`; `effectiveUser = string.IsNullOrEmpty(userId) ? (string.IsNullOrEmpty(slot.UserId) ? "0" : slot.UserId) : userId`.
  - `p3 = CryptoAesEncryptHexWithIv(Util.Serialize({clienttime: dateNow/1000, token: effectiveToken}), lite ? liteKey : key, lite ? liteIv : iv)`.
  - `encryptParams = CryptoAesEncryptWithKey(new Dictionary<string, object>())`; `pk = CryptoRsaEncrypt({clienttime_ms: dateNow, key: encryptParams.Value}, Lite)`.
  - `t2 = CryptoAesEncryptHexWithIv(Device.Uuid + "|0f607264fc6318a92b9e13c65db7cd3c|" + Device.Mac + "|" + Device.Dev + "|" + dateNow, LiteT2Key, LiteT2Iv)`; `t1 = CryptoAesEncryptHexWithIv((string.IsNullOrEmpty(slot.T1) ? "" : slot.T1) + "|" + dateNow, LiteT1Key, LiteT1Iv)`.
  - body: `{dfid: slot.Dfid or "-", p3, plat: 1, t1: Lite ? t1 : 0, t2: Lite ? t2 : 0, t3: "MCwwLDAsMCwwLDAsMCwwLDA=", pk, params: encryptParams.Key, userid: effectiveUser, clienttime_ms: dateNow}` plus `dev: Device.Dev` when `Lite`.
  - `POST http://login.user.kugou.com/v5/login_by_token`, android, default params; `if (status == 1 && data != null) AdoptLoginData(data, encryptParams.Key, slot); return body;`.
  - `Engine.KugouTokenLogin(string userId, string token)`: trimmed empty -> `_kgLoginNotice = "请输入 userid 和 token"`; else bump `_kgAuthGeneration`, `_kgLoginNotice = "正在登录…"`, post worker: `body = Kugou.LoginByToken(user, tok)`; `if (Util.Long(body, "status", 0L) == 1L) KugouLoginOutcome(generation, body); else _kgLoginNotice = "酷狗登录失败：请检查 userid 和 token"`; any exception -> `KugouLoginErrorMessage(ex)`; all behind the generation guard.

- [ ] **Step 1: Add failing assertions to `CheckKugouMedia`**

Build a fresh recording list + sender (same shape as `loginReq`/`loginSender`, returning `{"status":1,"data":{}}`), construct `LoginByToken`'s client with it, call `LoginByToken("UIDT", "TOKT")` and assert:

```csharp
// token login request shape (recording sender returning {"status":1,"data":{}})
string tkUrl = (string)tokenReq[0].GetType().GetField("Url").GetValue(tokenReq[0]);
string tkBody = (string)tokenReq[0].GetType().GetField("Body").GetValue(tokenReq[0]);
if (!tkUrl.StartsWith("http://login.user.kugou.com/v5/login_by_token?") || !tkBody.Contains("\"p3\":")
    || !tkBody.Contains("\"t3\":\"MCwwLDAsMCwwLDAsMCwwLDA=\"") || !tkBody.Contains("\"pk\":")
    || !tkBody.Contains("\"params\":") || !tkBody.Contains("\"userid\":\"UIDT\"") || !tkBody.Contains("\"dev\":"))
{ Fail("kugou login_by_token request wrong: " + tkUrl + " " + tkBody); return; }
```

In `CheckKugouWiring`: `src/KugouClient.cs` contains `LoginByToken(`, `login_by_token` and `AdoptLoginData(result, encryptParams.Value, slot)`; `src/Engine.cs` contains `KugouTokenLogin(`; `src/LoginWindow.cs` contains `KugouTab("kugou-token"` and `_engine.KugouTokenLogin(`.

- [ ] **Step 2: Add the bilingual keys to both Lang files**

zh-CN: `"令牌"`, `"userid"`, `"token"`, `"粘贴酷狗账号的 userid 和 token"`, `"请输入 userid 和 token"`, `"酷狗登录失败：请检查 userid 和 token"`.
en: `"Token"`, `"userid"`, `"token"`, `"Paste the Kugou account userid and token"`, `"Enter userid and token"`, `"Kugou sign-in failed: check the userid and token"`.

- [ ] **Step 3: Run `cmd /c build.bat`**

Expected: `FAIL kugou login_by_token ...` or missing method.

- [ ] **Step 4: Implement `KugouClient.LoginByToken` and `Engine.KugouTokenLogin`**

Follow the Interfaces block; place the method before `LoginByPassword` in `KugouClient.cs` and `KugouTokenLogin` right after `KugouLoginByPassword` in `Engine.cs`.

- [ ] **Step 5: Add the LoginWindow Kugou token tab**

`kgTabs.Children.Add(KugouTab("kugou-token", "令牌"));`; `_kgTokenPanel = BuildKugouTokenPanel();` added to `kgPanels`; `ShowKugouTab` toggles `_kgTokenPanel` and focuses `_kgTokenUser`; panel: hint `"粘贴酷狗账号的 userid 和 token"`, `_kgTokenUser` (`Style = Theme.S("Input")`, `Height = 38.0`, `Tag = "userid"`), `_kgToken` (`Tag = "token"`, 10px top margin), `SmallButton("登录", delegate { _engine.KugouTokenLogin(_kgTokenUser.Text, _kgToken.Text); })`, `_kgTokenStatus` (11pt yellow, wrap). `Update`: `if (_kgTokenStatus != null) _kgTokenStatus.Text = I18n.Text(state.KugouLoginNotice ?? "");`.

- [ ] **Step 6: Run `cmd /c build.bat`**

Expected: `OK: all checks passed`.

- [ ] **Step 7: Commit**

```bash
git add src/KugouClient.cs src/Engine.cs src/LoginWindow.cs src/Lang/zh-CN.json src/Lang/en.json tests/Verify.cs
git commit -m "feat: add Kugou userid/token sign-in tab"
```

---

### Task 6: Kugou SMS +86, multi-account picker, tooltip and QR poll notice

**Files:**
- Modify: `src/Engine.cs` (`ParseKugouPhone`, `ParseKugouAccounts`, `KugouSendSms`, `KugouLoginBySms`, new `KugouChooseAccount`, `KugouLoginOutcome`, `PollKugouLogin`, fields `_kgSmsCode`/`_kgAccounts`, `Snapshot`)
- Modify: `src/UiState.cs` (`KugouAccountChoice`, `KugouAccounts`)
- Modify: `src/LoginWindow.cs` (SMS panel account buttons)
- Modify: `src/PlayerView.cs` (account tooltip)
- Modify: `src/Lang/zh-CN.json`, `src/Lang/en.json`
- Test: `tests/Verify.cs` (`CheckKugouWiring`)

**Interfaces:**
- Produces:
  - `Engine.ParseKugouPhone(string input)` `internal static` -> `string`: trim; strip a leading `+86` (and following spaces); any other leading `+` -> `""`; otherwise `^\d{5,20}$` match returns digits else `""`.
  - `Engine.ParseKugouAccounts(Exception ex)` `internal static` -> `List<KugouAccountChoice>`: from `KugouApiException.Response.Body["data"]["info_list"]` list; each `KugouAccountChoice { UserId = Str(item,"userid"), Nickname = Str(item,"nickname") fallback Str(item,"user_name"), Grade = Str(item,"p_grade") fallback Str(item,"grade") }`; empty list otherwise. Never throws.
  - `public sealed class KugouAccountChoice { public string UserId = ""; public string Nickname = ""; public string Grade = ""; }` in `UiState.cs`; `UiState.KugouAccounts` list; `Snapshot` copies `new List<KugouAccountChoice>(_kgAccounts)`.
  - `Engine.KugouChooseAccount(string userId)` public: requires `_kgSmsPhone` and `_kgSmsCode`; bumps `_kgAuthGeneration`, sets `"正在登录…"`, posts `Kugou.LoginByVerifyCode(phone, code, userId)` -> `KugouLoginOutcome`; exceptions -> `KugouLoginErrorMessage`; all generation-guarded.
  - `KugouLoginOutcome`: on success also clears `_kgAccounts` and `_kgSmsCode`.
  - `KugouSendSms`: uses `ParseKugouPhone`; empty -> `"酷狗短信登录仅支持中国大陆手机号（+86）"` when input starts with `"+"`, else `"请输入手机号"`; on send clears `_kgAccounts` and `_kgSmsCode`.
  - `KugouLoginBySms`: stores `_kgSmsCode = value`; catch: `ParseKugouAccounts(ex)` non-empty -> store choices, `_kgLoginNotice = "该手机号关联多个账号，请选择要登录的账号"`; else existing `KugouLoginErrorMessage(ex)`.
  - `PollKugouLogin` catch -> behind `generation == _kgGeneration`: `_kgQrNotice = "暂时无法查询酷狗扫码状态：" + ex.Message`.

- [ ] **Step 1: Add failing assertions to `CheckKugouWiring`**

```csharp
MethodInfo parsePhone = engineType.GetMethod("ParseKugouPhone", BindingFlags.NonPublic | BindingFlags.Static);
if (parsePhone == null) { Fail("Engine.ParseKugouPhone is missing"); return; }
if ((string)parsePhone.Invoke(null, new object[] { "+86 13800000000" }) != "13800000000"
    || (string)parsePhone.Invoke(null, new object[] { "13800000000" }) != "13800000000"
    || (string)parsePhone.Invoke(null, new object[] { "+1 4155550123" }) != ""
    || (string)parsePhone.Invoke(null, new object[] { "abc" }) != "")
{ Fail("Engine.ParseKugouPhone must accept +86 prefix and reject other countries"); return; }
MethodInfo parseAccounts = engineType.GetMethod("ParseKugouAccounts", BindingFlags.NonPublic | BindingFlags.Static);
Type kgExT = asm.GetType("Hd2Qd.HD2Music.KugouApiException", true);
Type kgRespT = asm.GetType("Hd2Qd.HD2Music.KugouResponse", true);
if (parseAccounts == null) { Fail("Engine.ParseKugouAccounts is missing"); return; }
object kgResp = Activator.CreateInstance(kgRespT);
kgRespT.GetField("Body").SetValue(kgResp, new Dictionary<string, object> { { "data", new Dictionary<string, object> { { "info_list", new List<object> { new Dictionary<string, object> { { "userid", "1001" }, { "nickname", "熊" }, { "p_grade", "9" } } } } } } });
object kgEx = Activator.CreateInstance(kgExT, new object[] { "x", (int?)34175, "", kgResp });
var acct = (System.Collections.IList)parseAccounts.Invoke(null, new object[] { kgEx });
if (acct == null || acct.Count != 1
    || (string)acct[0].GetType().GetField("UserId").GetValue(acct[0]) != "1001"
    || (string)acct[0].GetType().GetField("Nickname").GetValue(acct[0]) != "熊"
    || (string)acct[0].GetType().GetField("Grade").GetValue(acct[0]) != "9")
{ Fail("Engine.ParseKugouAccounts must read info_list choices"); return; }
if (((System.Collections.IList)parseAccounts.Invoke(null, new object[] { new ApiException("x") })).Count != 0)
{ Fail("ParseKugouAccounts must return empty for non-Kugou exceptions"); return; }
string viewText = File.ReadAllText(SourceOf("src", "PlayerView.cs"));
if (!engine.Contains("KugouChooseAccount(") || !engine.Contains("暂时无法查询酷狗扫码状态：")
    || !login.Contains("_kgAccountHost") || !login.Contains("KugouChooseAccount(")
    || !viewText.Contains("\"登录酷狗\""))
{ Fail("kugou login UX wiring (accounts, tooltip, QR poll notice) is missing"); return; }
```

(`login` is the `LoginWindow.cs` source variable already loaded in `CheckKugouWiring`.)

- [ ] **Step 2: Add the bilingual keys to both Lang files**

zh-CN: `"酷狗短信登录仅支持中国大陆手机号（+86）"`, `"该手机号关联多个账号，请选择要登录的账号"`, `"登录酷狗"`, `"暂时无法查询酷狗扫码状态："`.
en: `"Kugou SMS sign-in supports mainland China (+86) numbers only"`, `"This phone number is linked to multiple accounts. Choose one to sign in."`, `"Sign in to Kugou"`, `"Could not check the Kugou QR status: "`.

- [ ] **Step 3: Run `cmd /c build.bat`**

Expected: `FAIL Engine.ParseKugouPhone is missing`.

- [ ] **Step 4: Implement the Engine helpers and flow changes**

Add `_kgSmsCode`, `_kgAccounts` next to the Kugou login fields, expose `KugouAccounts` in Snapshot. Implement `ParseKugouPhone`, `ParseKugouAccounts`, update `KugouSendSms` / `KugouLoginBySms` / `KugouLoginOutcome` / `PollKugouLogin` and add `KugouChooseAccount` as in Interfaces. Place them next to the existing `Kugou*` login methods.

- [ ] **Step 5: Add the LoginWindow account buttons**

In `BuildKugouSmsPanel`: add a 5th `Auto` row for `_kgAccountHost` (`StackPanel`, `Margin = new Thickness(0, 10, 0, 0)`). In `Update`: build the button signature from `state.KugouAccounts` (`UserId|Nickname|Grade` joined); when it changes, clear and add one `SmallButton(nickname + "  Lv " + grade + "  ·  UID " + userid, ...)` per choice with `Tag = "raw"` and click `_engine.KugouChooseAccount(choice.UserId)`.

- [ ] **Step 6: Fix the PlayerView tooltip and keep the profile tooltip switchable**

Replace the empty-account tooltip in `RefreshCore` with `I18n.Text(string.Equals(state.SearchSource, "kugou", StringComparison.Ordinal) ? "登录酷狗" : "登录网易云")`; keep the logged-in tooltip unchanged.

- [ ] **Step 7: Run `cmd /c build.bat`**

Expected: `OK: all checks passed`.

- [ ] **Step 8: Commit**

```bash
git add src/Engine.cs src/UiState.cs src/LoginWindow.cs src/PlayerView.cs src/Lang/zh-CN.json src/Lang/en.json tests/Verify.cs
git commit -m "feat: Kugou +86 SMS, multi-account picker, source-aware account tooltip and QR poll errors"
```

---

### Task 7: Risk verification engine core

**Files:**
- Modify: `src/Engine.cs` (fields next to Kugou login state; methods next to `KugouLoginOutcome`; `Snapshot`)
- Modify: `src/UiState.cs`
- Modify: `src/Lang/zh-CN.json`, `src/Lang/en.json`
- Test: `tests/Verify.cs` (`CheckKugouWiring`)

**Interfaces:**
- Produces:
  - `UiState`: `KugouRiskEventId`, `KugouRiskStage`, `KugouRiskNotice`, `KugouRiskType` (int), `KugouRiskTxAppId`.
  - Engine fields: `_kgRiskEventId`, `_kgRiskStage`, `_kgRiskNotice`, `_kgRiskType`, `_kgRiskTxAppId`, `_kgRiskRetry` (`Action`), `_kgRiskStillCurrent` (`Func<bool>`), `_kgRiskSerial` (int). `Snapshot` copies the five visible fields.
  - `Engine.KugouRiskEventId(Exception ex)` `internal static` -> `string`: for `KugouApiException api` with `api.Response != null`, return `api.Response.SsaCode` when non-empty, else `Util.Str(api.Response.Body, "ssaCode", "")` (empty when missing); any other exception -> `""`.
  - `bool HandleKugouRisk(Exception ex, Func<bool> stillCurrent, Action retry)` private: returns false when the event id is empty; otherwise under `_lock` bumps `_kgRiskSerial`, stores event id / stage `"preparing"` / notice `"酷狗要求安全验证，请完成验证后重试"` (`_notice` too), stores `retry`/`stillCurrent`, then `Post` -> `LoadKugouRiskInfo(serial, eventId)` and returns true.
  - `void LoadKugouRiskInfo(int serial, string eventId)` private: `Kugou.GetVerifyInfo(eventId)`; `data = Util.Obj(body["data"])`; `vType = (int)Util.Long(data, "v_type", 23L)`; `tx = Util.Str(data, "txappid", "")`; under `_lock` only when `serial == _kgRiskSerial && eventId == _kgRiskEventId`: store `_kgRiskType`/`_kgRiskTxAppId`; `vType == 32` -> stage `"need_code"`, notice `"请输入短信验证码"`; else stage `"need_captcha"`, notice `"请在浏览器完成验证，然后把显示的验证字符串粘贴到这里"` and (outside the lock, when `tx` non-empty) `OpenKugouRiskPage()`. Exception -> behind the same check: stage `"failed"`, notice `"无法获取酷狗验证信息：" + ex.Message`.
  - `public void KugouRiskSubmit(string code)`: no event id -> return; blank code -> stage `"failed"`, notice `"请输入验证码"` (type 32: `"请输入短信验证码"`) and return; else stage `"verifying"`, notice `"正在提交验证…"`, post worker `Kugou.SideDt(eventId, type, trimmed)`; on success clear the risk fields under `_lock` (same serial/event check) and run the retry only when `_kgRiskStillCurrent == null || stillCurrent()` (set `_notice = "酷狗验证成功，正在重试…"` before running); on failure stage `"failed"`, notice `"酷狗验证失败：" + ex.Message` (also assign `_notice` only while the serial is current).
  - `public void KugouRiskCancel()`: under `_lock` bump serial, clear all risk fields and the retry, clear `_notice` when it equals the risk message.
  - `public void OpenKugouRiskPage()`: read txappid under `_lock`; empty -> return; `Util.AtomicWrite(RiskPagePath, RiskPageHtml(tx))` then `Process.Start(new ProcessStartInfo(RiskPagePath) { UseShellExecute = true })` in try/catch.
  - `string RiskPagePath => Path.Combine(Root, "kg_verify.html");`
  - `Engine.RiskPageHtml(string txAppId)` `internal static` -> `string`: strip every char outside `[0-9A-Za-z_-]` from `txAppId`; emit a minimal HTML page that loads `https://turing.captcha.qcloud.com/TCaptcha.js`, opens `new TencentCaptcha(appid, cb).show()` on load, and on `res.ret === 0 && res.ticket && res.randstr` writes `'KGCodeTX|' + JSON.stringify({ticket: res.ticket, randstr: res.randstr, txappid: appid})` into a `<textarea id="out">`, selects it, and tries `document.execCommand('copy')`.

- [ ] **Step 1: Add failing assertions to `CheckKugouWiring`**

```csharp
MethodInfo riskId = engineType.GetMethod("KugouRiskEventId", BindingFlags.NonPublic | BindingFlags.Static);
if (riskId == null) { Fail("Engine.KugouRiskEventId is missing"); return; }
Type kgApiT = asm.GetType("Hd2Qd.HD2Music.KugouApiException", true);
Type kgRespT2 = asm.GetType("Hd2Qd.HD2Music.KugouResponse", true);
object resp1 = Activator.CreateInstance(kgRespT2);
kgRespT2.GetField("SsaCode").SetValue(resp1, "evt9");
object api1 = Activator.CreateInstance(kgApiT, new object[] { "x", (int?)20028, "", resp1 });
if ((string)riskId.Invoke(null, new object[] { api1 }) != "evt9") { Fail("KugouRiskEventId must read Response.SsaCode"); return; }
object resp2 = Activator.CreateInstance(kgRespT2);
kgRespT2.GetField("Body").SetValue(resp2, new Dictionary<string, object> { { "ssaCode", "E7" } });
object api2 = Activator.CreateInstance(kgApiT, new object[] { "x", (int?)20028, "", resp2 });
if ((string)riskId.Invoke(null, new object[] { api2 }) != "E7") { Fail("KugouRiskEventId must fall back to body ssaCode"); return; }
if ((string)riskId.Invoke(null, new object[] { new ApiException("x") }) != "") { Fail("KugouRiskEventId must ignore non-Kugou exceptions"); return; }
MethodInfo riskHtml = engineType.GetMethod("RiskPageHtml", BindingFlags.NonPublic | BindingFlags.Static);
if (riskHtml == null) { Fail("Engine.RiskPageHtml is missing"); return; }
string html = (string)riskHtml.Invoke(null, new object[] { "12345\"<x>'" });
if (!html.Contains("turing.captcha.qcloud.com/TCaptcha.js") || !html.Contains("KGCodeTX|") || !html.Contains("txappid")
    || !html.Contains("12345x") || html.Contains("<x>"))
{ Fail("RiskPageHtml must embed a sanitized txappid and the Tencent captcha loader"); return; }
foreach (string anchor in new[] { "HandleKugouRisk(", "KugouRiskSubmit(", "KugouRiskCancel(", "OpenKugouRiskPage(", "kg_verify.html", "KugouRiskStage = _kgRiskStage", "retry != null && (current == null || current())" })
{
    if (!engine.Contains(anchor)) { Fail("risk engine wiring missing anchor: " + anchor); return; }
}
```

- [ ] **Step 2: Add the bilingual keys to both Lang files**

zh-CN: `"酷狗要求安全验证，请完成验证后重试"`, `"正在获取酷狗验证信息…"`, `"请输入短信验证码"`, `"请输入验证码"`, `"请在浏览器完成验证，然后把显示的验证字符串粘贴到这里"`, `"正在提交验证…"`, `"酷狗验证成功，正在重试…"`, `"酷狗验证失败："`, `"无法获取酷狗验证信息："`.
en: `"Kugou requires security verification. Complete it and retry."`, `"Loading Kugou verification info…"`, `"Enter the SMS code"`, `"Enter the verification code"`, `"Complete the verification in the browser, then paste the code string shown here"`, `"Submitting verification…"`, `"Kugou verification passed. Retrying…"`, `"Kugou verification failed: "`, `"Could not load Kugou verification info: "`.

- [ ] **Step 3: Run `cmd /c build.bat`**

Expected: `FAIL Engine.KugouRiskEventId is missing`.

- [ ] **Step 4: Implement the UiState/UiState snapshot and Engine core**

Add the fields and methods as in Interfaces. Keep comments off except one line above `HandleKugouRisk` noting the verify chain (`GetVerifyInfo` -> `SideDt`, retry only while `stillCurrent`).

- [ ] **Step 5: Run `cmd /c build.bat`**

Expected: `OK: all checks passed`.

- [ ] **Step 6: Commit**

```bash
git add src/Engine.cs src/UiState.cs src/Lang/zh-CN.json src/Lang/en.json tests/Verify.cs
git commit -m "feat: add Kugou risk verification state machine to the engine"
```

---

### Task 8: Hook risk handling into operations and register the device

**Files:**
- Modify: `src/Engine.cs` (catch blocks of the hooked operations; `StartupLoad` -> device register)
- Test: `tests/Verify.cs` (`CheckKugouWiring`)

**Interfaces:**
- Consumes: `HandleKugouRisk(Exception, Func<bool>, Action)`, `KugouRiskEventId(Exception)` (Task 7).
- Produces: every hooked catch calls `HandleKugouRisk` first and returns without the generic error notice when it returns true:

| Operation | stillCurrent | retry |
|---|---|---|
| `Search` catch | `lock(_lock) _searchSerial == serial && _searchKeyword == keyword && _searchSource == source` | `() => Search(keyword)`; set `_searchState = "error"; _searchMore = "error"` when handled |
| `SearchMore` catch | `lock(_lock) _searchSerial == currentSerial && _searchKeyword == keyword && _searchSource == source` | `() => SearchMore(currentSerial.ToString(CultureInfo.InvariantCulture))`; set `_searchMore = "error"` when handled |
| `PreviewPlaylist` catch | `lock(_lock) _previewId == id` | `() => PreviewPlaylist(playlist)` |
| `LoadPlaylist` catch | `PlayEpochCurrent(epoch)` | `() => LoadPlaylist(playlist, play)`; keep `_state = "idle"` when handled |
| `LoadRecommendations` catch | `lock(_lock) _recommendSerial == serial` | `() => LoadRecommendations(more)`; set `_recommendState = "error"; _recommendMore = "error"` when handled |
| `StartKugouStation` catch | `PlayEpochCurrent(epoch)` | `() => StartKugouStation(kind)`; keep `_state = "idle"` when handled |
| `RefreshKugouAccount` | `lock(_lock) generation == _authGeneration` | `() => RefreshAccount()`; clear `_accountLoading` when handled |
| `StartPlayAt` catch | `PlayEpochCurrent(epoch)` | `() => StartPlayAt(index, position, keepResumeAttempts)`; keep `_state = "idle"` when handled |
| `BeginKugouQrLogin` catch | `lock(_lock) generation == _kgGeneration` | `() => BeginKugouQrLogin()`; `_kgQrNotice = "酷狗要求安全验证，请完成验证后重试"` when handled |
| `PollKugouLogin` catch | `lock(_lock) generation == _kgGeneration && key == _kgKey` | `() => PollKugouLogin()`; set `_kgQrNotice` when handled |
| `KugouSendSms` catch | `lock(_lock) generation == _kgAuthGeneration` | `() => KugouSendSms(phone)`; set `_kgLoginNotice` when handled |
| `KugouLoginBySms` catch | `lock(_lock) generation == _kgAuthGeneration` | `() => KugouLoginBySms(value)`; set `_kgLoginNotice` when handled |
| `KugouLoginByPassword` catch | `lock(_lock) generation == _kgAuthGeneration` | `() => KugouLoginByPassword(username, password)`; set `_kgLoginNotice` when handled |
| `KugouTokenLogin` catch | `lock(_lock) generation == _kgAuthGeneration` | `() => KugouTokenLogin(user, tok)`; set `_kgLoginNotice` when handled |

  Other changes: `KugouUserPlaylists` rethrows when `KugouRiskEventId(ex) != ""` (its catch becomes `catch (Exception ex) { if (!string.IsNullOrEmpty(KugouRiskEventId(ex))) throw; return null; }`); `StartupLoad` ends with `StartKugouDeviceRegister();`; new `void StartKugouDeviceRegister()` calls `Kugou.RegisterDev()` once when `!lockedOut` and `Kugou.Device.Slot(Kugou.Lite).Dfid` is empty, swallowing all exceptions. Mix prefetch (`UpdateMix`'s `Task.Run`) and `KugouTrackNames` callers never call `HandleKugouRisk`.

- [ ] **Step 1: Add failing assertions to `CheckKugouWiring`**

```csharp
int hookCalls = Regex.Matches(engine, "HandleKugouRisk\\(").Count;
if (hookCalls < 15) { Fail("expected HandleKugouRisk at the definition and 14 call sites, found " + hookCalls); return; }
if (!engine.Contains("() => StartPlayAt(index, position, keepResumeAttempts)") || !engine.Contains("() => Search(keyword)")
    || !engine.Contains("StartKugouDeviceRegister()") || !engine.Contains("Kugou.RegisterDev()")
    || !engine.Contains("KugouRiskEventId(ex)") )
{ Fail("risk hooks or startup device registration are missing"); return; }
```

- [ ] **Step 2: Run `cmd /c build.bat`**

Expected: `FAIL expected HandleKugouRisk at the definition and 14 call sites`.

- [ ] **Step 3: Implement the hooks and `StartKugouDeviceRegister`**

Apply the table above. For each catch, insert the `if (HandleKugouRisk(...)) { ...; return; }` branch before the existing error assignment so the generic notice/state is skipped only when handled. In `KugouLoginBySms` keep the 34175 multi-account branch after the risk branch.

- [ ] **Step 4: Run `cmd /c build.bat`**

Expected: `OK: all checks passed`.

- [ ] **Step 5: Commit**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "feat: offer Kugou risk verification from every online operation and register the device at start"
```

---

### Task 9: Risk verification window and player integration

**Files:**
- Create: `src/RiskWindow.cs`
- Modify: `src/HD2QD.HD2Music.csproj` (add `<Compile Include="RiskWindow.cs" />` after `RadioEpisode.cs`)
- Modify: `src/PlayerView.cs` (field `_risk`; `RefreshRiskWindow`; call from `RefreshCore` after `RefreshLyricSheet(state)`)
- Modify: `src/Lang/zh-CN.json`, `src/Lang/en.json`
- Test: `tests/Verify.cs` (new `CheckRiskWindowI18n`, called from `Main` right after `CheckLoginWindowI18n`)

**Interfaces:**
- Consumes: `UiState.KugouRiskEventId/Stage/Notice/Type` (Task 7), `Engine.KugouRiskSubmit/KugouRiskCancel/OpenKugouRiskPage` (Task 7).
- Produces: `public sealed class RiskWindow : Window` in `Hd2Qd.HD2Music` with `public RiskWindow(Engine engine)`. Private fields `_message` (`TextBlock`), `_input` (`TextBox`), `_submit`/`_openPage`/`_cancel` (`Button`), `_timer` (`DispatcherTimer`, 400 ms), `_appliedLang`, `_closing`. Private `void Update()` reads `_engine.Snapshot()`:
  - language change -> `I18n.Apply(this)` and record `_appliedLang`;
  - empty `KugouRiskEventId` -> `_closing = true; Close(); return;`;
  - `_message.Text = I18n.Text(string.IsNullOrEmpty(state.KugouRiskNotice) ? "正在获取酷狗验证信息…" : state.KugouRiskNotice);`
  - `needsInput = stage is "need_code" or "need_captcha" or "failed"` -> `_input`/`_submit` visibility; `_submit.IsEnabled = stage != "verifying"`; `_openPage.Visibility = state.KugouRiskType == 23 ? Visible : Collapsed`.
  - Window chrome matches LoginWindow: title `"安全验证"`, `WindowStartupLocation.CenterOwner`, `Background = Theme.Ground900`, `Foreground = Theme.Ink`, `FontFamily = Theme.Font("Ui")`, `Width = 400`, `SizeToContent = SizeToContent.Height`, `ResizeMode = ResizeMode.NoResize`; `_input` uses `Style = Theme.S("Input")`, `Height = 38`, `Tag = "验证码"`; buttons use `Style = Theme.S("Ghost")`, `Height = 32`, `MinHeight = 32`, `Padding = new Thickness(14, 0, 14, 0)`, `FontSize = 11`, `Margin = new Thickness(0, 0, 8, 0)`, contents `"提交验证"`, `"重新打开验证页"`, `"取消"`; clicks call `_engine.KugouRiskSubmit(_input.Text)`, `_engine.OpenKugouRiskPage()`, `_engine.KugouRiskCancel()`. The window's `Closed` handler stops the timer and calls `_engine.KugouRiskCancel()` so closing it with X drops the pending retry (a no-op when the engine already cleared the event).
- PlayerView: `RiskWindow _risk = null;`; `void RefreshRiskWindow(UiState state)`: non-empty event id -> open (if `_risk == null || !_risk.IsVisible`, new `RiskWindow(_engine) { Owner = Window.GetWindow(this) }`, hook `Closed` to null, `Show()`); empty -> `if (_risk != null) { _risk.Close(); _risk = null; }`. Call `RefreshRiskWindow(state);` right after `RefreshLyricSheet(state);` in `RefreshCore`.

- [ ] **Step 1: Add the bilingual keys**

zh-CN: `"安全验证"`, `"提交验证"`, `"重新打开验证页"`, `"取消"`.
en: `"Security verification"`, `"Submit verification"`, `"Reopen verification page"`, `"Cancel"`.

- [ ] **Step 2: Add the failing test**

Add the `CheckRiskWindowI18n(Assembly asm)` method described in Interfaces (uses `engineOf(asm)`, sets `_kgRiskEventId`/`_kgRiskStage`/`_kgRiskNotice`/`_kgRiskType` via reflection, builds `RiskWindow(engine)`, invokes `Update` in `en` mode, asserts `_message.Text` equals `Words.Get("en", "请输入短信验证码")`, input visible + openPage collapsed for `need_code`/32, then switches to `need_captcha`/23 and asserts `_openPage` visible; restores `I18n._mode` and closes the window in `finally`). Call it from `Main` directly after `CheckLoginWindowI18n(asm)` with the same try/catch wrapper naming `risk window i18n check threw`.

- [ ] **Step 3: Run `cmd /c build.bat`**

Expected: `FAIL risk window i18n: Update, I18n._mode or Words.Get is missing` (or `RiskWindow` is missing).

- [ ] **Step 4: Create `src/RiskWindow.cs`, register it in the csproj, and wire PlayerView**

Implement the window as in Interfaces. Use `UiComponents` only if an existing helper fits; plain `Button`/`TextBox` with `Theme.S(...)` styles is fine. In `PlayerView.cs` locate the existing `LoginWindow _login;` field to add `RiskWindow _risk;` next to it.

- [ ] **Step 5: Run `cmd /c build.bat`**

Expected: `OK: all checks passed`.

- [ ] **Step 6: Commit**

```bash
git add src/RiskWindow.cs src/HD2QD.HD2Music.csproj src/PlayerView.cs src/Lang/zh-CN.json src/Lang/en.json tests/Verify.cs
git commit -m "feat: add the Kugou risk verification window"
```

---

### Task 10: Final verification, docs commit, install

**Files:**
- Commit: `docs/superpowers/specs/2026-12-17-kugou-parity-gaps-design.md`, `docs/superpowers/plans/2026-12-17-kugou-parity-gaps.md`

- [ ] **Step 1: Run the full suite**

Run: `cmd /c build.bat`
Expected: `OK: all checks passed` (0 failed).

- [ ] **Step 2: Commit the spec and plan**

```bash
git add docs/superpowers/specs/2026-12-17-kugou-parity-gaps-design.md docs/superpowers/plans/2026-12-17-kugou-parity-gaps.md
git commit -m "docs: add Kugou parity gaps design and plan"
```

- [ ] **Step 3: Back up and install the DLL**

```bash
mkdir -p ~/.hd2-mod-cli/backup/2026-12-17
cp ~/.hd2-mod-cli/plugins/HD2QD.HD2Music.dll ~/.hd2-mod-cli/backup/2026-12-17/HD2QD.HD2Music.dll.bak-$(date +%Y%m%d-%H%M%S)
cp release/HD2QD.HD2Music.dll ~/.hd2-mod-cli/plugins/HD2QD.HD2Music.dll
sha256sum release/HD2QD.HD2Music.dll ~/.hd2-mod-cli/plugins/HD2QD.HD2Music.dll
```

Expected: both hashes equal.

- [ ] **Step 4: Report**

Report in the final message: the build result, the installed hash, that `docs/window.png` was not retaken because the changed surfaces are secondary windows (LoginWindow tabs and the new RiskWindow), and a short retest checklist (NetEase password login, Kugou token login, Kugou SMS `+86` + multi-account pick, recent-play cover/duration, history-continue cover backfill, romanization line for a Kugou KRC and a NetEase song, risk window SMS/captcha flows, QR poll error notice, account tooltip).

