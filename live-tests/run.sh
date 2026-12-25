#!/usr/bin/env bash
# Run the tests that need a real server: start the throwaway Seafile server, then run every scenario against it.
# The server is left running for the next run; stop and delete it with live-tests/seafile-server/server.sh down.
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.."
server=live-tests/seafile-server/server.sh
"$server" up

project=live-tests/SeafileSync.Live.Tests/SeafileSync.Live.Tests.csproj
variables=()
while IFS= read -r line; do variables+=("$line"); done < <("$server" env)

# A host SDK reaches the server directly. The SDK container needs the host's network, because the server only
# listens on this machine's own address; the kit's scripts/dotnet has no option for that.
if command -v dotnet >/dev/null 2>&1; then
    exec env "${variables[@]}" dotnet run --project "$project"
fi

sdk="$(sed -n 's/.*"version"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' global.json | head -1)"
packages="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
mkdir -p "$packages"
exec docker run --rm --network host --memory 3g --memory-swap 3g --user "$(id -u):$(id -g)" \
    -e HOME=/tmp -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 -e NUGET_PACKAGES=/nuget \
    -e TEST_ONLY -e SYNC_TEST_FIRST --env-file <(printf '%s\n' "${variables[@]}") \
    -v "$packages:/nuget" -v "$PWD:/src" -w /src \
    "mcr.microsoft.com/dotnet/sdk:$sdk" dotnet run --project "$project"
