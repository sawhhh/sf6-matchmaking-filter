# Changelog

## v1.5.0 — 2026-12-28

- New **connection-type filter**: skip Wireless (Wi-Fi) or Wired opponents.
  Reads `FGBattleMemberProfileParam.InterfaceType` (0 unknown, 1 wireless, 2 wired).
  Added as `ranked_connection` / `casual_connection` config and a new row of
  toggles in the UI. (Experimental — not yet exercised in a live match.)
- UI text cleanup, new app icon (solid Phosphor funnel).
- Native version string 1.0.5.

## v1.4.0 — 2026-12-27

- Replaced the in-game ImGui overlay with a standalone WinForms settings app
  (no in-game overlay, no click-through issue; normal draggable window).
- New purple theme, MiSans font (optional, from the system), rounded cards,
  4-column text character grid; English / 中文.
- Config moved to `%APPDATA%\SF6MatchmakingFilter\` (`SF6MatchmakingFilter.json`
  and `SF6MatchmakingFilter.native.txt`). Old `reframework\data` config is
  migrated automatically on first start.
- Native now reads the config from the AppData path.

## v1.3.0 / earlier

- Native REFramework plugin that skips opponents by control type / character.
- Earlier versions used a Lua/d2d in-game UI; removed in 1.4.0.
