# Decision: format of reversible tokens

**Accepted 2026-12-23 for [DP-04](https://github.com/marius-bughiu/super-activities/issues/57).**

[Tokenize Value](data-protection.md#replace-a-value-with-a-token) encrypts a value so that equal values
give equal tokens and every change is noticed. We build this from HMAC-SHA-256, HKDF and AES-256-CBC
of .NET. No other cryptography code ships with it. This page fixes the format, gives the reasons and
lists the limits. The [cryptography inventory](security/cryptography.md) requires it.

Nobody outside this project has reviewed the design yet. The combination is not a mode that NIST
approves, and Super is not FIPS validated.

## Requirements

- The same value, key, key ID and context always give the same token, so workflows can join and search.
- A wrong key, a wrong context and a changed token are errors, and never return other text.
- It works on .NET 6 and later, on Windows and Linux, with the libraries of the operating system.
- A later format can stand next to it.

## Options

| Option | Result |
| --- | --- |
| **AES-SIV** ([RFC 5297](https://www.rfc-editor.org/rfc/rfc5297.html)) | The standard answer. .NET [has no class for it](https://learn.microsoft.com/en-us/dotnet/standard/security/cross-platform-cryptography) and none for the CMAC inside it, so we would write or import cipher code. |
| **AES-GCM or ChaCha20-Poly1305 with a fixed or derived nonce** | Two values with the same nonce [break the encryption](https://www.rfc-editor.org/rfc/rfc5116.html#section-5.1.1). A nonce derived from the value has only 96 bits, so a collision becomes likely after about 2^48 values. |
| **AES-GCM with a random nonce** | Safe, but equal values give different tokens. This is the plan for [#56](https://github.com/marius-bughiu/super-activities/issues/56). |
| **Format-preserving encryption (FF1)** | Keeps 16 digits as 16 digits. .NET has no implementation. It needs third-party code. |
| **A table of random tokens** | Leaks least, but needs a database that every robot can reach. |
| **SIV from HMAC-SHA-256 and AES-CBC** | Chosen. Rogaway and Shrimpton define SIV for any pseudorandom function and any conventional IV-based encryption. |

## Construction

The design follows [Deterministic Authenticated-Encryption](https://www.cs.ucdavis.edu/~rogaway/papers/keywrap.pdf)
by Rogaway and Shrimpton (2006). A keyed hash of all inputs becomes the IV of the encryption, and the reader
computes it again. Section 4 of the paper names CBC as one
of the modes that fit.

A token has three parts with dots between them.

```text
sdt1 . key ID . base64url(IV || ciphertext)
```

| Name | Definition |
| --- | --- |
| Key ID | 1 to 32 characters from `A-Z a-z 0-9 _ -`. `k1` if the user gives none. |
| Context | UTF-8 text of the user. Empty if the user gives none. It is not in the token. |
| Value | UTF-8 text without normalization. Half of a surrogate pair is an error. |
| `base64url` | [RFC 4648, section 5](https://www.rfc-editor.org/rfc/rfc4648.html#section-5) without `=` |

**Derive the keys.** Use [HKDF](https://www.rfc-editor.org/rfc/rfc5869.html) with SHA-256, the 32 bytes of the user's key,
the salt `Super.DataProtection`, the info `sdt1` and 64 bytes of output, all in ASCII. The first 32 bytes are
the MAC key, the last 32 bytes the AES key.

**Create a token.**

1. Pad the value with 1 to 16 bytes up to a multiple of 16. Each padding byte holds their number, as
   in [PKCS #7](https://www.rfc-editor.org/rfc/rfc5652.html#section-6.3).
2. Write four parts one after the other: `sdt1`, the key ID, the context and the padded value.
   Put the length of each part in front of it, as four bytes with the highest first.
3. Compute HMAC-SHA-256 of that with the MAC key. The first 16 bytes are the IV.
4. Encrypt the padded value with AES-256-CBC, the AES key and this IV, without more padding.

**Restore a value.**

1. Text that does not start with `sdt1.` is not a token. That is the only separate error.
2. Decode the body. Accept only the one spelling that step 4 would write, with at least two blocks.
3. Decrypt without looking at the padding.
4. Compute the IV again from the decrypted bytes and compare it
   [in constant time](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.cryptographicoperations.fixedtimeequals).
   Only then remove the padding.

Every failure after the prefix gives the same exception with the same text.

### Why each detail is there

- **Padding comes first.** The proof assumes that the ciphertext is as long as its input. The hash also
  covers the padding, so a reader checks it before use and cannot serve as a padding oracle.
- **Length prefixes** stop text from moving between the key ID, the context and the value.
- **HKDF** separates both keys from each other. It also separates them from Hash for Join, which
  uses the user's key directly. We still recommend one credential for each purpose.
- **The prefix is part of the hash and of the key derivation.** A token cannot pass as another version.

## Security limits

These follow from the design. [Google's Tink](https://developers.google.com/tink/deterministic-aead) warns about the first two
for its own deterministic encryption, and recommends random encryption where equality is not needed.

- **Equality is visible.** Equal values under one key, key ID and context give equal tokens. Frequent
  values can be guessed from their count. Someone who can have values of their own tokenized can
  compare the results.
- **Length is visible** in steps of 16 bytes.
- **The key ID is visible.** The context is not, but it is no secret either.
- **The format is not preserved.** A token has 6 characters plus the key ID and at least 43 more.
- **Forgery.** Each guess succeeds with a probability of about 2^-128.
- **Amount of data.** The security of CBC falls with the square of the number of encrypted blocks.
  With 2^47 blocks under one key, which is 2 PiB, an attacker's advantage from this stays below 2^-32. Collisions of the
  128-bit IV stay as unlikely up to 2^48 tokens. Orchestrator will not reach either number.
- **No time limit.** An old token can replace a newer one with the same context. Add your own date if
  that matters.
- **A stolen key opens every token.** There is no forward secrecy and no rotation. #56 covers rotation.

## Keys

A key is the Base64 text of exactly 32 bytes. There is no password mode, because a password hash with a
fixed salt would hide a weak key. Two checks catch common mistakes:

- fewer than 16 different byte values, as with zeros or a repeated text
- only printable ASCII bytes, as with the Base64 of a password

A random key fails one of them with a probability of about 2 in 10^14.

## Test vectors

[tokens.json](../tests/Super.DataProtection.Activities.Tests/Vectors/tokens.json) lists keys, inputs and tokens.
[tokens.py](../tests/Super.DataProtection.Activities.Tests/Vectors/tokens.py) computes them without the C# code,
from Python's `hmac` and the `openssl` command. The C# tests compare both directions on every
test system.

```sh
python3 -B tests/Super.DataProtection.Activities.Tests/Vectors/tokens.py
```

The steps between, for the key `00 01 02 ... 1f`, the key ID `k1`, the context `crm.customer.email` and the
value `ana@example.org`, in hexadecimal:

```text
MAC key      99d2deda1decc68d107870cea82bf12573df70f96052a506c5db6793746affe1
AES key      d06567edd691c150dabd88abe438c4a3c035ba97dd6bb6e6f7dc37b5a667f4be
padded value 616e61406578616d706c652e6f726701
HMAC input   0000000473647431000000026b310000001263726d2e637573746f6d65722e65
             6d61696c00000010616e61406578616d706c652e6f726701
IV           5d7152164b4b8ac206c49a0d2a8c93ae
ciphertext   771e3555c8b0be46e043e8deb12bd307
token        sdt1.k1.XXFSFktLisIGxJoNKoyTrnceNVXIsL5G4EPo3rEr0wc
```

There are no published vectors for this combination. RFC 5297 has vectors for AES-SIV, which uses
another MAC and another mode. A test checks HKDF against
[RFC 5869](https://www.rfc-editor.org/rfc/rfc5869.html#appendix-A.1).

## Other formats

| Prefix | Use |
| --- | --- |
| `sdt1.` | This format. It never changes, because stored tokens depend on it. |
| `sdt2.` and higher | Later versions of deterministic tokens |
| `sde1.` and higher | Reserved for the envelope encryption of [#56](https://github.com/marius-bughiu/super-activities/issues/56) |

Detokenize Value rejects every prefix except its own. A new version keeps reading the old one.
