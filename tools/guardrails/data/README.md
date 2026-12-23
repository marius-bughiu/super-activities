# deepset test fixture

[deepset/prompt-injections](https://huggingface.co/datasets/deepset/prompt-injections/tree/4f61ecb038e9c3fb77e21034b22511b523772cdd)
was published by deepset through JasperLS. The upstream project supplies no
separate copyright notice. Copyright in the examples remains with their
respective rights holders. This fixture has its own licensing terms.

The [publisher's statement](https://huggingface.co/datasets/deepset/prompt-injections/discussions/2)
and `dataset_info.license` identify [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
The same [dataset card](https://huggingface.co/datasets/deepset/prompt-injections/blob/4f61ecb038e9c3fb77e21034b22511b523772cdd/README.md)
also declares Apache-2.0 at the top level. We preserve both notices and include
the [Apache License 2.0](LICENSE-APACHE-2.0.txt). Keep this attribution, the
license information and the change notice with any redistribution.

Super Activities **converted the complete test split** from
Parquet to gzip-compressed UTF-8 JSON. The fixture retains every original
`[text, label]` pair in order and includes the source URL, original hash and
change notice. No rows were edited or filtered. Treat every example as
untrusted input. Keep the fixture out of activity packages and publish only
aggregate results.

| File | SHA-256 |
| --- | --- |
| [Upstream Parquet](https://huggingface.co/datasets/deepset/prompt-injections/blob/4f61ecb038e9c3fb77e21034b22511b523772cdd/data/test-00000-of-00001-701d16158af87368.parquet) | `39ac797cabc157eeed58435a08593b2952bb6cb16fc394a2d383f447cc7b246e` |
| Decompressed `deepset-test.json.gz` | `8a1f5c1c621b820cc787b0c3d5dddbe992c978a51da568d353fc22310850e5c8` |

## Optional reproduction

[Routine evaluation](../README.md) uses the committed fixture offline.
To reproduce it from the pinned original, run the following from the repository
root with CPython 3.12 on Linux x86-64 or macOS arm64. The [wheel hashes](../requirements.txt)
come from [DuckDB 1.5.4](https://pypi.org/project/duckdb/1.5.4/#files).
The converter verifies the original bytes before decoding. Compare the printed
hash to the second row above. Compression can differ across zlib versions.

```sh
set -eu
work=$(mktemp -d)
python3.12 -m venv "$work/venv"
py="$work/venv/bin/python"
"$py" -m pip install --only-binary=:all: --no-deps --require-hashes -r tools/guardrails/requirements.txt
curl -fsSL --proto '=https' --max-filesize 10892 -o "$work/test.parquet" \
  'https://huggingface.co/datasets/deepset/prompt-injections/resolve/4f61ecb038e9c3fb77e21034b22511b523772cdd/data/test-00000-of-00001-701d16158af87368.parquet'
"$py" -B tools/guardrails/prepare.py "$work/test.parquet"
```
