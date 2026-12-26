# M.Super.DataProtection.Activities

Activities that [redact, mask and replace](../data-protection.md) sensitive values inside the job.

## Destinations

None. The package has no network code and uses no model or cloud service.

## Data

It reads the text and values of its inputs and returns the changed ones. It writes nothing to the Robot log, and its errors
never contain the value. Super's [argument capture](../telemetry-capture.md) skips these activities.

What the results still reveal:

- **Redact Text** finds known patterns and can miss personal data. If the text is too long to check, it returns only `[redacted]` and the finding `limit`.
- **Mask Value** keeps the characters that the author chose to show.
- **Tokenize Value** and **Hash for Join** give the same result for the same value and key. Someone who sees two results knows
  whether the values are equal. A token also shows roughly how long the value is.

## Local files

None.

## Secrets

The **Key** is a `SecureString` with the Base64 text of 32 random bytes. Keep it in a credential asset. Everybody with the key can
turn a token back into its value and can test guesses against a hash. A lost key makes tokens unreadable.

## Permissions

None beyond those of the job. The workflow needs access to the credential asset with the key.

## Cryptography

AES in CBC mode with HMAC-SHA-256 for tokens. HKDF with SHA-256 derives both keys. HMAC-SHA-256 also makes the hashes for joins. The
[token format](../token-format.md) describes each step.

## When it fails

It fails closed. A missing or short key, a changed token or a value that cannot be processed raises an error. Text that
cannot be filtered completely becomes `[redacted]`. The activities keep working with `SUPER_DISABLED=true`.
