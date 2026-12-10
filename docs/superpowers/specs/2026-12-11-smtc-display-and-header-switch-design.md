# Design — SMTC game display and title-bar switch (2026-12-11)

## Intent

Two issues found in the first live test of the read-only SMTC follow mode:
the manager window shows the external player's song, but the mod shows nothing;
and the SMTC switch was inserted into the middle of the lyric settings sheet.

## Goals

- The game's `ncm_state.txt` while following must carry `title`, `artist` and
  `duration` from the same SMTC snapshot, so the mod's HUD card and dock render.
- The follow switch lives in the title bar, immediately right of the account
  and settings buttons; the settings sheet has no SMTC section, switch, title
  or status line at all.

## Non-goals

- No cover keys: the mod's cover path expects the helper's texture packet.
- No transport control or seeking: `source=smtc` still makes the mod drop commands.
- No change to the lyric markers, offsets or WinRT reader.

## Constraints

- Every visible string is a key in both Lang files.
- No new colours, Yellow is the only accent; inspect the existing `Ghost` button
  and `Theme` tokens before choosing the active/inactive treatment.
- Title bar buttons share the existing 34px height and baseline.
- `cmd /c build.bat` must stay green; Verify must fail if either change regresses.

## Approaches

1. Publish a minimal SMTC state row set (chosen): add exactly the three display
   fields to `SmtcStateLines.Build`. The mod only needs them to show the card;
   cover/queue fields stay absent, as upstream's SMTC exe does.
2. Publish the plugin's full state row set with a different source: rejected —
   the mod would enable F7 controls the plugin deliberately cannot service.
3. Move the switch into a new settings sub-page: rejected — the user asked for
   the title bar, next to account and settings.

## Design

- `src/SmtcFollow.cs: SmtcStateLines.Build` emits `title=`, `artist=`, `duration=`
  after `source=smtc`, using `Util.Clean` and the invariant-culture number format
  from the same `SmtcSnapshot`.
- `src/PlayerView.cs`: remove the `SMTC` `SheetSection`, `_smtcTick`,
  `_smtcNotice`, the `SettingRow("外部播放器", …)` and the sync block in
  `RefreshCore`. Add `_smtcButton` to the title bar `right` StackPanel after the
  gear button, same `Ghost` style, 34px height, width ~52, content `SMTC`,
  ToolTip `跟随外部播放器（SMTC）`. Clicking calls `SetSmtcFollow`. Foreground
  is `Theme.Yellow` when following, else `Theme.Muted`; enabled only when the
  official helper does not hold the lock. `RefreshCore` paints the button from
  `state.SmtcFollow`, including the locked-out disabled state.
- Lang files already contain `SMTC` and `跟随外部播放器（SMTC）`; if any new
  literal is added, add the key to both files.
- Verify: extend the SMTC state-line check to assert the three new rows; extend
  the UI check to assert the title-bar button exists, the settings sheet has no
  SMTC section/switch, and the button's click path reaches `SetSmtcFollow`. Watch
  each assertion fail before the change.

## What is left to the builder

TDD, build, and a final report of the exact published field set and button placement.
