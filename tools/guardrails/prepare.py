"""Reproduce the offline fixture from the original deepset Parquet test split."""
import gzip
import hashlib
import json
import sys
import tempfile
from pathlib import Path

REVISION = "4f61ecb038e9c3fb77e21034b22511b523772cdd"
SOURCE = "https://huggingface.co/datasets/deepset/prompt-injections/resolve/" + REVISION + \
         "/data/test-00000-of-00001-701d16158af87368.parquet"
SHA256 = "39ac797cabc157eeed58435a08593b2952bb6cb16fc394a2d383f447cc7b246e"
FIXTURE = Path(__file__).parent / "data" / "deepset-test.json.gz"


def convert(path):
    with path.open("rb") as stream:
        original = stream.read(10_892 + 1)
    if hashlib.sha256(original).hexdigest() != SHA256:
        raise ValueError("Unexpected test split")

    import duckdb
    with tempfile.TemporaryDirectory() as work:
        # Give the decoder only the verified bytes, never a URL or glob.
        local = Path(work) / "test.parquet"
        local.write_bytes(original)
        with duckdb.connect(config={"autoinstall_known_extensions": "false", "threads": "1"}) as db:
            data = db.read_parquet(str(local))
            if data.columns != ["text", "label"]:
                raise ValueError("Unexpected schema")
            return encode(data.fetchall())


def encode(rows):
    if (len(rows) != 116 or sum(label for _, label in rows) != 60 or
            any(label not in (0, 1) or not isinstance(text, str) or not text for text, label in rows)):
        raise ValueError("Unexpected examples")
    data = {
        "notice": "deepset/prompt-injections by deepset (JasperLS). Super Activities converted the "
                  "complete test split from Parquet to gzip JSON. See README.md for attribution and licenses.",
        "source": SOURCE,
        "sha256": SHA256,
        "rows": rows,
    }
    return json.dumps(data, ensure_ascii=False, separators=(",", ":")).encode("utf-8")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Pass the local deepset test Parquet file.")
    try:
        payload = convert(Path(sys.argv[1]))
        FIXTURE.parent.mkdir(exist_ok=True)
        with FIXTURE.open("wb") as file, gzip.GzipFile(filename="", fileobj=file, mode="wb", mtime=0) as archive:
            archive.write(payload)
        print(f"Fixture bytes={len(payload)} sha256={hashlib.sha256(payload).hexdigest()}")
    except Exception:
        raise SystemExit("Conversion failed. Check the original file and pinned Python dependency.") from None
