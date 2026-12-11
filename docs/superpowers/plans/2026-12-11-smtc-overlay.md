# SMTC Follow Overlay Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** While SMTC follow is on, cover everything below the title bar with a translucent scrim and show a responsive now-playing card with the external player's cover, title, artist, album, window title, seekable progress and working transport controls.

**Architecture:** `SmtcSession` exposes playback controls (enable flags plus Try* commands) and a source window title; `Engine` forwards them. `PlayerView` adds a sibling overlay above the dock and below the settings sheet, driven entirely by `UiState`.

**Tech Stack:** C# net48/WPF, WinRT SMTC via Microsoft.Windows.SDK.Contracts, existing Theme/Ui.xaml styles and `tests/Verify.cs`.

**Spec:** approved chat design 2026-12-11 (responsive card, scrim banner, four rulings). Rendered previews: `_mock_smtc/r-1440.png`, `r-1200.png`, `r-1000.png` (throwaway, not shipped).

## Global Constraints

- Use only `Theme` tokens/styles; add one `Scrim` brush to `src/Ui.xaml` (`#E60C0E11`) because no existing token expresses the overlay.
- Hard edges, 1px `Grid` borders, no shadows except the existing Primary glow; Yellow only for action/selected; on yellow use `TapeInk`.
- Every new visible string is a key in both `src/Lang/zh-CN.json` and `src/Lang/en.json`.
- Overlay covers Grid row 1 and row 2, never row 0 (title bar); ZIndex between dock (5) and settings sheet (10).
- Controls act only on the external player through SMTC and are disabled when the session reports the capability false; no F7 command protocol changes.
- `cmd /c build.bat` must stay green; Verify must fail if overlay visibility, capability gating or seek gating regresses.

## Review Focus

- Session disappears mid-drag: slider must not write a seek to a null session; controls disable on the next snapshot.
- Duration 0 or unknown: slider disabled, right label `--:--`, no invented total.
- Source window title missing: fall back to the AUMID-derived process name, never blank.
- Player reports no next/previous/seek capability: buttons/slider greyed but layout unchanged.
- Language switch with overlay open: banner, labels and tooltips translate without reopening the tab.

---

### Task 1: SMTC capabilities, commands and source title

**Files:**
- Modify: `src/SmtcFollow.cs` (`SmtcSnapshot`, `SmtcSession`, new `SmtcSource`)
- Modify: `src/Engine.cs` (SMTC command methods, Snapshot mapping)
- Modify: `src/UiState.cs` (SmtcSource/SmtcCan*)
- Test: `tests/Verify.cs` (new `CheckSmtcControls`)

**Interfaces:**
- Consumes: existing `SmtcSession.Poll`, `Engine.SmtcFollowEnabled`.
- Produces:
  - `SmtcSnapshot`: `bool CanToggle, CanPrevious, CanNext, CanSeek; string Source;`
  - `SmtcSession`: `bool Toggle(); bool Previous(); bool Next(); bool Seek(double seconds);`
  - `SmtcSource.Describe(string appUserModelId)` → window title or process-name fallback.
  - `Engine`: `bool SmtcToggle()`, `bool SmtcPrevious()`, `bool SmtcNext()`, `bool SmtcSeek(double seconds)`.
  - `UiState`: `string SmtcSource; bool SmtcCanToggle, SmtcCanPrevious, SmtcCanNext, SmtcCanSeek; byte[] SmtcCoverBytes;`

- [ ] **Step 1: Write the failing test**

Add `CheckSmtcControls(asm)` registered after `CheckSmtcFollow`. It must:
```csharp
// capability mapping from playback.Controls
// build a fake session? use a seam: SmtcSession.ControlSource is Func<string,bool>
// assert Snapshot.CanToggle etc. reflect the session flags
// SmtcSource.Describe("Spotify.exe") returns the injected window title;
// Describe("unknown") falls back to "unknown"
// Engine.SmtcToggle/Seek exist and return false when follow is off
```
Add a `SmtcSession.ControlProbe` seam (or equivalent) so the test can drive capability booleans without WinRT; also a `SmtcSource.WindowTitleSource` seam.

- [ ] **Step 2: Run test to verify it fails**

Run: `cmd /c build.bat`
Expected: FAIL — missing `SmtcSession.Toggle`/`SmtcSource`.

- [ ] **Step 3: Implement**

- Read `session.GetPlaybackInfo().Controls` in `PollCore`; map `IsPlayPauseToggleEnabled`, `IsPreviousEnabled`, `IsNextEnabled`, `IsPlaybackPositionEnabled` into snapshot flags.
- `SmtcSource.Describe`: strip AUMID at `!`/`_`, match a process name case-insensitively, return its `MainWindowTitle` when non-empty; otherwise the cleaned token. Enumerate `Process.GetProcesses()` behind a seam for tests.
- Command methods: lock a session gate, call `TryTogglePlayAsync`/`TrySkipPreviousAsync`/`TrySkipNextAsync`/`TryChangePlaybackPositionAsync`, wait at most 500 ms, return bool; never throw.
- Engine methods call the session only while following and return false otherwise; Snapshot copies source/flags/cover bytes.

- [ ] **Step 4: Run test to verify it passes**

Run: `cmd /c build.bat` → PASS `SMTC capabilities, source title and commands are wired`.

- [ ] **Step 5: Commit**

```bash
git add src/SmtcFollow.cs src/Engine.cs src/UiState.cs tests/Verify.cs
git commit -m "feat: expose SMTC capabilities, source title and transport commands"
```

---

### Task 2: Responsive overlay and card

**Files:**
- Modify: `src/Ui.xaml` (add `Scrim` brush)
- Modify: `src/PlayerView.cs` (overlay build, layout, refresh)
- Modify: `src/Lang/zh-CN.json`, `src/Lang/en.json`
- Test: `tests/Verify.cs` (new `CheckSmtcOverlay`)

**Interfaces:**
- Consumes: Task 1's `UiState.Smtc*` fields and `Engine.SmtcToggle/Previous/Next/Seek`.
- Produces: `PlayerView._smtcOverlay` (Grid), `_smtcCard`, `_smtcBanner`, `_smtcCover`, `_smtcProgress`, `_smtcPrev/_smtcPlay/_smtcNext`.

- [ ] **Step 1: Write the failing test**

`CheckSmtcOverlay` must:
- assert `_smtcOverlay` exists, `Grid.GetRow == 1`, `Grid.GetRowSpan == 2`, `ZIndex` between 5 and 10;
- assert `Scrim` exists in `src/Ui.xaml` and the overlay uses `Theme.B("Scrim")`;
- instantiate `PlayerView`, set `LayoutSmtcOverlay` at 1440×900 and 1000×700 via reflection, assert card width grows with the window and stays within bounds;
- assert transport buttons exist and their `IsEnabled` follows `UiState.SmtcCan*`; slider `IsEnabled` follows `SmtcCanSeek` and `SmtcDuration > 0`;
- assert the new Lang keys exist in both files.

- [ ] **Step 2: Run test to verify it fails**

Run: `cmd /c build.bat`
Expected: FAIL — `_smtcOverlay` missing.

- [ ] **Step 3: Implement the overlay**

- Add `Scrim` brush to `Ui.xaml`.
- Build overlay after `_dock`, before `_overlay`: `Grid` row 1 span 2, ZIndex 8, Background `Theme.B("Scrim")`, `Visibility.Collapsed`.
- Banner: 6×6 Yellow square + `Mono 13 SemiBold` `SMTC 模式 · 跟随外部播放器`; hint 12 `Muted` `播放控制作用于外部播放器；游戏内显示歌曲、歌词与封面`.
- Card: `Ground700`, 1px `Grid`, padding 16, centered; header `SectionLabel("外部播放器")` + right `● 跟随中` (Yellow Mono 11); info grid cover 120–200 square + title 20–28 Bold, artist 14/15 Ink, album 13 Muted, source row label 12 SemiBold Muted + value 12 Mono; divider; `Range` slider; times 11 Mono; three 34px buttons with `Icon.Previous/Play|Pause/Next`, middle Primary.
- `LayoutSmtcOverlay()` computes: cardW = `clamp(520, w*0.62, min(760, w-96))`; cover = `clamp(120, min(cardW*0.30, h*0.26), 200)`; title = `clamp(20, cardW/26, 28)`; top margin `max(96, h*0.15)`; bottom `max(20, h*0.04)`; banner top `max(34, h*0.06)`. Call from `SizeChanged` and when overlay becomes visible.
- `RefreshCore`: overlay visibility = `state.SmtcFollow`; fill banner/song fields; decode `SmtcCoverBytes` only when the reference changes; update slider only while not dragging; `PreviewMouseDown/Up` set `_smtcDragging` and call `Engine.SmtcSeek`; play icon switches Pause/Play from `state.State`; button/slider `IsEnabled` from `SmtcCan*` and duration.
- Add both Lang files with the four new keys plus `跟随中`, `来源`.

- [ ] **Step 4: Run test to verify it passes**

Run: `cmd /c build.bat` → PASS `SMTC overlay covers the page, scales with the window and gates controls`.

- [ ] **Step 5: Commit**

```bash
git add src/Ui.xaml src/PlayerView.cs src/Lang tests/Verify.cs
git commit -m "feat: add the responsive SMTC now-playing overlay"
```

---

### Task 3: Final verification and docs

- [ ] **Step 1:** `cmd /c build.bat` → `OK: all checks passed` and `Built: release\HD2QD.HD2Music.dll (system decoders)`.
- [ ] **Step 2:** Update README SMTC paragraph: overlay, window-title source, transport/seek controls with capability gating.
- [ ] **Step 3:** Commit docs; report build and files.
