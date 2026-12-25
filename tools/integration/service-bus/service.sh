# Microsoft's emulator for Azure Service Bus with the SQL Server that it needs. README.md says how to get the
# digest of a new version.
image=mcr.microsoft.com/azure-messaging/servicebus-emulator:2.0.1@sha256:5a96d893b245031740f7d46e0fe5ff282d24b78c4b7d761dd57590f3f010a9b3
database=mcr.microsoft.com/mssql/server:2022-CU28-GDR1-ubuntu-22.04@sha256:aa8b3d8c1fcfbc2613c30c9f47df4cdb83cca7d1af3793809be23d9268dc8aff
# Includes the download of both images and the start of the database.
limit=600

# The containers start only for somebody who accepts the terms of Microsoft. Nobody else can do that for you.
if [ "${SUPER_SERVICE_BUS_EMULATOR_LICENSE:-}" != accepted ]; then
  echo "Read the terms of the Service Bus emulator at" >&2
  echo "https://github.com/Azure/azure-service-bus-emulator-installer/blob/main/EMULATOR_EULA.txt" >&2
  echo "and the terms of SQL Server at https://go.microsoft.com/fwlink/?LinkId=746388." >&2
  echo "Set SUPER_SERVICE_BUS_EMULATOR_LICENSE=accepted if you accept both. The emulator was not started." >&2
  exit 1
fi

health="$(free_ports 1)"
container="super-service-bus-$health"
export SUPER_SERVICE_BUS_EMULATOR=localhost
password="$(python3 -c 'import secrets; print("Aa1-" + secrets.token_hex(16))')"

# Clients look for the emulator on the standard port, so only the other port is free to choose. The start fails if
# another program uses 5672. The password comes from the environment, so it is not visible in the list of processes.
start() {
  export MSSQL_SA_PASSWORD="$password"
  trap 'docker logs --tail 50 "$container-sql"; docker rm --force "$container" "$container-sql"; docker network rm "$container"' EXIT
  trap 'exit 1' TERM
  docker network create "$container"
  docker run --detach --name "$container-sql" --network "$container" -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD "$database"
  docker run --name "$container" --network "$container" -p 127.0.0.1:5672:5672 -p "127.0.0.1:$health:5300" \
    -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD -e "SQL_SERVER=$container-sql" \
    -v "$service/emulator.json:/ServiceBus_Emulator/ConfigFiles/Config.json:ro" "$image" &
  wait "$!"
}

ready() {
  curl -sf -o /dev/null --max-time 2 "http://127.0.0.1:$health/health"
}
