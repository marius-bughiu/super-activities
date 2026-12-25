# Protect personal data in a workflow

Use [M.Super.DataProtection.Activities](../src/Super.DataProtection.Activities/README.md) before a
step that stores, sends or logs personal or secret data. The activities run on the Robot and
contact no server. They work in Windows and cross-platform projects without Super Initialize.

| You want to | Use |
| --- | --- |
| Clean a comment, an email text or a prompt | **Redact Text** |
| Show a person enough of one value to recognize it | **Mask Value** |
| Store a value that another workflow must read later | **Tokenize Value** and **Detokenize Value** |
| Find or join records by a value without storing it | **Hash for Join** |

The [sample](../samples/data-protection/README.md) uses all five. This package handles the data of your workflow.
Super's telemetry has its own [redaction policy](redaction-policy.md). Runs on a licensed Robot and
in Studio are [still open](robot-compatibility.md#check-the-data-protection-activities).

## Create a key

Tokenize Value, Detokenize Value and Hash for Join need a key. It is the Base64 text of 32 random
bytes. Create it on a trusted machine, not inside a workflow.

```sh
openssl rand -base64 32
```

```powershell
$bytes = [byte[]]::new(32)
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
[Convert]::ToBase64String($bytes)
```

1. Save the text as the password of an Orchestrator **Credential** asset. The user name is free, so
   you can store the key ID there.
2. Limit the asset to the folder of the processes that need it.
3. Keep a copy in your password vault. Without the key nobody can restore a token.
4. Read it with [Get Credential](https://docs.uipath.com/activities/other/latest/workflow/get-robot-credential)
   and bind the `SecureString` password to **Key**.

Use one key for tokens and another one for hashes. Many jobs may need to create hashes, but only a
few should be able to restore values.

The activities refuse text that is not 32 bytes of Base64. They also refuse keys that are easy to
guess, such as repeated bytes or the Base64 of a password. This check cannot measure
randomness, so always generate the key.

## Redact a text

**Redact Text** replaces each finding with `[redacted]`. A card number keeps its first six and last
four digits. The activity uses the [same detectors](redaction-policy.md#check-what-ran) as Super's
telemetry. A [test](../tests/Super.DataProtection.Activities.Tests/RedactTests.cs) compares both
results for plain text and for JSON.

- **Detectors** selects the built-in ones to use, for example `{"card", "email"}`. Blank means all of them.
- **Patterns** adds up to eight regular expressions, such as `{"CUSTOMER-[0-9]{6}"}`. Set **Detectors** to an
  empty array to use only these.
- **Findings** lists the type, offset and length of each finding in the original text. It never
  contains the value, so you can log it or count it.

The detectors look for formats, not for meaning. They miss names, postal addresses and phone
numbers in a text, and values with a typing error. Check the result on your own data.

A finding of the type `limit` means that the activity could not check the text. The result is then only
`[redacted]`, and no error is raised. Look for `limit` in **Findings** before you store the result.

```text
Array.Exists(findings, Function(f) f.Type = "limit")
```

The usual causes are more than 1,000,000 characters or more than 256 candidates. Telemetry also gives up after
50 ms in one search and one second in one value. Redact Text allows five seconds for each search and 30 seconds
for the whole text, so a busy computer does not change the result of an ordinary text. A pattern of your own can
still run into these limits.

### Clean a JSON text

JSON can hide a value from a plain search. It may write `ana@example.org` as `ana\u0040example.org`. If the
text is one JSON document, Redact Text checks each name, string, number and comment without
these escapes, also in JSON inside a string, up to five levels deep. It withholds a deeper level. The result
is still valid JSON.

- **Property names do not count.** Telemetry hides the value of a name such as `password` or
  `orderKey`. Redact Text leaves `{"password":"hunter2"}` as it is, because in your data most of these names
  belong to ordinary values. Remove such fields with your own step.
- **A number with a finding becomes a string**, such as `"411111******1111"`. The same applies if a pattern
  matches `true`, `false` or `null`.
- **Patterns** see each value without its quotes and escapes, and then the whole text once more. For JSON inside a
  string this happens at each level. A match can cover several names and values. Each of them is then hidden by
  itself, so the quotes and commas between them stay.
- **Several documents in one text**, or a document that was cut off, are searched as plain text. If there
  is an escape such as `\u0040`, the result is only `[redacted]`. Pass one document at a time.

## Mask a value

**Mask Value** expects one value without other text. A value that does not fit the selected format
becomes `[redacted]`. The [activity page](../src/Super.DataProtection.Activities/Documentation/activities/MaskValue.md)
shows an example for each format. A mask cannot be turned back.

## Replace a value with a token

**Tokenize Value** encrypts the value into text such as `sdt1.k1.XXFSFktL...`. **Detokenize Value** needs
the same **Key** and **Context**. If one is wrong or the token was changed, it throws a
`CryptographicException` and returns nothing. The message is the same in all these cases.

- **Context** ties the token to its place. Use a fixed name such as `customer.email`. A token
  that someone copies into another field cannot be restored there. The context is not secret and
  is not in the token.
- **Key ID** is a public name for the key and is part of the token. After a key change you can see
  which old key a token needs. Super does not replace keys or old tokens for you.
- **Equal values give equal tokens**, as long as key, key ID and context stay the same. This lets
  you search and join. It also shows an outsider which records share a value and how often it
  occurs. Do not tokenize a value with few possible answers, such as yes or no.
- **The length leaks** in steps of 16 bytes.
- **The format changes.** A token for a card number has 72 characters with the key ID `k1`. It
  does not fit into a field for card numbers.
- **Case matters.** Many databases and Excel compare text without case by default. Use a
  case-sensitive column.

The [decision record](token-format.md) explains the encryption and its limits.

[#56](https://github.com/marius-bughiu/super-activities/issues/56) plans a second format with keys
from a key management service and key rotation. Its tokens will start with `sde`, so both can live
in the same system.

## Create a join key

**Hash for Join** returns `[hmac:...]` with 64 hexadecimal digits. This is exactly what telemetry
contains in the [`hmac` mode](redaction-policy.md#bind-an-hmac-credential) for the same characters and
the same key, on Windows and on Linux.

To find the telemetry of a customer, bind **Key** to the asset of **Redaction credential asset** and
hash the value as it appeared in the captured text. Telemetry hashes only the part that the
detector found, including its spaces and case. In JSON it hashes the value without escapes. In data that you control, first write all values the
same way, for example with `Trim` and lower case.

Skip blank values. An empty text has a hash too, so blank records would join with each other.
Someone with the key can test guesses. Treat hashes of phone numbers or birth dates as personal data.

## Keep values out of the logs

The activities write nothing to the job log. Their errors name the property and never contain a
value. Super's own telemetry skips their arguments, even with argument capture on.

The Robot is separate. At the Verbose level it can record the arguments of any activity.
[UiPath describes](https://docs.uipath.com/studio/standalone/2026.10/user-guide/protecting-sensitive-information)
how to prevent that:

- Start the step name with `Private:`, as the sample does. The `excludedLoggedData` list in `project.json`
  contains `Private:*` by default.
- Or select **Private** in the properties of the activity. Cross-platform projects do not have this option.

Protect the neighbors too. An **Assign** with the original value or a **Log Message** still shows
it. Whether these settings cover the five activities on a real Robot is one of the
[open checks](robot-compatibility.md#check-the-data-protection-activities).

Text in .NET stays in memory until it is cleaned up. The activities clear their copies of the key and
of the encrypted data, but not the text variables of your workflow.

## Compare with UiPath

This comparison is from December 2026 and uses UiPath's documentation and, for Hash Text, its public
source. We did not run the UiPath features.

| | This package | [PII Filtering](https://docs.uipath.com/activities/other/latest/integration-service/uipath-uipath-airdk-pii-filtering) | [AI Trust Layer PII masking](https://docs.uipath.com/automation-cloud/automation-cloud/latest/admin-guide/pii-masking) | [Cryptography activities](https://docs.uipath.com/activities/other/latest/developer/about-the-cryptography-activities-pack) |
| --- | --- | --- | --- | --- |
| Purpose | Clean or replace data in a workflow | Find and redact personal data in a text | Protect prompts of UiPath's AI products | Encrypt and hash text and files |
| Names, addresses and other free text | No | Yes, with a model | Yes, with a model | No detection |
| Where it runs | On the Robot, offline | In the cloud, through an Integration Service connection | In the cloud, for prompts to a model | On the Robot |
| Restore the value | With Detokenize Value | Not documented | Automatically in the answer of the model | With the decrypt activities |
| Equal input gives equal output | Tokens and hashes | Not documented | Not documented | Hashes |
| Needs | A key for tokens and hashes | An Integration Service connection | Certain license plans. At most 200 requests with personal data per tenant and minute | A key |

- Choose **PII Filtering** for names and addresses in free text, if the text may leave the Robot. You can
  run Redact Text first to remove secrets.
- Choose the **AI Trust Layer** for UiPath agents and GenAI activities. An administrator turns it on.
  It does not cover text that your workflow sends elsewhere.
- Choose the **Cryptography** package to encrypt files, to use PGP or to exchange encrypted data with
  another system. Its AES-GCM encryption also protects against changes.
- Choose **this package** for data that must stay on the Robot, for tokens that you can search and
  for the positions of findings.

### Why there is a separate hash activity

UiPath's [Hash Text](https://docs.uipath.com/activities/other/latest/developer/keyed-hash-text) supports
HMAC-SHA-256, but it takes the key as text and has no input for a Base64 key. Its page does not document how
the text becomes bytes or what the result looks like. We therefore read
[UiPath's public source](https://github.com/UiPath/Community.Activities/blob/c21a2727073d191354bbb804c6067b1c83546e43/Activities/Cryptography/UiPath.Cryptography.Activities/KeyedHashText.cs)
as of July 2026.

- One **Encoding** turns both the key and the value into bytes. The default is UTF-8. Most keys of 32 random
  bytes are not valid UTF-8, so with the default there is no text for them.
- The result is uppercase hexadecimal.

A matching hash is possible with extra steps. Set **Encoding** to ISO-8859-1 (code page 28591) and
convert the Base64 key into a text with one character per byte. Convert the UTF-8 bytes of the value in
the same way, or every value with an accent gives another hash. Then write the result in lower case
between `[hmac:` and `]`. We checked this calculation, but did not run the UiPath activity or inspect the
released package. It can differ from the source.

Hash for Join exists because a mistake in one of these steps gives no error. The hash is just different and
the join finds nothing. It also takes the key directly from the Credential asset and refuses a weak one.

Coded workflows are different. The [cryptography service](https://docs.uipath.com/activities/other/latest/developer/cryptography-coded-automation-apis)
documents a key from Base64 and an uppercase hexadecimal result. In lower case and inside
`[hmac:` and `]` it should match Hash for Join. We have not run this.

## Common errors

| Message or result | Cause |
| --- | --- |
| `Key must be the Base64 text of exactly 32 random bytes.` | The asset contains a password, hexadecimal text or a shorter key. Create a new one as above. |
| `Key is too easy to guess.` | The bytes repeat or are readable text. |
| `The token could not be restored.` | Compare the key ID in the token with your asset, then the context. Check whether another system changed the case or cut the token. |
| `The text is not a token from Tokenize Value.` | The input is empty, has a space in front or comes from another system. |
| Everything becomes `[redacted]` in Mask Value | The value has other text around it or does not fit the format. |
| Everything becomes `[redacted]` in Redact Text | Look at the finding `limit` [above](#redact-a-text). Split the text or pass one JSON document at a time. |
| A join finds nothing | Compare spaces, case and accents of both values. Both sides need the same key. |
