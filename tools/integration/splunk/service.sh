# Splunk Enterprise in its official container, for 64-bit Intel. For a new version, copy the digest of the
# tag from https://hub.docker.com/r/splunk/splunk/tags.
image=splunk/splunk:10.4.6@sha256:3d97c5bbe14248688d311dc2cef21a6a2bb859faf448421b0df2a0a214869982
# The image has almost 2 GB and configures itself at the first start.
limit=900

# The container starts only for somebody who accepts the terms of Splunk. Nobody else can do that for you.
if [ "${SUPER_SPLUNK_LICENSE:-}" != accepted ]; then
  echo "Read the Splunk General Terms at https://www.splunk.com/en_us/legal/splunk-general-terms.html." >&2
  echo "Set SUPER_SPLUNK_LICENSE=accepted if you accept them. Splunk was not started." >&2
  exit 1
fi

read -r hec api <<< "$(free_ports 2)"
container="super-splunk-$hec"
export SUPER_SPLUNK_URL="http://127.0.0.1:$hec" SUPER_SPLUNK_API="http://127.0.0.1:$api"
SUPER_SPLUNK_PASSWORD="$(python3 -c 'import secrets; print("Aa1-" + secrets.token_hex(16))')"
SUPER_SPLUNK_HEC_TOKEN="$(python3 -c 'import uuid; print(uuid.uuid4())')"
export SUPER_SPLUNK_PASSWORD SUPER_SPLUNK_HEC_TOKEN

# Both ports use plain HTTP, because they are open on the loopback interface only.
# Passwords come from the environment, so they are not visible in the list of processes.
start() {
  export SPLUNK_PASSWORD="$SUPER_SPLUNK_PASSWORD" SPLUNK_HEC_TOKEN="$SUPER_SPLUNK_HEC_TOKEN"
  exec docker run --rm --name "$container" -p "127.0.0.1:$hec:8088" -p "127.0.0.1:$api:8089" \
    -e SPLUNK_START_ARGS=--accept-license -e SPLUNK_GENERAL_TERMS=--accept-sgt-current-at-splunk-com \
    -e SPLUNK_PASSWORD -e SPLUNK_HEC_TOKEN -e SPLUNK_HEC_SSL=false -e SPLUNKD_SSL_ENABLE=false "$image"
}

# The collector can answer before the image has finished its own setup, which restarts Splunk.
ready() {
  [ "$(docker inspect -f '{{.State.Health.Status}}' "$container" 2> /dev/null)" = healthy ] &&
    curl -sf -o /dev/null --max-time 2 "$SUPER_SPLUNK_URL/services/collector/health"
}
