# SMTC Read-Only Follow Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add an opt-in plugin mode that reads the Windows SMTC session of an external player and publishes `source=smtc` state so F7/HUD show its lyrics read-only, matching upstream 1.4.0's behaviour without launching the upstream exe.

**Architecture:** `src/SmtcFollow.cs` holds pure parsing/line-building logic plus a thin WinRT session reader. `Engine` gains a persisted `SmtcFollow` switch; while on (and while the plugin holds `ncm_helper.lock`) `Publish()` writes SMTC lines and browser/spectrum publishing is skipped. Any playback start exits follow.

**Tech Stack:** C# net48, WPF, NuGet `Microsoft.Windows.SDK.Contracts 10.0.22621.3233` (resolves WinRT contracts from `%SystemRoot%\System32\WinMetadata`), existing `tests/Verify.cs` reflection harness.

**Spec:** `docs/superpowers/specs/2026-12-10-smtc-readonly-follow-design.md`

## Global Constraints

- net48 single DLL loaded by the manager as bytes; no extra runtime DLLs may be required beside it.
- Only `Microsoft.Windows.SDK.Contracts` may be added; `Verify.CheckReferences` whitelist must list exactly `Windows.Foundation.UniversalApiContract`, `Windows.Foundation.FoundationContract`, `System.Runtime.WindowsRuntime`.
- Every new visible string is a key in both `src/Lang/zh-CN.json` and `src/Lang/en.json` (same key, both files).
- Follow mode never writes `title=`, `artist=`, `duration=` or cover fields; it writes only the SMTC line set in the spec.
- Follow mode is refused while `_lockedOut` (official helper owns the lock and the state file).
- `cmd /c build.bat` must stay green (Full + Lite + Verify).
- Engine-owned state only; the view reads `UiState` snapshots.

## Review Focus

- An external player writes no `Lyrics:` marker: expect idle lyrics, no crash, F7 shows the song with empty lyric.
- External player pauses or closes mid-song: expect `state=paused` then `state=idle`, lyrics cleared, `time=` kept fresh.
- User presses play in the plugin while following: expect follow off and the clicked track plays (not a silent no-op).
- Official helper is running (lock held): expect the switch to be refused with a visible notice, never a state-file fight.
- Windows 10 pre-1809 / SMTC unavailable: expect the switch to report unsupported and playback to be unaffected.

---

### Task 1: Pure SMTC lyric parsing and state lines

**Files:**
- Create: `src/SmtcFollow.cs`
- Modify: `src/HD2QD.HD2Music.csproj` (add `<Compile Include="SmtcFollow.cs" />` beside `SpatialAudio.cs`)
- Test: `tests/Verify.cs` (new `CheckSmtcFollow`, registered after `Check140HandshakePayload`)

**Interfaces:**
- Consumes: nothing.
- Produces:
  - `internal sealed class SmtcConfig { public string Field; public string Source; public static SmtcConfig Parse(string text); }`
  - `internal sealed class SmtcLyricText { public string Lyric; public string Next; public double NextOffsetSeconds; }`
  - `internal static class SmtcLyrics { public static SmtcLyricText FromProperties(string title, string artist, string subtitle, string field); }`
  - `internal sealed class SmtcSnapshot { public bool HasSession; public string Title; public string Artist; public string State; public string ListId; public double Position; public double Duration; public int LyricIndex; public string Lyric; public string NextLyric; public string PreviousLyric; public double PreviousAt; public double NextAt; public bool HasPrevious; public bool HasNext; public string Error; }`
  - `internal static class SmtcStateLines { public static System.Collections.Generic.List<string> Build(SmtcSnapshot snapshot, long time); }`

- [ ] **Step 1: Write the failing test**

Add to `tests/Verify.cs` (register `CheckSmtcFollow(asm);` in `Main` right after `Check140HandshakePayload(asm);`):

```csharp
static void CheckSmtcFollow(Assembly asm)
{
    Type lyrics = asm.GetType("Hd2Qd.HD2Music.SmtcLyrics", true);
    MethodInfo from = lyrics.GetMethod("FromProperties", BindingFlags.Public | BindingFlags.Static);
    if (from == null) { Fail("SmtcLyrics.FromProperties is missing"); return; }
    Func<string, string, string, string, object> parse = (t, a, s, f) =>
        from.Invoke(null, new object[] { t, a, s, f });
    Func<object, string> lyric = o => (string)o.GetType().GetField("Lyric").GetValue(o);
    Func<object, string> next = o => (string)o.GetType().GetField("Next").GetValue(o);
    Func<object, double> nextAt = o => (double)o.GetType().GetField("NextOffsetSeconds").GetValue(o);

    object auto = parse("Song", "Artist", "Lyrics: 第一句", "auto");
    if (!Same(lyric(auto), "第一句") || !Same(next(auto), "") || nextAt(auto) != 0) { Fail("SMTC auto field did not read the subtitle marker"); return; }

    object artistField = parse("Song", "Lyrics: 第二句", "", "auto");
    if (!Same(lyric(artistField), "第二句")) { Fail("SMTC auto did not fall back to the artist field"); return; }

    object forced = parse("整首歌词", "Artist", "", "title");
    if (!Same(lyric(forced), "整首歌词")) { Fail("SMTC field=title did not use the whole title"); return; }

    object timed = parse("Song", "Lyrics: 当前句 · Next Lyrics +1.5s: 下一句", "", "auto");
    if (!Same(lyric(timed), "当前句") || !Same(next(timed), "下一句") || Math.Abs(nextAt(timed) - 1.5) > 0.001) { Fail("SMTC Next Lyrics offset was not parsed"); return; }

    object chinese = parse("歌", "下一句歌词：下一句中文", "", "auto");
    if (!Same(next(chinese), "下一句中文")) { Fail("SMTC 下一句歌词 marker was not parsed"); return; }

    object plain = parse("Song", "Artist", "plain text", "auto");
    if (!Same(lyric(plain), "") || !Same(next(plain), "")) { Fail("SMTC auto invented lyrics without a marker"); return; }

    Type lines = asm.GetType("Hd2Qd.HD2Music.SmtcStateLines", true);
    Type snapshot = asm.GetType("Hd2Qd.HD2Music.SmtcSnapshot", true);
    object snap = Activator.CreateInstance(snapshot);
    snapshot.GetField("HasSession").SetValue(snap, true);
    snapshot.GetField("Title").SetValue(snap, "Song");
    snapshot.GetField("Artist").SetValue(snap, "Artist");
    snapshot.GetField("State").SetValue(snap, "playing");
    snapshot.GetField("ListId").SetValue(snap, "smtc-3");
    snapshot.GetField("Position").SetValue(snap, 42.25);
    snapshot.GetField("LyricIndex").SetValue(snap, 4);
    snapshot.GetField("Lyric").SetValue(snap, "当前句");
    snapshot.GetField("NextLyric").SetValue(snap, "下一句");
    snapshot.GetField("HasNext").SetValue(snap, true);
    snapshot.GetField("NextAt").SetValue(snap, 45.0);
    var rows = (System.Collections.Generic.List<string>)lines.GetMethod("Build", BindingFlags.Public | BindingFlags.Static)
        .Invoke(null, new object[] { snap, 1700000000L });
    string text = string.Join("\n", rows);
    foreach (string want in new[] { "time=1700000000", "source=smtc", "state=playing", "lyrics_on=1", "world_timing=1", "list_id=smtc-3", "lyric=当前句", "next_lyric=下一句", "world_timed=next\t5\t45.000\t下一句\t" })
    {
        if (!text.Contains(want)) { Fail("SMTC state lines lack " + want); return; }
    }
    foreach (string banned in new[] { "title=", "artist=", "duration=", "cover" })
    {
        if (text.Contains(banned)) { Fail("SMTC state lines must not write " + banned); return; }
    }
    Pass("SMTC lyrics parse markers and build read-only state lines");
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `cmd /c build.bat`
Expected: FAIL — `SmtcLyrics` is missing.

- [ ] **Step 3: Implement the pure types in `src/SmtcFollow.cs`**

```csharp
namespace Hd2Qd.HD2Music;

internal sealed class SmtcConfig
{
    public string Field = "auto";
    public string Source = "";
    public static SmtcConfig Parse(string text) { /* key=value lines; field in auto|title|artist|subtitle else auto */ }
}

internal sealed class SmtcLyricText
{
    public string Lyric = "";
    public string Next = "";
    public double NextOffsetSeconds;
}

internal static class SmtcLyrics
{
    public static SmtcLyricText FromProperties(string title, string artist, string subtitle, string field) { /* below */ }
}

internal sealed class SmtcSnapshot { /* fields from Interfaces, all initialized */ }

internal static class SmtcStateLines
{
    public static System.Collections.Generic.List<string> Build(SmtcSnapshot snapshot, long time) { /* below */ }
}
```

Marker regexes (verbatim from the upstream exe's UTF-16 constants):

```csharp
const string CurrentPattern = @"(^|[·|])[ \t]*(Lyrics?|歌词)([ \t]+[0-9]+(/[0-9]+)?)?[ \t]*[:：]";
const string NextPattern = @"(^|[\r\n·|])[ \t]*(Next[ \t]+Lyrics?|下一句歌词|下一句)([ \t]+\+([0-9]{1,2}(\.[0-9]{1,3})?)s)?[ \t]*[:：]";
```

`FromProperties`: when `field` is `title`/`artist`/`subtitle`, use that whole field as `Lyric` (trimmed, single line). When `auto`, test title, then artist, then subtitle with `CurrentPattern`; the lyric is the text after the match, cut at the first `NextPattern` match or line break; `Next` comes from `NextPattern` in the same field, offset from group 4 (`0` when absent). No marker → empty lyric and next. Collapse whitespace runs to one space.

`Build`: emit exactly

```csharp
"time=" + time
"source=smtc"
"state=" + (snapshot.HasSession ? snapshot.State : "idle")
"index=0"
"list_id=" + (snapshot.HasSession ? snapshot.ListId : "smtc-0")
"seek_serial=0"
"lyrics_on=1"
"pos=" + snapshot.Position.ToString("0.000", CultureInfo.InvariantCulture)
"lyric_index=" + snapshot.LyricIndex
"lyric=" + Util.Clean(snapshot.Lyric)
"lyric_translation="
"next_lyric=" + Util.Clean(snapshot.NextLyric)
"next_lyric_translation="
"world_timing=1"
```

plus, only when `HasPrevious`: `"world_timed=previous\t" + (LyricIndex - 1) + "\t" + PreviousAt.ToString("0.000") + "\t" + Util.Clean(PreviousLyric) + "\t"`, and when `HasNext`: `"world_timed=next\t" + (LyricIndex + 1) + "\t" + NextAt.ToString("0.000") + "\t" + Util.Clean(NextLyric) + "\t"`.

- [ ] **Step 4: Run test to verify it passes**

Run: `cmd /c build.bat`
Expected: PASS — `SMTC lyrics parse markers and build read-only state lines`.

- [ ] **Step 5: Commit**

```bash
git add src/SmtcFollow.cs src/HD2QD.HD2Music.csproj tests/Verify.cs
git commit -m "feat: parse SMTC lyrics and build read-only state lines"
```

---

### Task 2: WinRT session reader

**Files:**
- Modify: `src/SmtcFollow.cs` (add `SmtcSession`)
- Modify: `src/HD2QD.HD2Music.csproj` (add `<PackageReference Include="Microsoft.Windows.SDK.Contracts" Version="10.0.22621.3233" />`)
- Modify: `tests/Verify.cs:441-448` (whitelist)

**Interfaces:**
- Consumes: `SmtcConfig`, `SmtcLyrics`, `SmtcSnapshot` from Task 1.
- Produces: `internal sealed class SmtcSession { public SmtcSession(); public SmtcSnapshot Poll(string iniPath); public void Dispose(); }`

- [ ] **Step 1: Extend the reference whitelist (test)**

In `CheckReferences`, add to the `framework` set:

```csharp
"System.Runtime.WindowsRuntime", "Windows.Foundation.UniversalApiContract", "Windows.Foundation.FoundationContract",
```

Run: `cmd /c build.bat`
Expected: FAIL — the plugin still does not reference them (check is permissive), so this step is green only after Step 2; proceed.

- [ ] **Step 2: Implement `SmtcSession`**

```csharp
internal sealed class SmtcSession
{
    GlobalSystemMediaTransportControlsSessionManager _manager;
    DateTime _nextManagerTry;
    int _listSerial;
    string _lastTitle = "";
    int _lyricIndex = -1;
    string _lastLyric = "";
    double _previousStart = -1;
    double _currentStart;
    bool _hasSession;
    string _error = "";

    public SmtcSnapshot Poll(string iniPath) { /* below */ }
    public void Dispose() { _manager = null; }
}
```

Rules the body must implement:
- Lazily `GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().GetAwaiter().GetResult()`; on any exception set `Error` to the exception type name and retry no sooner than 10 s later.
- Pick the current session, or with `source=` set the first session whose `SourceAppUserModelId` contains that substring.
- Read properties with `TryGetMediaPropertiesAsync`, playback with `GetPlaybackInfo().PlaybackStatus` mapped `Playing→playing`, `Paused→paused`, everything else `idle`, timeline with `GetTimelineProperties()`.
- Position = `timeline.Position.TotalSeconds + (now - timeline.LastUpdatedTime.UtcDateTime)` when playing, clamped to `EndTime`; else `Position`.
- `ListId = "smtc-" + _listSerial`, increment when `Title + "|" + Artist` changes (start at 0).
- Lyrics from `SmtcLyrics.FromProperties(properties.Title, properties.Artist, properties.Subtitle, config.Field)`; when the lyric text changes, `_lyricIndex++` (start 0) and shift `_previousStart/_currentStart`; empty lyric → `LyricIndex = -1`.
- `HasPrevious` when `_lyricIndex > 0 && _previousStart >= 0`; `HasNext` when the parsed `Next` is non-empty and `NextOffsetSeconds > 0`, with `NextAt = _currentStart + NextOffsetSeconds`.
- No session → `HasSession = false`, `State = "idle"`, `LyricIndex = -1`, empty lyric.
- Every field write guarded so `Poll` never throws.

- [ ] **Step 3: Build**

Run: `cmd /c build.bat`
Expected: PASS — `references only .NET Framework assemblies` now reports the WinRT contracts accepted, and the rest stays green.

- [ ] **Step 4: Commit**

```bash
git add src/SmtcFollow.cs src/HD2QD.HD2Music.csproj tests/Verify.cs
git commit -m "feat: read the Windows SMTC session for the follow mode"
```

---

### Task 3: Engine follow mode

**Files:**
- Modify: `src/Engine.cs` (fields near line 189; `LoopRun` 3336; `Publish` 6835; `PublishBrowser` 2679; `PublishSpectrum` 7589; `StartPlayAt` 5620)
- Modify: `src/UiState.cs` (add three fields after `Source`)
- Test: `tests/Verify.cs` (extend `CheckSmtcFollow`)

**Interfaces:**
- Consumes: `SmtcSession`, `SmtcStateLines`, `SmtcSnapshot` from Tasks 1-2.
- Produces:
  - `public bool SmtcFollowEnabled { get; }`
  - `public bool SetSmtcFollow(bool enabled)` — false when refused
  - `UiState.SmtcFollow` (bool), `UiState.SmtcTitle` (string), `UiState.SmtcArtist` (string), `UiState.SmtcNotice` (string)

- [ ] **Step 1: Write the failing test**

Extend `CheckSmtcFollow` after the line-building assertions:

```csharp
Type engineType = asm.GetType("Hd2Qd.HD2Music.Engine", true);
object engine = Activator.CreateInstance(engineType, Path.Combine(Path.GetTempPath(), "ffmpeg.exe"));
PropertyInfo enabledProp = engineType.GetProperty("SmtcFollowEnabled");
MethodInfo setFollow = engineType.GetMethod("SetSmtcFollow");
if (enabledProp == null || setFollow == null) { Fail("Engine.SetSmtcFollow/SmtcFollowEnabled is missing"); return; }
if ((bool)enabledProp.GetValue(engine)) { Fail("SMTC follow must default to off"); return; }
object accepted = setFollow.Invoke(engine, new object[] { true });
if (!(bool)accepted || !(bool)enabledProp.GetValue(engine)) { Fail("Engine.SetSmtcFollow(true) was refused"); return; }
UiState fields must be present:
Type stateType = asm.GetType("Hd2Qd.HD2Music.UiState", true);
foreach (string name in new[] { "SmtcFollow", "SmtcTitle", "SmtcArtist", "SmtcNotice" })
{
    if (stateType.GetField(name) == null) { Fail("UiState." + name + " is missing"); return; }
}
Pass("Engine exposes an opt-in SMTC follow switch that defaults off");
```

Also add, in the same test, a source assertion for the publish guard:

```csharp
string engineSource = File.ReadAllText(Path.Combine(repoRoot, "src", "Engine.cs"));
if (!engineSource.Contains("SmtcStateLines.Build"))
{
    Fail("Engine.Publish does not write SMTC lines while following");
    return;
}
```

(`repoRoot` resolution copies the loop used by the `UiComponents.cs` check at `tests/Verify.cs:9014-9021`.)

- [ ] **Step 2: Run test to verify it fails**

Run: `cmd /c build.bat`
Expected: FAIL — `Engine.SetSmtcFollow/SmtcFollowEnabled is missing`.

- [ ] **Step 3: Implement the switch and publish branch**

```csharp
bool _smtcFollow;
readonly SmtcSession _smtc = new SmtcSession();
SmtcSnapshot _smtcSnapshot;

public bool SmtcFollowEnabled { get { lock (_lock) { return _smtcFollow; } } }

public bool SetSmtcFollow(bool enabled)
{
    if (_lockedOut)
    {
        lock (_lock) { _notice = "在线助手已在运行，SMTC 由助手接管"; }
        return false;
    }
    if (enabled == SmtcFollowEnabled) return true;
    if (enabled)
    {
        StopPlayback();
        lock (_lock) { _smtcFollow = true; _notice = "跟随外部播放器（只读）"; }
        WriteSetting("ncm_plugin_smtc.txt", "1");
        foreach (string name in new[] { "ncm_spectrum.txt", "ncm_browser.txt" })
        {
            try { File.Delete(Path.Combine(Root, name)); } catch { }
        }
    }
    else
    {
        lock (_lock) { _smtcFollow = false; _notice = ""; }
        WriteSetting("ncm_plugin_smtc.txt", "0");
        _smtcSnapshot = null;
    }
    return true;
}
```

Load it beside the other settings (line ~3722): `_smtcFollow = ReadSetting("ncm_plugin_smtc.txt", "0") == "1";` (only when not `_lockedOut`).

`LoopRun` (after `Step()`, before `Publish()`):

```csharp
if (SmtcFollowEnabled)
{
    try { _smtcSnapshot = _smtc.Poll(Path.Combine(Root, "smtc-lyrics.ini")); }
    catch { _smtcSnapshot = null; }
}
```

`Publish()` — first statement after the `_lockedOut` guard:

```csharp
if (SmtcFollowEnabled)
{
    SmtcSnapshot snapshot = _smtcSnapshot ?? new SmtcSnapshot();
    Util.AtomicWrite(Path.Combine(Root, "ncm_state.txt"),
        string.Join("\n", SmtcStateLines.Build(snapshot, Epoch())) + "\n");
    return;
}
```

`PublishBrowser()` and `PublishSpectrum()` — first line: `if (SmtcFollowEnabled) return;`.

`StartPlayAt` — first statement: `if (SmtcFollowEnabled) SetSmtcFollow(false);` (before the `_lockedOut` early return).

`Snapshot()` (line ~3856) sets `SmtcFollow = _smtcFollow;` and, when following, `SmtcTitle`/`SmtcArtist` from `_smtcSnapshot`, `SmtcNotice` = snapshot `Error` or `"未检测到正在播放的外部播放器"` when no session.

- [ ] **Step 4: Run test to verify it passes**

Run: `cmd /c build.bat`
Expected: PASS — `Engine exposes an opt-in SMTC follow switch that defaults off`.

- [ ] **Step 5: Commit**

```bash
git add src/Engine.cs src/UiState.cs tests/Verify.cs
git commit -m "feat: publish SMTC state while following an external player"
```

---

### Task 4: Settings switch, dock label, bilingual keys

**Files:**
- Modify: `src/PlayerView.cs` (settings sheet after `SettingRow("顺播", _automixTick)` at 2466; `RefreshDock` at 2971)
- Modify: `src/Lang/zh-CN.json`, `src/Lang/en.json`
- Test: `tests/Verify.cs` (extend `CheckSmtcFollow`)

**Interfaces:**
- Consumes: `Engine.SetSmtcFollow`, `UiState.SmtcFollow/SmtcTitle/SmtcArtist/SmtcNotice`.
- Produces: nothing new.

- [ ] **Step 1: Write the failing test**

```csharp
string playerSource = File.ReadAllText(Path.Combine(repoRoot, "src", "PlayerView.cs"));
if (!playerSource.Contains("SetSmtcFollow"))
{
    Fail("PlayerView has no SMTC follow switch");
    return;
}
foreach (string key in new[] { "跟随外部播放器（SMTC）", "SMTC 跟随中", "未检测到正在播放的外部播放器", "在线助手已在运行，SMTC 由助手接管", "系统不支持 SMTC", "跟随外部播放器（只读）" })
{
    if ((string)get.Invoke(null, new object[] { "zh-CN", key }) == null
        || (string)get.Invoke(null, new object[] { "en", key }) == null)
    {
        Fail("Lang files lack " + key);
        return;
    }
}
Pass("SMTC follow switch and its bilingual labels exist");
```

(`get` is `Words.Get`, resolved as in `CheckI18n`.)

- [ ] **Step 2: Run test to verify it fails**

Run: `cmd /c build.bat`
Expected: FAIL — `PlayerView has no SMTC follow switch`.

- [ ] **Step 3: Add the UI**

Settings sheet, after the 顺播 row:

```csharp
body.Children.Add(SheetSection("SMTC"));
_smtcTick = new CheckBox { Content = "跟随外部播放器（SMTC）", Style = Theme.S("Tick"), Foreground = Theme.Ink, IsChecked = initial.SmtcFollow };
_smtcTick.Checked += delegate { if (!_engine.SetSmtcFollow(true)) { _smtcTick.IsChecked = false; } Refresh(); };
_smtcTick.Unchecked += delegate { _engine.SetSmtcFollow(false); Refresh(); };
body.Children.Add(SettingRow("外部播放器", _smtcTick));
_smtcNotice = new TextBlock { FontSize = 10.0, Foreground = Theme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(92.0, 0.0, 0.0, 6.0) };
body.Children.Add(_smtcNotice);
```

`Refresh` sets `_smtcNotice.Text = I18n.Text(state.SmtcNotice)` when following, else empty, and `_smtcTick.IsEnabled = !_engine.IsLockedOut`.

`RefreshDock`:

```csharp
if (state.SmtcFollow)
{
    _dockTitle.Text = string.IsNullOrEmpty(state.SmtcTitle) ? I18n.Text("未检测到正在播放的外部播放器") : state.SmtcTitle;
    _dockArtist.Text = state.SmtcArtist ?? "";
    _dockSource.Text = I18n.Text("SMTC 跟随中");
}
```

before the existing assignments (which then run only in the else branch).

Language files — add to both with the same keys: `跟随外部播放器（SMTC）`, `外部播放器`, `SMTC 跟随中`, `未检测到正在播放的外部播放器`, `在线助手已在运行，SMTC 由助手接管`, `系统不支持 SMTC`, `跟随外部播放器（只读）`.

- [ ] **Step 4: Run test to verify it passes**

Run: `cmd /c build.bat`
Expected: PASS — `SMTC follow switch and its bilingual labels exist`.

- [ ] **Step 5: Commit**

```bash
git add src/PlayerView.cs src/Lang/zh-CN.json src/Lang/en.json tests/Verify.cs
git commit -m "feat: expose the SMTC follow switch and dock label"
```

---

### Task 5: Full verification and docs

**Files:**
- Modify: `README.md` (a short paragraph under the playback section)
- Modify: `docs/superpowers/specs/2026-12-10-smtc-readonly-follow-design.md` only if an implementation detail diverged (record it)

- [ ] **Step 1: Run the full build**

Run: `cmd /c build.bat`
Expected: `OK: all checks passed` and `Built: release\HD2QD.HD2Music.dll (system decoders)`.

- [ ] **Step 2: Add the README note**

One paragraph: SMTC follow is opt-in, read-only, needs an external player that writes a `Lyrics:` marker, and the game-side offset lives in F7 设置 → 歌词同步.

- [ ] **Step 3: Commit**

```bash
git add README.md
git commit -m "docs: describe the read-only SMTC follow mode"
```

---

## Self-review notes

- Spec coverage: opt-in switch (Task 3/4), SMTC read (Task 2), state lines (Task 1), browser/spectrum stop (Task 3), auto-exit on playback (Task 3), locked-out refusal (Task 3/4), unsupported-OS message (Task 2 `Error` + Task 4 label), bilingual keys (Task 4), Verify coverage (Tasks 1-4).
- Deliberate improvement over upstream: `state=paused` is published (upstream only writes playing/idle); the mod maps paused already.
- No `title=`/`artist=`/cover writes: asserted in Task 1.
