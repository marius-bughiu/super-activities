#!/usr/bin/env bash
# Run a command while a pinned service is available on this machine, then stop the service.
#   bash tools/integration/run.sh <service> <command...>
# README.md describes the services and how to add one.
set -euo pipefail

service="$(cd "$(dirname "$0")" && pwd)/$1"
shift
work="$(mktemp -d)"
download="$work/download"
url="" pid="" limit=60

finish() {
  local status=$?
  if [ -n "$pid" ]; then
    kill "$pid" 2> /dev/null || true
    wait "$pid" 2> /dev/null || true
  fi
  if [ "$status" -ne 0 ] && [ -f "$work/service.log" ]; then
    echo "--- log of $(basename "$service")"
    cat "$work/service.log"
  fi
  rm -rf "$work"
  exit "$status"
}
trap finish EXIT

# Print unused loopback ports. With a fixed one the readiness check could reach another program.
free_ports() {
  python3 -c 'import socket, sys
sockets = [socket.create_server(("127.0.0.1", 0)) for _ in range(int(sys.argv[1]))]
print(*(item.getsockname()[1] for item in sockets))' "$1"
}

# Defines start and ready, and exports the variables that the tests read. It can allow more seconds in limit.
. "$service/service.sh"

if [ -n "$url" ]; then
  curl -sSfL --retry 3 -o "$download" "$url"
  echo "${sha256:?}  $download" | sha256sum -c -
fi

start > "$work/service.log" 2>&1 &
pid=$!
deadline=$((SECONDS + limit))
while true; do
  answered=false
  if ready; then answered=true; fi
  if ! kill -0 "$pid" 2> /dev/null; then
    echo "The service stopped before it was ready." >&2
    exit 1
  fi
  if [ "$answered" = true ]; then break; fi
  if [ "$SECONDS" -ge "$deadline" ]; then
    echo "The service was not ready within $limit seconds." >&2
    exit 1
  fi
  sleep 0.5
done

"$@"
