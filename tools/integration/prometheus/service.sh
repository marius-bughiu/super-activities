# Prometheus for 64-bit Intel Linux. For a new version, copy the checksum from sha256sums.txt on its release page.
version=3.17.0
url="https://github.com/prometheus/prometheus/releases/download/v$version/prometheus-$version.linux-amd64.tar.gz"
sha256=9a73a05033c76ccec9dba2285eabdd897d347186908fa79417356f915fdb9427

SUPER_PROMETHEUS_PORT="$(free_ports 1)"
export SUPER_PROMETHEUS_PORT

# Without a feature flag, because the exporter must work with a default installation.
start() {
  tar -xzf "$download" -C "$work" --strip-components=1
  exec "$work/prometheus" --config.file="$service/prometheus.yml" --storage.tsdb.path="$work/data" \
    --web.listen-address="127.0.0.1:$SUPER_PROMETHEUS_PORT" --web.enable-otlp-receiver
}

ready() {
  curl -sf -o /dev/null --max-time 2 "http://127.0.0.1:$SUPER_PROMETHEUS_PORT/-/ready"
}
