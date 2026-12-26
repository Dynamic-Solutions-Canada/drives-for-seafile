#!/usr/bin/env bash
# Run the Windows live tests: show the throwaway Seafile server's libraries as drives in the win11 test VM, and use
# them there as a person's programs would.
#   run-windows.sh           start the VM in a throwaway session, run everything, and roll it back
#   run-windows.sh --in-session   use a throwaway session that is already started, and leave it running, for repeated
#                                 runs; never a VM started any other way, because this changes a Windows setting in it
# CLOUD_DRIVES_TEST_ONLY="part of a name|part of another" runs only the scenarios with that in their name.
# Needs /development/windows-build-tools (WINDOWS_BUILD_TOOLS to point elsewhere), which owns the VM.
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.."
tools="${WINDOWS_BUILD_TOOLS:-/development/windows-build-tools}"
program=.artifacts/cloud-drives-test
guest='C:\cloud-drives-test'
in_session="${1:-}"

# shellcheck source=/dev/null
source "$tools/vm/app-test/app-test.sh"
app_test_use win11

publish() {
    rm -rf "$program"
    KIT_DOTNET_MEMORY=4g external/winui-app-kit/scripts/dotnet publish \
        live-tests/CloudDrives.Live.Tests/CloudDrives.Live.Tests.csproj -c Release -o "$program" -v quiet
    rm -f "$program.zip"
    python3 -I -m zipfile -c "$program.zip" "$program"/*
}

start_vm() {
    if [[ "$in_session" == --in-session ]]; then
        # Everything below counts on being rolled back. On the VM itself it would stay, for every project that uses it.
        "$tools/vm/remote.sh" status win11 | grep -q "throwaway session: open" && return
        echo "run-windows.sh: win11 is not in a throwaway session; start one with vm/remote.sh session-start" >&2
        exit 1
    fi

    app_test_lock
    "$tools/vm/remote.sh" session-start win11
    app_test_wait 8
}

finish() {
    [[ -n "${tunnel:-}" ]] && kill "$tunnel" 2>/dev/null
    if [[ "$in_session" != --in-session ]]; then
        "$tools/vm/remote.sh" session-end win11 || true
        app_test_unlock || true
    fi
}
trap finish EXIT

# The three slow preparations have nothing to do with each other.
publish & publishing=$!
live-tests/seafile-server/server.sh up & serving=$!
start_vm
wait "$publishing"
wait "$serving"

# The server listens on this machine only, so the VM reaches it at the same address through its own SSH connection.
ssh "${APP_TEST_OPTS[@]}" -p "$APP_TEST_PORT" -N -R 127.0.0.1:18950:127.0.0.1:18950 -o ExitOnForwardFailure=yes "$APP_TEST_USER@127.0.0.1" &
tunnel=$!

app_test_ssh "if not exist $guest mkdir $guest"
# Windows installs an unsigned package from a folder only with its developer setting on. Rolled back with the session.
app_test_ssh 'reg add HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock /v AllowDevelopmentWithoutDevLicense /t REG_DWORD /d 1 /f >nul'
variables="$(mktemp)"
{
    live-tests/seafile-server/server.sh env
    printf 'CLOUD_DRIVES_TEST_ONLY=%s\n' "${CLOUD_DRIVES_TEST_ONLY:-}"
    # Some scenarios end the app and start it again several times.
    printf 'TEST_LIMIT_SECONDS=150\n'
} | sed "s/'/''/g; s/^\([A-Z_]*\)=\(.*\)$/\$env:\1 = '\2'/" > "$variables"
_app_test_copy "$variables" C:/cloud-drives-test/variables.ps1
rm -f "$variables"
# The shared script keeps its logs in C:\apptest, which may belong to another run.
interactive="$(mktemp)"
sed 's/C:\\apptest/C:\\cloud-drives-test/g' "$tools/vm/app-test/run-interactive.ps1" > "$interactive"
_app_test_copy "$interactive" C:/cloud-drives-test/run-interactive.ps1
rm -f "$interactive"
_app_test_copy live-tests/CloudDrives.Live.Tests/check.ps1 C:/cloud-drives-test/check.ps1
_app_test_copy "$program.zip" C:/cloud-drives-test/program.zip

# Everything together takes about a quarter of an hour.
output="$(app_test_ps "$guest\\run-interactive.ps1" -Script "$guest\\check.ps1" -TimeoutSeconds 2700)"
printf '%s\n' "$output"
mkdir -p .artifacts
scp -q "${APP_TEST_OPTS[@]}" -P "$APP_TEST_PORT" "$APP_TEST_USER@127.0.0.1:C:/cloud-drives-test/host.log" .artifacts/cloud-drives-host.log || true

grep -q '^PASS' <<< "$output" && ! grep -q -E '^(FAIL|ERROR|TIMEOUT)' <<< "$output"
