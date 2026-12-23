#!/usr/bin/env bash
# Records the game's video memory and resident memory every 2 s while Valheim runs, and copies each
# farbases-bench line from the profile's log with the time it appeared, so memory can be matched to each run.
#
#   tools/bench-monitor.sh "<Gale profile folder>"
#
# Each run goes to ~/.local/share/far-bases-test/bench/<UTC time>/ (memory.csv, bench.log); bench/latest points at it.
set -euo pipefail

settings="$(dirname "$(readlink -f "$0")")/local.env"
if [[ -f "$settings" ]]; then source "$settings"; fi

profile="${1:?usage: bench-monitor.sh <Gale profile folder>}"
log="$profile/BepInEx/LogOutput.log"
root="${FARBASES_TEST_ROOT:-$HOME/.local/share/far-bases-test}/bench"
out="$root/$(date -u +%Y%m%d-%H%M%S)"
mkdir -p "$out"
ln -sfn "$out" "$root/latest"

echo "time_utc,game_vram_mib,gpu_total_vram_mib,game_rss_mib" > "$out/memory.csv"
seen=$(wc -l < "$log")

while pid=$(pgrep -x valheim.x86_64 | head -n 1) && [[ -n "$pid" ]]; do
    now=$(date -u +%H:%M:%S)
    table=$(nvidia-smi)
    game_vram=$(awk -v pid="$pid" '$0 ~ "valheim" && $5 == pid { sub("MiB", "", $(NF-1)); print $(NF-1) }' <<< "$table")
    total_vram=$(nvidia-smi --query-gpu=memory.used --format=csv,noheader,nounits)
    rss=$(awk '/^VmRSS/ { print int($2 / 1024) }' "/proc/$pid/status")
    echo "$now,${game_vram:-?},$total_vram,$rss" >> "$out/memory.csv"

    lines=$(wc -l < "$log")
    if (( lines < seen )); then seen=0; fi
    if (( lines > seen )); then
        sed -n "$((seen + 1)),${lines}p" "$log" | grep -E "Bench |Recording frame times" | sed "s/^/$now /" >> "$out/bench.log" || true
        seen=$lines
    fi
    sleep 2
done
echo "Valheim exited; results in $out"
