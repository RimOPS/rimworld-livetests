# Two live-test runs at once: a proof of concept

Not for use and not to be merged. It shows on a Mac and on Windows that two runs can go side by side when each has its own
game copy, work folder, host port, dashboard port and window row.

**What ran.** On Windows, this branch played the suite `allow-tool` alone and in all three pairs (headless or with windows),
and every run passed: the run IDs are in the review of pull request #60. On the Mac, the runs were made with an earlier,
rougher form of the same changes on another commit of the harness. The scripts below are for macOS and were tried only with
a stand-in for the runner. Whether a second copy of the game is allowed is not settled, see RIMW-372.

The runner and the test mod read these environment variables. Without them everything is as before.

| Variable | What it gives this run |
|---|---|
| `LIVETEST_HOST_PORT` | The port of the host, instead of 30512 |
| `LIVETEST_WINDOW_TOP` | The top of the games' windows, instead of 50 |
| `LIVETEST_ORIGINAL_GAME` | The player's own game folder in Steam's library. A copy elsewhere doesn't find the Workshop mods without it |
| `LIVETEST_LEAVE_PLAYER_LOGS` | `1`: the runner doesn't save and restore the player's `Player.log`. The games don't write it, as they get `-NoFileLog` |

| Script (macOS) | What it does |
|---|---|
| `clone-game.sh` | A copy of the game without its mods. On an APFS disk it takes almost no space |
| `two-runs.sh` | Starts one or two runs, stops the later one when memory gets short, prints a summary |
| `watch.py` | Once a second: memory and processor of each game and of the Mac |
| `summary.py` | The summary of the folder that `two-runs.sh` wrote |

## Trying it

A build folder holds `runner/` (the published runner of a repository with a case pack, built against this branch with
`LiveTestsHarnessSource`), `testmod/` (its test mod from the same build), and one folder for each mod that is given with
`--mod`:

```sh
LIBRARY="$HOME/Library/Application Support/Steam/steamapps/common/RimWorld"
export POC_ORIGINAL="$LIBRARY"
export POC_GAME1=$(poc/clone-game.sh "$LIBRARY/RimWorld.app" /tmp/game1)
export POC_GAME2=$(poc/clone-game.sh "$LIBRARY/RimWorld.app" /tmp/game2)
poc/two-runs.sh /tmp/pair allow-tool <build folder>:headless <build folder>:windows
```

Start no other game or run meanwhile, and leave the windows visible. Afterwards delete the two game copies.

## What is not here

A list of the runs, cleaning up after a crashed run, a check whether there is room for a second run, keeping a game copy
up to date, choosing the windows' spot from the size of the screen, and scripts for Windows. If a runner is killed, `<runner> cleanup --game <its copy> --work-dir <its folder>` ends its
games and removes its links.
