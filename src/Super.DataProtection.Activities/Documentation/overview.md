Use these activities to remove personal and secret data from text before you store, send or log
it. They run on the Robot, contact no server and work in Windows and cross-platform projects
without Super Initialize. Verification on a live Robot and in Studio is pending.

## Choose an activity

- [Redact Text](activities/RedactText.md) finds sensitive values inside a longer text.
- [Mask Value](activities/MaskValue.md) hides most characters of one known value.
- [Tokenize Value](activities/TokenizeValue.md) replaces a value that a later step still needs, and
  [Detokenize Value](activities/DetokenizeValue.md) restores it.
- [Hash for Join](activities/HashForJoin.md) replaces a value that you only need to compare.

## Provide a key

Tokens and hashes need the Base64 text of 32 random bytes. Create it with
`openssl rand -base64 32` and save it as the password of an Orchestrator Credential asset. Read it
with **Get Credential** and bind the `SecureString` password to **Key**. The activities refuse a
password, a shorter key and a key with an obvious pattern.

Use one credential for tokens and another one for hashes. Keep a copy in your password vault.
Without the key nobody can restore a token.

## Keep values out of the logs

The activities write nothing to the job log, and their errors do not contain inputs. Super's
telemetry never captures their arguments. The Robot itself can record arguments at the
Verbose level. Start the names of these steps with `Private:` as in the examples, and keep
variables with the original value out of other logged steps.

## Handle errors

| Exception | Meaning |
| --- | --- |
| `ArgumentException` | An input is missing or not usable. The message names the property. |
| `FormatException` | Detokenize Value received text that is not a token. |
| `CryptographicException` | The key or the context is wrong, or the token was changed. |

The [online guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/data-protection.md)
lists the detectors and limits, and compares the package with UiPath's own activities.
