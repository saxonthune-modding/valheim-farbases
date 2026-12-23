---
title: FarBases notes
summary: How FarBases works, its settings, logs and commands, how it was built and tested, and what is not yet tested.
tags: [farbases]
deps: []
---

# FarBases notes

## How it works

**Server.** The server scans the world's records for pieces that a player built, a few milliseconds of each frame
(`ScanBudgetMs`), every `ScanIntervalMinutes`. It answers a client's request with the pieces in the zones around the
client, skipping zones the client already has unchanged. Replies are rate-limited per client
(`MinRequestIntervalSeconds`) and in total (`SendBytesPerSecond`). When a player hosts the world, the host's own
requests are not rate-limited.

Left out of the scan:

- records without a creator, such as ruins and other world-generated buildings;
- ships and carts, because they move;
- pieces above 3,000 m, which are in dungeons.

**Client.** The client asks when joining, after moving 1 km, and every `RefreshMinutes`. It stores what it receives on
disk, so bases show at once on the next join. It draws each piece as a "clay" model: the piece's lowest level of
detail, in one flat colour averaged from its texture.

**Hand-over from the game.** Outside the area the game loads, FarBases draws everything. Inside it, the game keeps
pieces loaded but stops drawing each one once it is small on screen, through Unity's level-of-detail culling. The
cut-off depends on the piece's size: about 57 m for a stone floor, 75 m for a wood floor, 98 to 115 m for walls, 156 m
for a fire pit. FarBases works out the same cut-off and draws the clay version past it. `farbases models` lists each
model's cut-off.

**Shader.** The clay materials copy the game's own `Custom/Piece` material, with the texture replaced by plain white.
Valheim's build leaves out the GPU-instanced version of Unity's built-in shaders such as "Legacy Shaders/Diffuse", so
instanced draws with those draw nothing at all. If `Custom/Piece` is ever missing, FarBases falls back to a built-in
shader and draws without instancing, which is slower.

## Settings

`BepInEx/config/local.farbases.cfg`.

| Section | Setting | Default | Meaning |
|---|---|---|---|
| Server | `Enabled` | true | Answer requests. |
| Server | `ScanIntervalMinutes` | 5 | Minutes between scans. |
| Server | `ScanBudgetMs` | 2 | Milliseconds of each server frame a scan may use. |
| Server | `MaxRadius` | 4000 | Largest radius sent, in metres. |
| Server | `MinRequestIntervalSeconds` | 30 | A client asking more often is ignored. |
| Server | `SendBytesPerSecond` | 262144 | Rate limit for all replies together. |
| Server | `SummaryIntervalMinutes` | 60 | Minutes between summary lines in the log. |
| Client | `Enabled` | true | Ask and draw. |
| Client | `DrawDistance` | 3000 | How far bases are drawn, in metres. |
| Client | `RefreshMinutes` | 15 | Minutes between requests. |
| Client | `Brightness` | 1 | Multiplies the clay colours. |
| Client | `Instancing` | true | Draw many pieces per draw call. Off draws each piece on its own. |

## Console commands

| Command | Shows or does |
|---|---|
| `farbases` | What the client knows and draws. |
| `farbases refresh` | Asks the server now. |
| `farbases zones [count]` | The nearest zones and how each is drawn. |
| `farbases models` | The clay models and the distance where the game stops drawing each piece. |

## Server log

Every line comes from the `FarBases` source in `BepInEx/LogOutput.log`.

| Line | When |
|---|---|
| `FarBases 0.1.0 loaded (protocol 1).` | At start. |
| `Server side on: scan every …` | Once the world is loaded. |
| `Scan finished: … (within budget).` | After each scan. `over 3x the budget` means a frame took noticeably longer than `ScanBudgetMs`. |
| `Request from 'Name': …` | Each answered request, with the size sent. |
| `Ignored a request from 'Name': …` | A client asked again within `MinRequestIntervalSeconds`. |
| `Summary: …` | Every `SummaryIntervalMinutes`. |
| `Error in the server side (…), N so far: …` | Any exception, with its stack trace. |
| `Server side turned off after 20 errors.` | The server side stops itself; the game carries on. |

## Other far-view mods

- **FarLands' far buildings** draw only bases the player has been near, as last seen. Turn them off (FarLands,
  Buildings, Enabled) while FarBases draws, or both draw the same base.
- **Valheim Enhanced Edition's far view** (`[Far builds] Enabled`) does the same job as FarBases, also with a server
  side.

## Benchmark, 2026-12-23

Single player, RTX 3080 (10 GB), one view from 250 m up over the demo villages, midday, clear weather, two rounds of
30 s each. Frame times are medians.

| Setup | Frames per second | Frame (ms) | Slowest 1% (ms) |
|---|---|---|---|
| None drawing far buildings | 120 / 119 | 7.6 / 7.6 | 14.8 / 14.0 |
| FarBases | 103 / 114 | 8.9 / 8.2 | 18.9 / 14.7 |
| FarLands' far buildings | 103 / 101 | 9.1 / 9.1 | 18.7 / 18.8 |
| Enhanced Edition's far view | 70 / 78 | 12.6 / 12.1 | 68.6 / 22.7 |

FarBases' own CPU time was 0.25 ms a frame. Enhanced Edition reported 293 MB of meshes on the graphics card and kept
them after being switched off.

## Not yet tested

- A player without FarBases joining a server with it. Expected: nothing changes for that player.
- A player with FarBases joining a server without it. Expected: one log line saying the server did not answer, and
  only bases cached earlier are drawn.

## Build and test

Machine paths go in `Environment.props` (copy `Environment.props.example`); default Valheim locations are in
`Valheim.props`. Build with `dotnet build -c Release`.

For hot reload with ScriptEngine (`BepInEx/scripts`), copy the `.pdb` with the DLL. A DLL without its matching `.pdb`
stops ScriptEngine loading all scripts, and the error shows only in Unity's `Player.log`.

`tools/test-server.sh` runs a local dedicated server with BepInEx in a fresh world named `FarBasesTest`. Its folder
and port can be set in `tools/local.env` (copy `tools/local.env.example`). The server was installed with
[DepotDownloader](https://github.com/SteamRE/DepotDownloader) 3.4.0 (anonymous, app 896660, Linux 64-bit), because
steamcmd needs 32-bit libraries. BepInEx's `core` folder, `doorstop_libs` and `doorstop_config.ini` were copied from a
Gale profile with BepInExPack Valheim.

The test plugin in `test-server/` (`FarBases.ServerTest.dll`) runs its checks only in the world `FarBasesTest`. It
places three test bases and three objects that must be left out (one without a creator, one ship, one at dungeon
height), sends requests to the server through the game's routed messages, and logs `SERVER TEST PASS` or
`SERVER TEST FAIL` for each check, then `SERVER TEST: ALL PASSED` and quits. Build it with
`dotnet build test-server -c Release`.

The same DLL adds two console commands for single-player worlds:

- `farbases-demo` builds a house 10 m ahead, a 20 m stone tower 60 m ahead, and up to 16 walled villages at 300 m,
  600 m, 1 km and 2 km. Each run differs.
- `farbases-bench [seconds]` logs frame-time statistics and which far-view mods are on.

`tools/bench-monitor.sh "<profile folder>"` records the game's graphics and system memory every 2 s during benchmarks.
