# SMTC Display And Header Switch Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make the game mod show the external player's song while SMTC follow is on, and move the follow switch from the settings sheet into the title bar.

**Architecture:** `SmtcStateLines.Build` gains three display rows from the same `SmtcSnapshot`; no cover/queue rows are added and `source=smtc` still disables F7 commands. `PlayerView` drops its settings-sheet SMTC block and hosts a title-bar `SMTC` button wired to the existing `Engine.SetSmtcFollow`.

**Tech Stack:** C# net48/WPF, single DLL plugin, existing `tests/Verify.cs` reflection harness.

**Spec:** `docs/superpowers/specs/2026-12-11-smtc-display-and-header-switch-design.md`

## Global Constraints

- Every visible string is a key in both `src/Lang/zh-CN.json` and `src/Lang/en.json`.
- No new colours: Yellow is the only accent; use existing `Theme` tokens and the existing `Ghost` button style.
- Title bar buttons share the existing 34px height and baseline; the new button sits immediately right of the account and settings buttons.
- SMTC state must not publish `cover_*`, queue rows or any field that would enable F7 transport/seek.
- `cmd /c build.bat` must stay green; Verify must fail if either change regresses.

## Review Focus

- Song title/artist contain tabs or newlines: they must be single-line, cleaned state rows, not broken state parsing.
- Follow is on but no SMTC session exists: the three display rows must be empty/0, not stale from the plugin's previous song.
- The official helper holds `ncm_helper.lock`: the title-bar button must be disabled and must not call `SetSmtcFollow`.
- A user presses transport or clicks lyrics in F7 while following: `source=smtc` must still suppress commands.
- Language switch to English: the new button's tooltip and any visible label must be translated; the settings sheet has no leftover SMTC text.

---

### Task 1: Publish the external song's display fields

**Files:**
- Modify: `src/SmtcFollow.cs` (`SmtcStateLines.Build`)
- Test: `tests/Verify.cs` (`CheckSmtcFollow`)

**Interfaces:**
- Consumes: `SmtcSnapshot.Title/Artist/Duration` from `SmtcFollow.cs`.
- Produces: state rows `title=`, `artist=`, `duration=` alongside the existing SMTC rows.

- [ ] **Step 1: Write the failing test**

In `CheckSmtcFollow`, the snapshot created for `SmtcStateLines.Build` already sets `Title = "Song"`, `Artist = "Artist"`; add `snapshot.GetField("Duration").SetValue(snap, 235.5);`. Extend the `want` list with:

```csharp
"title=Song", "artist=Artist", "duration=235.500"
```

and add a second assertion after it:

```csharp
object idle = Activator.CreateInstance(snapshot);
var idleRows = (List<string>)lines.GetMethod("Build", BindingFlags.Public | BindingFlags.Static)
    .Invoke(null, new object[] { idle, 1700000000L });
string idleText = string.Join("\n", idleRows);
if (idleText.Contains("title=Song") || idleText.Contains("artist=Artist") || idleText.Contains("duration=235.500"))
{
    Fail("SMTC idle snapshot published stale display rows");
    return;
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `cmd /c build.bat`
Expected: FAIL — `SMTC state lines lack title=Song`.

- [ ] **Step 3: Implement the rows**

In `SmtcStateLines.Build`, immediately after `source=smtc`, add three rows formatted with `Util.Clean(snapshot.Title)`, `Util.Clean(snapshot.Artist)` and `snapshot.Duration.ToString("0.000", CultureInfo.InvariantCulture)`. Use the same `live ? value : empty` discipline as the other rows: a snapshot with `HasSession == false` publishes empty title/artist and `duration=0.000`. Do not add cover, queue or seek rows and do not change `state`, `list_id`, `lyric*` rows.

- [ ] **Step 4: Run test to verify it passes**

Run: `cmd /c build.bat`
Expected: PASS — `SMTC lyrics parse markers and build read-only state lines`.

- [ ] **Step 5: Commit**

```bash
git add src/SmtcFollow.cs tests/Verify.cs
git commit -m "feat: publish the external song's title, artist and duration in SMTC state"
```

---

### Task 2: Move the follow switch into the title bar

**Files:**
- Modify: `src/PlayerView.cs` (title bar `Build...`, settings sheet, `RefreshCore`)
- Test: `tests/Verify.cs` (new `CheckSmtcHeaderSwitch`)

**Interfaces:**
- Consumes: `Engine.SetSmtcFollow(bool)`, `Engine.SmtcFollowEnabled`, `Engine.IsLockedOut`, `UiState.SmtcFollow`.
- Produces: `PlayerView._smtcButton` (private `Button`), clickable, painted from the snapshot.

- [ ] **Step 1: Write the failing test**

Add `CheckSmtcHeaderSwitch(asm)` registered next to `CheckSmtcFollow`:

```csharp
Type player = asm.GetType("Hd2Qd.HD2Music.PlayerView", true);
FieldInfo button = player.GetField("_smtcButton", BindingFlags.Instance | BindingFlags.NonPublic);
if (button == null)
{
    Fail("PlayerView has no title-bar SMTC button");
    return;
}
string source = File.ReadAllText(Path.Combine(repoRoot, "src", "PlayerView.cs"));
if (source.Contains("body.Children.Add(SheetSection(\"SMTC\"))")
    || source.Contains("_smtcTick")
    || source.Contains("_smtcNotice"))
{
    Fail("the SMTC switch is still in the settings sheet");
    return;
}
object view = Activator.CreateInstance(player, engineOf(asm));
var control = (System.Windows.Controls.Button)button.GetValue(view);
if (control.Click == null)
{
    Fail("the title-bar SMTC button has no click handler");
}
```

Use the same `repoRoot` resolution as the existing UI source assertions in `Verify.cs`. Watch it fail before the edit.

- [ ] **Step 2: Run test to verify it fails**

Run: `cmd /c build.bat`
Expected: FAIL — `PlayerView has no title-bar SMTC button`.

- [ ] **Step 3: Implement the UI move**

`src/PlayerView.cs`:
- Replace the `_smtcTick` / `_smtcNotice` fields with `Button _smtcButton;`.
- Delete the `SheetSection("SMTC")`, the `CheckBox`, `SettingRow("外部播放器", …)` and `_smtcNotice` block from the settings sheet, and delete the `_smtcTick`/`_smtcNotice` sync block from `RefreshCore`.
- In the title-bar `right` StackPanel, after the gear button, add `_smtcButton`: `Style = Theme.S("Ghost")`, `BorderThickness = 0`, `Height/MinHeight = 34.0`, `Width = 52.0`, `Padding = 0`, `FontSize = 9.5`, `FontWeight = SemiBold`, `Content = "SMTC"`, `ToolTip = I18n.Text("跟随外部播放器（SMTC）")`. Its `Click` handler calls `_engine.SetSmtcFollow(!_engine.SmtcFollowEnabled)` then `Refresh()`.
- In `RefreshCore`, after `RefreshDock(state)`, set `_smtcButton.IsEnabled = !_engine.IsLockedOut` and `_smtcButton.Foreground = state.SmtcFollow ? Theme.Yellow : Theme.Muted`. `RefreshDock` keeps its existing `state.SmtcFollow` title/artist/source rendering; no new colour or layout token.

- [ ] **Step 4: Run test to verify it passes**

Run: `cmd /c build.bat`
Expected: PASS — `SMTC follow switch and its bilingual labels exist`, `PlayerView has a title-bar SMTC button and no settings-sheet block`.

- [ ] **Step 5: Commit**

```bash
git add src/PlayerView.cs tests/Verify.cs
git commit -m "feat: move the SMTC follow switch into the title bar"
```

---

### Task 3: Final verification

**Files:**
- Modify: `README.md` only if the current SMTC paragraph names the settings page (replace with "标题栏的 SMTC 按钮").

- [ ] **Step 1: Run the full build**

Run: `cmd /c build.bat`
Expected: `OK: all checks passed` and `Built: release\HD2QD.HD2Music.dll (system decoders)`.

- [ ] **Step 2: Install with backup if the user asks for local acceptance**

Do not install automatically. If asked, back up `~/.hd2-mod-cli/plugins/HD2QD.HD2Music.dll` to `~/.hd2-mod-cli/backup/<date>/` first, then copy the fresh DLL and compare SHA-256.

- [ ] **Step 3: Commit README change if any**

```bash
git add README.md
git commit -m "docs: point the SMTC note at the title-bar switch"
```
