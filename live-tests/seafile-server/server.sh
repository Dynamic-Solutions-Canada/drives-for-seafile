#!/usr/bin/env bash
# Start, stop and describe the throwaway Seafile server the live sync tests use.
#   server.sh up     start it, wait until it answers (about a minute the first time)
#   server.sh down   stop it and delete everything it held
#   server.sh env    print the variables the live tests read
# Passwords are made up on first start and kept, git-ignored, in .artifacts/seafile-server.env.
set -euo pipefail

here="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
env_file="$here/../../.artifacts/seafile-server.env"
url=http://127.0.0.1:18950

# Random letters and digits only: these pass through SQL and shell scripts inside the image.
random_word() { head -c 64 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | head -c 40; }

create_env() {
    [[ -f "$env_file" ]] && return
    mkdir -p "$(dirname "$env_file")"
    (
        umask 077
        for name in TEST_DB_ROOT_PASSWORD TEST_DB_PASSWORD TEST_REDIS_PASSWORD TEST_ADMIN_PASSWORD TEST_JWT_KEY; do
            printf '%s=%s\n' "$name" "$(random_word)"
        done > "$env_file"
    )
}

compose() { docker compose --env-file "$env_file" -f "$here/compose.yml" "$@"; }

case "${1:-}" in
    up)
        create_env
        compose up -d --quiet-pull
        for _ in $(seq 1 100); do
            if curl -fs -m 3 "$url/api2/ping/" >/dev/null 2>&1 && curl -fs -m 3 "$url/seafhttp/protocol-version" >/dev/null 2>&1; then
                echo "seafile-server: ready at $url"
                exit 0
            fi
            sleep 3
        done
        echo "seafile-server: did not answer within 5 minutes; see: docker logs seafile-sync-test-seafile-1" >&2
        exit 1
        ;;
    down)
        create_env
        compose down -v
        rm -f "$env_file"
        ;;
    env)
        [[ -f "$env_file" ]] || { echo "seafile-server: not started; run server.sh up" >&2; exit 1; }
        printf 'SEAFILE_TEST_URL=%s\nSEAFILE_TEST_USER=admin@example.com\n' "$url"
        sed -n 's/^TEST_ADMIN_PASSWORD=/SEAFILE_TEST_PASSWORD=/p' "$env_file"
        ;;
    *)
        echo "usage: server.sh up|down|env" >&2
        exit 2
        ;;
esac
