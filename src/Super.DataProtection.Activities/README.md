![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.DataProtection.Activities

Remove personal and secret data from text before you store, send or log it. All activities run
on the Robot, contact no server and work in Windows and cross-platform projects without Super
Initialize.

| Activity | Result |
| --- | --- |
| **Redact Text** | The text without card numbers, IBANs, email addresses, tokens and keys, with the position of each finding |
| **Mask Value** | A card number, email address, phone number or other value with only a few readable characters |
| **Tokenize Value** | An encrypted token that you can store in place of the value |
| **Detokenize Value** | The original value of a token, for a workflow with the right key |
| **Hash for Join** | The same keyed hash that Super writes to telemetry, so you can find the records of a value |

## Replace a value with a token

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the
   Studio designer dependency and install this package.
2. Create a key with `openssl rand -base64 32` and save it as the password of an Orchestrator
   Credential asset.
3. Read the asset with [Get Credential](https://docs.uipath.com/activities/other/latest/workflow/get-robot-credential)
   and add **Tokenize Value**. Bind **Key** to the password.
4. Set **Context** to the place where the value belongs, such as `customer.email`.
5. Name the step `Private: Tokenize address`, so that the Robot keeps its inputs out of Verbose logs.

**Detokenize Value** needs the same key and context. A wrong key, a wrong context and a changed
token all raise the same `CryptographicException`.

## Know the limits

- The detectors do not find names, postal addresses or phone numbers in text. Use a model-based
  service such as [UiPath PII Filtering](https://docs.uipath.com/activities/other/latest/integration-service/uipath-uipath-airdk-pii-filtering)
  for those.
- Equal values give equal tokens and equal hashes. Someone who sees many of them learns which
  records belong together, and a token shows the approximate length of its value.
- A token is longer than its value and has another format. It does not fit into a field that
  accepts only card numbers.
- Redact Text replaces a text it cannot check with `[redacted]`. This happens with more than
  1,000,000 characters or more than 256 candidates. The finding then has the type `limit`.
- If you lose the key, nobody can restore the values.
- The package uses the cryptography of .NET. It is not FIPS validated.

The [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/data-protection.md) explains
keys, detectors, logging and how these activities compare with those of UiPath. The
[token format](https://github.com/marius-bughiu/super-activities/blob/main/docs/token-format.md) documents
the encryption with its security limits. Runs on a licensed Robot and in Studio are
[still open](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#check-the-data-protection-activities).

## Package reference

Open `content/docs/overview.md` in the package for the reference of each activity. Studio
versions that mirror package docs also expose this file at
`.local/docs/packages/M.Super.DataProtection.Activities/overview.md`.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.DataProtection.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.DataProtection.Activities.dll` against the release workflow and commit.
