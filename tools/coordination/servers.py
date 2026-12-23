#!/usr/bin/env python3
"""Start a Redis server and the Azure Storage emulator in Docker for the backend tests.

Prints one NAME=value line per test variable. Run `export $(python3 -B tools/coordination/servers.py)` before
the tests and `docker rm --force super-redis super-azurite` after them. The ports are open on this machine
only and the credentials are random. See docs/coordination-stores.md.
"""
import argparse
import base64
import hashlib
import hmac
import secrets
import socket
import subprocess
import time
import urllib.parse
import urllib.request

# Valkey and Redis 7.2 have the BSD license, later Redis versions do not. Azurite has the MIT license.
REDIS = {
    "valkey": "valkey/valkey:8.1@sha256:77155c89fcd7fd7a2c129f308630ca0807dc152b913897c7b03e5cfc29197dc0",
    "redis": "redis:7.2@sha256:6a8e28edea75d4d5e9c98447447cc6c69f5ddb451f79177b10d76e877a6bdee5",
}
AZURITE = "mcr.microsoft.com/azure-storage/azurite:3.38.0@sha256:c26024d62bf4a5b88a40968afd217234c00e1fc9a4790dc6105d1ca7979f6eec"
ACCOUNT = "supertests"


def account_token(account, key, expiry):
    """Return a token that can create one container, create its blobs and lease them."""
    fields = {"sp": "w", "ss": "b", "srt": "co", "se": expiry, "sv": "2025-05-05"}
    # The empty lines are the start time, the IP range, the protocol, the encryption scope and the end of the text.
    text = "\n".join([account, fields["sp"], fields["ss"], fields["srt"], "", fields["se"], "", "", fields["sv"], "", ""])
    signature = hmac.new(base64.b64decode(key), text.encode(), hashlib.sha256).digest()
    return urllib.parse.urlencode({**fields, "sig": base64.b64encode(signature).decode()})


def start(name, port, *arguments):
    subprocess.run(["docker", "run", "--detach", "--name", name, "--publish", f"127.0.0.1:{port}:{port}", *arguments],
                   check=True, stdout=subprocess.DEVNULL)


def wait(ready):
    """Repeat a check until the server answers. Docker opens the port before the server listens."""
    end = time.monotonic() + 60
    while True:
        try:
            return ready()
        except OSError:
            if time.monotonic() > end:
                raise
            time.sleep(0.5)


def ping():
    with socket.create_connection(("127.0.0.1", 6379), timeout=5) as connection:
        connection.sendall(b"PING\r\n")
        # The server is ready when it answers, even though it asks for the password.
        if not connection.recv(64):
            raise ConnectionError("Redis is not ready.")


def put(url):
    request = urllib.request.Request(url, method="PUT", headers={"x-ms-version": "2021-12-02"})
    urllib.request.urlopen(request, timeout=5).close()


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("redis", nargs="?", choices=REDIS, default="valkey", help="server for the Redis tests")
    image = REDIS[parser.parse_args().redis]

    password = secrets.token_hex(16)
    start("super-redis", 6379, image, "--requirepass", password)
    wait(ping)
    print(f"SUPER_COORDINATION_REDIS=127.0.0.1:6379,password={password}")

    key = base64.b64encode(secrets.token_bytes(32)).decode()
    start("super-azurite", 10000, "--env", f"AZURITE_ACCOUNTS={ACCOUNT}:{key}", AZURITE, "azurite-blob", "--blobHost", "0.0.0.0")
    token = account_token(ACCOUNT, key, time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(time.time() + 86400)))
    container = f"http://127.0.0.1:10000/{ACCOUNT}/locks"
    wait(lambda: put(f"{container}?restype=container&{token}"))
    print(f"SUPER_COORDINATION_AZUREBLOB={container}?{token}")


if __name__ == "__main__":
    main()
