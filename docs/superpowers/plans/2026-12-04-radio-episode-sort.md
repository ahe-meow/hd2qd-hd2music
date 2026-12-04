# Radio Episode Full Load and Sorting Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Load every episode of the selected radio channel and let the user sort the list by publish time or title, ascending or descending, from one Engine-owned state source.

**Architecture:** Engine fetches all pages on its worker thread, stores each program's publish time on `Track`, and publishes the sorted list through `UiState`. PlayerView renders that snapshot and sends only sort intent; game/F7 reads the same ordered list.

**Tech Stack:** C# / WPF on .NET Framework 4.8, existing `Verify.exe` source assertions, scratch `.analysis/radio/RadioProbe.exe` behavioural probe.

**Spec:** `docs/superpowers/specs/2026-12-04-radio-episode-sort-design.md`

## Global Constraints

- UI reads `UiState` snapshots; it never keeps a second copy of list state.
- Every visible string must exist in both `src/Lang/zh-CN.json` and `src/Lang/en.json`.
- Yellow is the only accent; use existing `Theme` / `Ui.xaml` tokens only.
- Default order is publish time descending (newest first).
- Full load is bounded at `PodcastMaxPages = 50` and `PodcastMaxTracks = 1000`.
- `cmd /c build.bat` must pass Full + Lite + Verify before the work is called done.
- Do not push; local commit only after verification, following the project's existing workflow.

## Review Focus

- A channel with more than 1000 episodes: loading stops at the cap and shows the bilingual notice.
  Guarded by the Task 1 Step 2 source assertions and the bounded loop's termination logic. There is
  no runtime probe with a fake API for the cap/truncation branch — injecting one is outside this
  plan's scope, so do not claim a runtime cap test.
- An API page whose `Offset` does not advance: loading stops instead of replaying the same page.
  Guarded by the Task 1 Step 2 source assertions and the `at <= before` termination condition.
- Rapid channel switching while pages are loading: stale pages are discarded by the existing serial/channel guard. Tested in Task 1 Step 9 full Verify.
- Sorting while a load is in progress: the latest sort key/direction is applied when loading finishes; sorting never triggers a new API call. Tested in Task 1 Step 8 probe and the Verify runtime sort assertion, which checks `_podcastSerial`/`_podcastRequesting` do not change across sort calls.
- A filter is active: `PodcastFilter` remains a game-side filter and `PodcastMore` is inert; no hidden extra network requests. Tested in Task 3 Step 2 source assertions.

---

## File Structure

- `src/Track.cs` — add `PublishTime`; no other field changes.
- `src/NeteaseClient.cs` — retain `publishTime` from the `programs` payload; keep page size and `asc=false`.
- `src/Engine.cs` — own bounded full load, sort state, sort operation, and inert `PodcastMore`.
- `src/UiState.cs` — expose sort key and direction in the snapshot.
- `src/PlayerView.cs` — render sort controls and sorted rows; remove the "更多节目" control.
- `src/Lang/zh-CN.json`, `src/Lang/en.json` — labels and truncation notice.
- `tests/Verify.cs` — source-level regression assertions.
- `.analysis/radio/Program.cs` — scratch behavioural probe; gitignored, not shipped.
- `docs/superpowers/specs/2026-12-04-radio-episode-sort-design.md` — approved design.

---

### Task 1: Engine-owned full load and sorting

**Files:**
- Modify: `src/Track.cs`
- Modify: `src/NeteaseClient.cs:606-660`
- Modify: `src/Engine.cs:361-363`, `src/Engine.cs:4091-4202`
- Modify: `src/UiState.cs:83-90`
- Test: `.analysis/radio/Program.cs` (add `sort` mode)
- Test: `tests/Verify.cs`

**Interfaces:**
- Consumes: `Api.RadioPrograms(string channelId, Dictionary<string,string> cookies, int offset)` returning `BrowsePage<Track>`; existing `_podcastSerial`, `_podcastChannel`, `_podcastRequesting`, `Post(Action)`.
- Produces: `Track.PublishTime` (`long`, ms since epoch); `Engine.SetPodcastSort(string key)` (`void`, key `"time"` or `"title"`); `UiState.PodcastSortKey` (`string`) and `UiState.PodcastSortDesc` (`bool`); private `Engine.SortPodcastTracks()` under `_lock`.

- [ ] **Step 1: Add the failing sorting probe mode**

Add a `sort` mode to `.analysis/radio/Program.cs`. Construct `Engine`, inject three `Track`s into private `_podcastTracks` with distinct `PublishTime` and titles, then assert:
- default is time descending;
- `SetPodcastSort("time")` reverses the order;
- `SetPodcastSort("title")` sorts case-insensitively ascending;
- calling `SetPodcastSort("title")` again reverses it;
- an unknown key falls back to `"time"`.

Run: `MSYS_NO_PATHCONV=1 dotnet build .analysis/radio/RadioProbe.csproj -c Release && .analysis/radio/bin/Release/net48/RadioProbe.exe release/HD2QD.HD2Music.dll sort`
Expected: FAIL because `SetPodcastSort` is missing.

- [ ] **Step 2: Add failing Verify source assertions**

In `tests/Verify.cs`, extend `CheckBrowseState` or add a radio-sort check that reads `Track.cs`, `NeteaseClient.cs`, `Engine.cs`, and `UiState.cs` and asserts the exact markers:
- `public long PublishTime;`
- `publishTime` in `NeteaseClient.cs`
- `PodcastMaxPages = 50`, `PodcastMaxTracks = 1000`, `SetPodcastSort(string key)`, `SortPodcastTracks()`
- `public string PodcastSortKey`, `public bool PodcastSortDesc`

Run: `MSYS_NO_PATHCONV=1 cmd /c build.bat`
Expected: FAIL on the new assertions.

- [ ] **Step 3: Add `PublishTime` to `Track`**

Add `public long PublishTime;` with a one-line comment that it is only populated for radio programs. Do not change `ToString()` or other fields.

- [ ] **Step 4: Populate `PublishTime` in `NeteaseClient.RadioPrograms`**

In the program-to-`Track` mapping, set `track.PublishTime = Util.Long(dictionary2, "publishTime", 0L)` from the program object (`dictionary2`), not from `mainSong`. Keep `asc=false`, `limit=20`, and `Take(20)` unchanged.

- [ ] **Step 5: Add Engine sort state and comparer**

Add private fields `_podcastSortKey = "time"` and `_podcastSortDesc = true`. Implement `private void SortPodcastTracks()` to run only under `_lock`: compare `PublishTime` for `"time"`, `StringComparer.CurrentCultureIgnoreCase` for `"title"`, break ties by `Id`, then negate for descending. Implement `public void SetPodcastSort(string key)` with the toggle/default rules from the spec.

- [ ] **Step 6: Expose sort state in `UiState`**

Add `public string PodcastSortKey = "time";` and `public bool PodcastSortDesc = true;`, and set both from the Engine fields in `Snapshot()`.

- [ ] **Step 7: Replace the single page load with a bounded loop**

In `PostPodcast()`, keep the existing serial/channel/coalescing guards. Inside the worker action, fetch pages in a loop using `Api.RadioPrograms(channelId, cookies, at)`. After each page, verify the serial still matches, append rows to a local accumulated list up to the cap, advance `at` from `page.Offset`, and stop when `page.More` is false or `page.Offset <= at`. Publish the accumulated rows to `_podcastTracks` after each page with `_podcastState = "loading"`. At the end, call `SortPodcastTracks()`, set `_podcastState = "ready"`, `_podcastMore = "end"`, and, if truncated, set `_notice` to `I18n.Text("节目仅显示前 1000 期")`.

- [ ] **Step 8: Make `PodcastMore` inert**

At the start of `public void PodcastMore(string channel, string offset)`, return immediately. Leave the signature for existing F7/protocol callers.

- [ ] **Step 9: Run the sorting probe and full build**

Run the Task 1 Step 1 command, then `MSYS_NO_PATHCONV=1 cmd /c build.bat`.
Expected: both PASS; Verify prints the new radio-sort assertion as `ok`.

- [ ] **Step 10: Commit**

```bash
git add src/Track.cs src/NeteaseClient.cs src/Engine.cs src/UiState.cs tests/Verify.cs
git commit -m "feat: load and sort radio episodes in the engine"
```

---

### Task 2: Radio card sorting controls

**Files:**
- Modify: `src/PlayerView.cs:1944-1999`, `src/PlayerView.cs:3377-3476`
- Modify: `src/Lang/zh-CN.json`, `src/Lang/en.json`
- Test: `.analysis/radio/Program.cs` (add `sort-ui` mode)
- Test: `tests/Verify.cs`

**Interfaces:**
- Consumes: `Engine.SetPodcastSort(string key)`, `UiState.PodcastSortKey`, `UiState.PodcastSortDesc`, `I18n.Apply`.
- Produces: private fields `_radioTimeSort` and `_radioTitleSort` (`Button`), updated by `RefreshRadio(UiState state)`.

- [ ] **Step 1: Add failing UI probe mode**

Add `sort-ui` to `.analysis/radio/Program.cs`. Build `PlayerView`, show page `"radio"`, find the two sort buttons by their initial bilingual keys, raise `Button.ClickEvent`, and assert `Engine.Snapshot().PodcastSortKey` and `.PodcastSortDesc` change without adding an episode. Run the probe against the current DLL.
Expected: FAIL because the controls do not exist.

- [ ] **Step 2: Add bilingual keys**

Add both languages for `"时间 ↓"`, `"时间 ↑"`, `"标题 ↓"`, `"标题 ↑"`, and `"节目仅显示前 1000 期"`. English values: `Time ↓`, `Time ↑`, `Title ↓`, `Title ↑`, `Only the first 1000 episodes are shown`. Do not machine-translate existing keys.

- [ ] **Step 3: Build the sort controls**

In `RadioPage()`, create a right-docked `StackPanel` in `episodesBar` with two `UiComponents.ActionButton`s of height 28, 8px gap, `Padding = new Thickness(10,0)`, `FontSize = 10`, `MinWidth = 52`. Initial contents are `"时间 ↓"` and `"标题 ↑"`. Their Click handlers call `_engine.SetPodcastSort("time")` and `_engine.SetPodcastSort("title")`.

- [ ] **Step 4: Remove the more-episodes control**

Delete `_episodeMore` construction, Grid row placement, field declaration, and its `RefreshRadio` visibility/content updates. Keep the card's 3-row inner grid; leave row 2 empty rather than restructuring.

- [ ] **Step 5: Update labels and rebuild rows on sort change**

In `RefreshRadio`, always set each button's content from `state.PodcastSortKey`/`PodcastSortDesc` using the exact bilingual keys; inactive keys show their default direction. Add sort key and direction to `episodeSignature` so rows rebuild in the new order.

- [ ] **Step 6: Run the UI probe and full build**

Run the Task 2 Step 1 probe command, then `MSYS_NO_PATHCONV=1 cmd /c build.bat`.
Expected: both PASS; no missing bilingual key failures.

- [ ] **Step 7: Commit**

```bash
git add src/PlayerView.cs src/Lang/zh-CN.json src/Lang/en.json tests/Verify.cs
git commit -m "feat: add radio episode sort controls"
```

---

### Task 3: Regression assertions, design rules, and visual check

**Files:**
- Modify: `tests/Verify.cs`
- Modify: `DESIGN.md`
- Modify: `AGENTS.md`
- Test: `.analysis/layout/LayoutProbe.csproj`

**Interfaces:**
- Consumes: all interfaces from Tasks 1 and 2.
- Produces: documented layout/sort rules and a source-level guard that the more button stays gone.

- [ ] **Step 1: Add failing UI-source assertions**

In `tests/Verify.cs`, assert that `PlayerView.cs` contains `SetPodcastSort("time")`, `SetPodcastSort("title")`, the four button labels, and no `"更多节目"` literal. Assert both language files carry all five new keys. Run `MSYS_NO_PATHCONV=1 cmd /c build.bat`; expect FAIL before the UI task is applied, PASS after.

- [ ] **Step 2: Add filter/more behaviour assertion**

Assert `Engine.PodcastMore` begins with an immediate return and that `PlayerView` no longer has `_episodeMore`. Add the Review Focus case to the same check.

- [ ] **Step 3: Codify the layout rule**

Add one short rule to `DESIGN.md` and `AGENTS.md`: a fully loaded list is sorted in the Engine; the UI exposes sort intent only and never keeps a sorted copy. Use the existing Chinese/English sections.

- [ ] **Step 4: Render and inspect**

Run `MSYS_NO_PATHCONV=1 dotnet build .analysis/layout/LayoutProbe.csproj -c Release && .analysis/layout/bin/Release/net48/LayoutProbe.exe release/HD2QD.HD2Music.dll .analysis/radio-sort-out`. Open the radio screenshot at 1120x760 and confirm the card head has no overflow and the sort controls are aligned.

- [ ] **Step 5: Full verification**

Run `MSYS_NO_PATHCONV=1 cmd /c build.bat`. Expected: `OK: all checks passed`.

- [ ] **Step 6: Commit**

```bash
git add tests/Verify.cs DESIGN.md AGENTS.md
git commit -m "docs: codify radio sorting and layout rules"
```

## Self-Review

- Spec coverage: full load → Task 1 Step 7; sort state → Task 1 Steps 5–6; UI controls → Task 2 Steps 3–5; bilingual keys → Task 2 Step 2; verification → Task 3; design rules → Task 3 Step 3.
- Type consistency: `PublishTime` is `long`; `PodcastSortKey` is `string`; `PodcastSortDesc` is `bool`; all tasks use the same names.
- Review Focus: cap, stuck offset, stale serial, sort during load, and filter/more behaviour each have a test or explicit source assertion.
- Proportion: the plan specifies decisions and tests, not full method bodies.
