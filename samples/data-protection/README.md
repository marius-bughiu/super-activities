# Store a customer without the email address

Two Visual Basic workflows show the [data protection activities](../../docs/data-protection.md).

| Workflow | What it shows |
| --- | --- |
| [ProtectCustomer.xaml](ProtectCustomer.xaml) | **Tokenize Value**, **Hash for Join**, **Mask Value** and **Redact Text** turn a record into one that you can store. |
| [RestoreEmail.xaml](RestoreEmail.xaml) | **Detokenize Value** restores the address, for example in the process that sends the mail. |

## Run them

1. Create a Visual Basic project for Windows or cross-platform. Install
   `M.Super.DataProtection.Activities` and `UiPath.System.Activities`, and copy both files into it.
2. Create two keys. Run `openssl rand -base64 32` twice, or use the
   [PowerShell command](../../docs/data-protection.md#create-a-key).
3. Save each key as the password of an Orchestrator **Credential** asset, for example `TokenKey` and
   `JoinKey`.
4. In Main read both assets with [Get Credential](https://docs.uipath.com/activities/other/latest/workflow/get-robot-credential).
   Bind the passwords to two `SecureString` variables.
5. Call `ProtectCustomer.xaml` with **Invoke Workflow File**. Pass the variables as `in_TokenKey` and
   `in_JoinKey`, `ana@example.org` as `in_Email` and
   `Paid with 4111 1111 1111 1111, CUSTOMER-123456` as `in_Note`. Log the four outputs.
6. Call `RestoreEmail.xaml` with the value of `out_EmailToken` and the first key.

| Output | Value |
| --- | --- |
| `out_EmailToken` | `sdt1.customers-2026.` and an encrypted part that depends on your key |
| `out_JoinKey` | `[hmac:...]`, which depends on your second key |
| `out_EmailForDisplay` | `a***@example.org` |
| `out_Note` | `Paid with 411111******1111, [redacted]` |

Swap the two keys in the second call. It stops with a `CryptographicException`.

The step names start with `Private:`. The Robot then
[keeps their arguments out of Verbose logs](../../docs/data-protection.md#keep-values-out-of-the-logs).
The [tests](../../tests/Super.DataProtection.Activities.Tests/SampleTests.cs) run both files.
