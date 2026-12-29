#!/bin/bash
# two-runs.sh <out folder> <suite> <build folder>:<headless|windows> [<build folder>:<headless|windows>]: one or two runs at once. macOS.
# Each run gets its own game copy, work folder, host port, dashboard port and window row. A build folder holds runner/, testmod/ and one
# folder for each mod to pass with --mod. POC_GAME1 and POC_GAME2 name the copies (clone-game.sh), POC_ORIGINAL the player's own game
# folder in Steam's library, for the Workshop mods. Look at the results as a test of the design, not of a mod.
here=$(cd "$(dirname "$0")" && pwd)
[ $# = 3 ] || [ $# = 4 ] || { echo "usage: two-runs.sh <out folder> <suite> <build>:<headless|windows> [<build>:<headless|windows>]"; exit 2; }
out=$1 suite=$2; shift 2; mkdir -p "$out" || exit 1; out=$(cd "$out" && pwd)
if pgrep -x -i "RimWorld|RimWorld by Ludeon Studios" || pgrep -f "[a-z-]*livetests --suite"; then echo "a game or a live run is going: stopped"; exit 1; fi
for i in $(seq 1 $#); do game=POC_GAME$i; [ -d "${!game}/Mods" ] || { echo "$game must name a game copy"; exit 2; }; done
[ -d "$POC_ORIGINAL" ] || { echo "POC_ORIGINAL must name the player's game folder"; exit 2; }
swap() { sysctl -n vm.swapusage | sed -E 's/.*used = ([0-9]+).*/\1/'; }

python3 "$here/watch.py" "$out/usage.csv" 3 & watch=$!; sleep 3
i=0; runs=()
for run in "$@"; do
  i=$((i + 1)); build=$(cd "${run%:*}" && pwd) || exit 1; mode=${run##*:}; game=POC_GAME$i; mods=()
  for folder in "$build"/*/; do case "$(basename "$folder")" in runner|testmod) ;; *) mods+=(--mod "${folder%/}") ;; esac; done
  [ "$mode" = headless ] && mods+=(--headless)
  LIVETEST_HOST_PORT=$((30512 + i)) LIVETEST_WINDOW_TOP=$((40 + (i - 1) * 570)) LIVETEST_ORIGINAL_GAME=$POC_ORIGINAL LIVETEST_LEAVE_PLAYER_LOGS=1 \
    DOTNET_DbgMiniDumpName="$out/run$i/crashes/.pending/%p/core" \
    caffeinate -dis "$(echo "$build"/runner/*livetests)" --suite "$suite" --dlc none --no-open --port $((7380 + i)) \
    --game "${!game}" --work-dir "$out/run$i" --test-mod "$build/testmod" "${mods[@]}" > "$out/run$i.log" 2>&1 &
  runs+=($!)
done

# Too little memory: the run that started later stops in the normal way, and the other goes on.
swap_before=$(swap); stopped=
while :; do
  going=0; for pid in "${runs[@]}"; do kill -0 "$pid" 2>/dev/null && going=$((going + 1)); done; [ $going = 0 ] && break
  free=$(sysctl -n kern.memorystatus_level); more=$(($(swap) - swap_before))
  if [ -z "$stopped" ] && [ $i = 2 ] && { [ "$free" -lt 15 ] || [ $more -gt 2048 ]; }; then
    stopped=1; echo "stopped run 2: memory level $free%, swap +$more MB"; pkill -TERM -f "livetests .*--work-dir $out/run2 "
  fi
  sleep 1
done
wait "${runs[@]}"; wait $watch
python3 "$here/summary.py" "$out"
