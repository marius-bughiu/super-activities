# RabbitMQ in its official container. For a new version, copy the digest of the tag from
# https://hub.docker.com/_/rabbitmq/tags.
image=rabbitmq:4.4.2-alpine@sha256:7238c0fb55d0f18f338b675113e8d09222a2bf9749cd3bccc74e88a8fae99151
# Includes the download of the image.
limit=300

port="$(free_ports 1)"
container="super-rabbitmq-$port"
export SUPER_RABBITMQ_PORT="$port"
SUPER_RABBITMQ_PASSWORD="$(python3 -c 'import secrets; print(secrets.token_hex(16))')"
export SUPER_RABBITMQ_PASSWORD

# The password comes from the environment, so it is not visible in the list of processes.
start() {
  export RABBITMQ_DEFAULT_PASS="$SUPER_RABBITMQ_PASSWORD"
  exec docker run --rm --name "$container" -p "127.0.0.1:$port:5672" \
    -e RABBITMQ_DEFAULT_USER=super -e RABBITMQ_DEFAULT_PASS -e RABBITMQ_DEFAULT_VHOST=super-tests "$image"
}

# A broker answers the start of an AMQP connection with a method frame. Docker accepts connections before that.
# A command inside the container runs as root and could create the Erlang cookie, which the broker cannot read then.
ready() {
  python3 -c 'import socket, sys
with socket.create_connection(("127.0.0.1", int(sys.argv[1])), 2) as client:
    client.sendall(b"AMQP\0\0\x09\x01")
    sys.exit(client.recv(1) != b"\x01")' "$port" > /dev/null 2>&1
}
