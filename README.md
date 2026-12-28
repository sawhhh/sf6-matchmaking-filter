# SF6 Matchmaking Filter

A small **REFramework** plugin + standalone settings app for **Street Fighter 6** (PC).
While matchmaking, it reads the opponent's control type, character and connection
type, and can automatically decline the match if you asked it to.

Fan-made, not affiliated with Capcom. It only declines matchmade opponents; it
does not modify game data or gameplay. Use at your own risk — it may violate the
game's online terms, and game updates can break it. Don't use it in official
tournaments.

## Features

- Skip opponents by **control type** (Classic / Modern), separately for Ranked and Casual
- Skip opponents by **character** (shared list; 4-column grid, 32 characters)
- Skip opponents by **connection type** (Wi-Fi / Wired) — experimental
- **Standalone** settings window (WinForms, dark purple theme). No in-game overlay:
  drag it around, Alt-Tab to it like a normal app.
- Settings are written to a file and picked up in-game within ~500 ms.
- Works at matchmaking confirm (phase 16): if the opponent matches the filter, the
  plugin calls `AbortMatching(2)` / `MatchEstablishCancel` and you keep queueing.

## Requirements

- Street Fighter 6 (PC), 64-bit Windows
- [REFramework](https://github.com/praydog/REFramework/releases) — **not included**.
  Install it yourself: its release zip contains `dinput8.dll` for the game folder.
- Windows 10/11 x64

## Install

1. Install REFramework (put its `dinput8.dll` in the Street Fighter 6 folder).
   If `dinput8.dll` already exists there from another mod, REFramework is likely installed.
2. Download the latest **release** zip and copy:
   - `SF6MatchmakingFilterNative.dll` → `<game>\reframework\plugins\`
   - `SF6MatchmakingFilterUI.exe` → anywhere, e.g. `<game>\SF6MatchmakingFilterUI\`
3. Run `SF6MatchmakingFilterUI.exe` and pick what you want to skip.
   The game can already be running; the settings apply within about 500 ms.
4. (Optional) Make a desktop shortcut to `SF6MatchmakingFilterUI.exe`.

That's it — the UI does not need to stay open.

Config lives in `%APPDATA%\SF6MatchmakingFilter\`:

- `SF6MatchmakingFilter.json` — written by the UI
- `SF6MatchmakingFilter.native.txt` — written by the UI for the native plugin

The plugin log is `<game>\reframework\data\SF6MatchmakingFilter.native.log`
(`config loaded: ...`, `[SKIP] ...`, `opponent data arrived at ... conn=...`).

## Settings

```json
{
  "version": 4,
  "language": 0,
  "ranked": {
    "skip": [false, true, false],
    "connection": [false, false, false],
    "characters": false
  },
  "casual": {
    "skip": [false, false, false],
    "connection": [false, false, false],
    "characters": false
  },
  "characters": [2, 22, 31]
}
```

- `skip` = `[classic, modern, dynamic]` — set `true` to skip that control type
- `connection` = `[unknown, wireless, wired]` — e.g. `[false, true, false]` skips Wi-Fi opponents
- `characters` is a shared list of fighter IDs; non-empty = filter active
- `language`: `0` 中文, `1` English
- `characters` / `connection` flags in each mode are informational (`characters=true` when the list is non-empty)

Character IDs (v1.5 roster): 1 Ryu / 2 Luke / 3 Kimberly / 4 Chun-Li / 5 Manon /
6 Zangief / 7 JP / 8 Dhalsim / 9 Cammy / 10 Ken / 11 Dee Jay / 12 Lily / 13 A.K.I. /
14 Rashid / 15 Blanka / 16 Juri / 17 Marisa / 18 Guile / 19 Ed / 20 E. Honda /
21 Jamie / 22 Akuma / 25 Sagat / 26 M. Bison / 27 Terry / 28 Mai / 29 Elena /
30 C. Viper / 31 Alex / 32 Ingrid / 33 Yasmine / 34 Arjun.

## How it works

A REFramework C++ plugin (no Lua, no d2d, no in-game drawing) reads game memory
via the REFramework API:

- `app.MatchingManager` → `IsMatching`, `MatchingType`, `Phase`
- `app.MatchingManager.FGMatchingSetting.Condition` → `IsRankMatch` / `IsCasualMatch`
- `app.BattleHubManager.IsSit` (ignore Battle Hub)
- Opponent: `app.network.NetworkManager.<Session>.<FGBattle>.BattleMemberInfoList`
  → non-self member → `BattleSetting.FighterId` / `InputType`
  and `BattleProfile.InterfaceType` (via.network.core.InterfaceType:
  0 unknown, 1 wireless, 2 wired)
- When the opponent matches at Phase 16 (`FG_Confirm`) it calls
  `AbortMatching(2)` (phase < 18) / `MatchEstablishCancel`, up to 3 attempts, 500 ms apart.

The standalone UI is a C# WinForms app that just edits the two files above; it
has no direct contact with the game.

## Build

Native (Visual Studio or zig; C++20, x64 DLL):

```sh
cd native
zig c++ -target x86_64-windows-gnu -shared -O2 -std=c++20 -o SF6MatchmakingFilterNative.dll SF6MatchmakingFilterNative.cpp
```

The UI is .NET Framework 4.x (no NuGet packages). From a Windows developer prompt:

```bat
csc /nologo /target:winexe /win32icon:app.ico /out:SF6MatchmakingFilterUI.exe ^
  /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  /r:System.Web.Extensions.dll /r:System.Core.dll Program.cs
```

## Known limitations

- Game updates can rename/move fields and break the plugin until it is updated.
- The connection-type filter reads a field that exists in the opponent profile and
  logs it (`conn=0/1/2`), but its live use for skipping has not been tested yet —
  treat it as experimental.
- The Windows 11 25H2 icon-cache bug on some systems can make shortcut icons
  blank; that has nothing to do with this mod.
- The UI uses MiSans when it is already installed on the system
  (`C:\Windows\Fonts\MiSans-Regular.otf`), otherwise falls back to the built-in
  Microsoft YaHei UI. The font file is not redistributed here.

## Credits

- [REFramework](https://github.com/praydog/REFramework) by praydog (MIT) —
  `API.h`, `API.hpp` in `native/` are its plugin SDK headers (see
  `native/LICENSE-REFramework`).
- 2D funnel icon based on the [Phosphor Icons](https://phosphoricons.com/) `funnel-fill`.

## License

MIT — see [LICENSE](LICENSE).
