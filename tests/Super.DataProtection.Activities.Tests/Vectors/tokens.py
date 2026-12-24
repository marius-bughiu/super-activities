"""Recompute tokens.json without the C# code, from docs/token-format.md, Python's hmac and the openssl command.

Run "python3 -B tokens.py" to check the file and "python3 -B tokens.py --write" to add a case.
"""
import base64
import hashlib
import hmac
import json
from pathlib import Path
import subprocess
import sys

FILE = Path(__file__).with_name("tokens.json")
# Public test keys. Never use them for data.
FIRST = bytes(range(32))
SECOND = bytes(range(255, 223, -1))
CASES = [
    (FIRST, "k1", "", ""),
    (FIRST, "k1", "", "4111111111111111"),
    (FIRST, "k1", "crm.customer.email", "ana@example.org"),
    (FIRST, "k1", "crm.customer.phone", "ana@example.org"),
    (FIRST, "k2", "crm.customer.email", "ana@example.org"),
    (SECOND, "k1", "crm.customer.email", "ana@example.org"),
    (FIRST, "customers-2026", "ärzte/größe", "Zoë Łukasz 測試 🙂 and a value over three blocks"),
]


def hmac_sha256(key, data):
    return hmac.new(key, data, hashlib.sha256).digest()


def token(key, key_id, context, value):
    # RFC 5869 with 64 bytes of output, which are two rounds.
    prk = hmac_sha256(b"Super.DataProtection", key)
    mac_key = hmac_sha256(prk, b"sdt1" + b"\x01")
    aes_key = hmac_sha256(prk, mac_key + b"sdt1" + b"\x02")
    text = value.encode()
    pad = 16 - len(text) % 16
    text += bytes([pad]) * pad
    parts = [b"sdt1", key_id.encode(), context.encode(), text]
    iv = hmac_sha256(mac_key, b"".join(len(part).to_bytes(4, "big") + part for part in parts))[:16]
    body = subprocess.run(["openssl", "enc", "-aes-256-cbc", "-nopad", "-K", aes_key.hex(), "-iv", iv.hex()],
                          input=text, stdout=subprocess.PIPE, check=True).stdout
    return f"sdt1.{key_id}." + base64.urlsafe_b64encode(iv + body).decode().rstrip("=")


def main():
    expected = [{"key": base64.b64encode(key).decode(), "keyId": key_id, "context": context, "value": value,
                 "token": token(key, key_id, context, value)} for key, key_id, context, value in CASES]
    if "--write" in sys.argv:
        FILE.write_text(json.dumps(expected, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    elif json.loads(FILE.read_text(encoding="utf-8")) != expected:
        raise SystemExit(f"{FILE.name} differs from the documented format.")
    print(f"Checked {len(expected)} tokens")


if __name__ == "__main__":
    main()
