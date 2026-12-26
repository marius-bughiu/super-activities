# One Apache Kafka broker in its official container. For a new version, copy the digest of the tag from
# https://hub.docker.com/r/apache/kafka/tags.
image=apache/kafka:4.4.0@sha256:833b867a9585a141da455dc2b57431c65cbccb27f11c91f694444cca9f777e0f
# Includes the download of the image.
limit=300

port="$(free_ports 1)"
container="super-kafka-$port"
export SUPER_KAFKA_SERVERS="127.0.0.1:$port"

# These are the settings for one node from the image's own page. The broker tells its clients the address where
# it is reachable, so it uses the same port inside and outside the container.
start() {
  exec docker run --rm --name "$container" -p "127.0.0.1:$port:$port" \
    -e KAFKA_NODE_ID=1 -e KAFKA_PROCESS_ROLES=broker,controller \
    -e "KAFKA_LISTENERS=PLAINTEXT://:$port,CONTROLLER://:9093" \
    -e "KAFKA_ADVERTISED_LISTENERS=PLAINTEXT://127.0.0.1:$port" \
    -e KAFKA_CONTROLLER_LISTENER_NAMES=CONTROLLER -e KAFKA_CONTROLLER_QUORUM_VOTERS=1@localhost:9093 \
    -e KAFKA_LISTENER_SECURITY_PROTOCOL_MAP=CONTROLLER:PLAINTEXT,PLAINTEXT:PLAINTEXT \
    -e KAFKA_OFFSETS_TOPIC_REPLICATION_FACTOR=1 -e KAFKA_TRANSACTION_STATE_LOG_REPLICATION_FACTOR=1 \
    -e KAFKA_TRANSACTION_STATE_LOG_MIN_ISR=1 "$image"
}

ready() {
  docker exec "$container" /opt/kafka/bin/kafka-broker-api-versions.sh --bootstrap-server "$SUPER_KAFKA_SERVERS" \
    > /dev/null 2>&1
}
