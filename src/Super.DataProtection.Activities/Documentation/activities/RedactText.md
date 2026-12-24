## Placement

Place this activity before the step that stores or sends the text, for example before **Add Queue
Item**, a log message or a prompt.

By default every built-in detector runs. Set **Detectors** to use only some of them, for example
`{"card", "email"}`.

| Detector | Finds |
| --- | --- |
| `card` | Card numbers with 12 to 19 digits and a valid check digit |
| `iban` | Bank account numbers with valid check digits |
| `email` | Email addresses |
| `jwt`, `pem` | JSON Web Tokens and PEM blocks such as private keys |
| `cloud-key`, `github`, `sas` | Keys and tokens of AWS, Azure, Google and GitHub |
| `token` | Tokens of other providers, such as GitLab, Slack, Stripe, OpenAI, npm and UiPath |
| `password` | The value after `Password=` or `Pwd=`, and the password in `://user:password@host` |

**Patterns** adds your own regular expressions. Each has to match the whole value to hide. With an
empty array in **Detectors** only your patterns run. A name that does not exist is an error.

The activity does not find names, addresses or phone numbers.

## Clean a JSON text

If the text is one JSON document, the activity checks each name and value the way a JSON reader sees it.
It finds `ana\u0040example.org`, also in JSON inside a string. The result is still valid JSON, and
everything outside the findings stays as it was. A number with a finding becomes a string.

The name of a property does not hide its value. `{"password":"hunter2"}` stays as it is. Remove such
fields yourself before you store the text.

Pass one document at a time. If a text starts like JSON but cannot be read and contains an escape such as
`\u0040`, it becomes `[redacted]` with a finding of the type `limit`.

## Read the findings

**Findings** holds the **Type**, **Offset** and **Length** of each finding in the original text,
never the value. A pattern has the type `regex-1` to `regex-8`. Findings that touch the same
characters become one with the type `overlap`.

The type `limit` means that the activity could not check the text and replaced all of it with
`[redacted]`. This is not an error, so look for `limit` in **Findings** before you store the result. In a JSON
text it can also stand for a single value. The causes are

- more than 1,000,000 characters or more than 256 candidates. Split the text.
- JSON that cannot be read, as described above.
- one of your own patterns that matches an empty text.
- JSON in a string that is JSON again, below the fifth level.
- a search that takes longer than five seconds for one value or 30 seconds for the whole text. Look for nested
  repetitions such as `(a+)+` in your patterns.

## Minimal XAML

```xml
<data:RedactText
    xmlns:data="clr-namespace:Super.DataProtection.Activities;assembly=Super.DataProtection.Activities"
    DisplayName="Private: Redact the note" Text="Card 4111 1111 1111 1111, mail ana@example.org" />
```
