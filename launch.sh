#!/bin/sh
# Pokémon Manager for NextUI (and MinUI on the TrimUI Smart) - launcher.
# NextUI/MinUI provide PLATFORM, SDCARD_PATH, USERDATA_PATH and LOGS_PATH.
PAK_DIR="$(cd "$(dirname "$0")" && pwd)"
PAK_NAME="$(basename "$PAK_DIR")"
PAK_NAME="${PAK_NAME%.*}"

: "${SDCARD_PATH:=/mnt/SDCARD}"
: "${USERDATA_PATH:=$SDCARD_PATH/.userdata/$PLATFORM}"
: "${LOGS_PATH:=$USERDATA_PATH/logs}"
mkdir -p "$LOGS_PATH" "$USERDATA_PATH/$PAK_NAME"

# This run's log, and the 4 before it as "Pokemon Manager.1.txt" (the last) to ".4.txt", so a problem noticed a few runs
# later is still in a log.
LOG="$LOGS_PATH/$PAK_NAME.txt"
for i in 3 2 1; do
    [ -f "$LOGS_PATH/$PAK_NAME.$i.txt" ] && mv -f "$LOGS_PATH/$PAK_NAME.$i.txt" "$LOGS_PATH/$PAK_NAME.$((i + 1)).txt"
done
[ -f "$LOG" ] && mv -f "$LOG" "$LOGS_PATH/$PAK_NAME.1.txt"
exec >>"$LOG" 2>&1
set -x
echo "$0" "$@"

cd "$PAK_DIR" || exit 1

export PATH="$PAK_DIR/bin/$PLATFORM:$PAK_DIR/bin/arm64:$PATH"
export LD_LIBRARY_PATH="$PAK_DIR/lib/$PLATFORM:$PAK_DIR/lib/arm64:$LD_LIBRARY_PATH"

# .NET runtime settings: no ICU on these devices, keep any extracted files on the SD card,
# and use the workstation GC (lower memory use).
export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
export DOTNET_BUNDLE_EXTRACT_BASE_DIR="$USERDATA_PATH/$PAK_NAME/dotnet"
export DOTNET_gcServer=0
export TMPDIR="${TMPDIR:-/tmp}"
# The pak's screens are separate programs: keep each one's last frame up until the next draws, instead of blanking
# between them (scripts/patch-nextui-keep-frame.py).
export PKMGR_KEEP_FRAME=1

PKMGR="$PAK_DIR/bin/arm64/pkmgr"
if [ "$PLATFORM" = trimuismart ]; then
    # MinUI's TrimUI Smart is 32-bit with glibc 2.23, older than .NET needs: pkmgr brings its own (lib/arm32). Its
    # interpreter is /tmp/pkmgr-ld-linux-armhf.so.3, linked here to the pak's loader wherever the pak is, and it finds
    # the pak's libraries by its RUNPATH, so the device's own tools (minui-list...) keep the device's glibc.
    PKMGR="$PAK_DIR/bin/arm32/pkmgr"
    chmod +x "$PKMGR" "$PAK_DIR/lib/arm32/ld-linux-armhf.so.3" 2>/dev/null
    ln -sf "$PAK_DIR/lib/arm32/ld-linux-armhf.so.3" /tmp/pkmgr-ld-linux-armhf.so.3
    # 120 MB of RAM: keep the managed heap well inside it
    export DOTNET_GCHeapHardLimit=0x5000000
fi

# Zip extraction on some PCs drops the executable bit.
chmod +x "$PKMGR" "$PAK_DIR/bin/$PLATFORM/"* 2>/dev/null

minui-presenter --message "Loading Pokémon Manager..." --timeout -1 &

"$PKMGR" --sd "$SDCARD_PATH" ui
status=$?

killall minui-presenter >/dev/null 2>&1 || true
if [ "$status" -ne 0 ]; then
    minui-presenter --message "Pokémon Manager stopped unexpectedly (code $status).\nSee .userdata/$PLATFORM/logs/$PAK_NAME.txt" --timeout 8
fi
exit 0
