#!/bin/sh
# clone-game.sh <RimWorld.app or game folder> <new folder>: a copy of the game without its mods, for one run. macOS.
# On an APFS disk the files are cloned, so the copy takes almost no space. Delete the new folder when done.
set -eu
[ $# = 2 ] || { echo "usage: clone-game.sh <RimWorld.app or game folder> <new folder>"; exit 2; }
game=${1%/}; new=$2; name=${game##*/}
[ -f "$game/Version.txt" ] || { echo "$game is not a RimWorld folder: no Version.txt"; exit 2; }
mkdir "$new"; mkdir "$new/$name"
for item in "$game"/*; do
  # The player's mods stay out, and so does the folder where a run keeps the mods it moved aside.
  case "${item##*/}" in Mods|zz-livetest-parked) ;; *) cp -c -R -p "$item" "$new/$name/" ;; esac
done
mkdir "$new/$name/Mods"
echo "$new/$name"
