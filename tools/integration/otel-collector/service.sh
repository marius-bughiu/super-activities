# The core OpenTelemetry Collector for 64-bit Intel Linux. For a new version, copy the checksum
# from the .sha256 file beside the archive on its release page.
version=0.167.0
url="https://github.com/open-telemetry/opentelemetry-collector-releases/releases/download/v$version/otelcol_${version}_linux_amd64.tar.gz"
sha256=e8a6ff7207221f7db70772c3eb9fdacee8d90153c8809fb34cfc2bf3037b02b2

export SUPER_COLLECTOR_OUTPUT="$work/traces.json"
read -r SUPER_COLLECTOR_PORT SUPER_COLLECTOR_HEALTH_PORT <<< "$(free_ports 2)"
export SUPER_COLLECTOR_PORT SUPER_COLLECTOR_HEALTH_PORT

start() {
  tar -xzf "$download" -C "$work"
  exec "$work/otelcol" --config "$service/config.yaml"
}

# The health check answers with an error until every receiver has started.
ready() {
  curl -sf -o /dev/null --max-time 2 "http://127.0.0.1:$SUPER_COLLECTOR_HEALTH_PORT/"
}
