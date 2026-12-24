## Placement

Use this activity for a value that a person should recognize without seeing all of it, for
example on a confirmation page. **Value** must hold only that value. For a longer text use
[Redact Text](RedactText.md).

| Format | Input | Result |
| --- | --- | --- |
| **Card** | `4111 1111 1111 1111` | `411111******1111` |
| **Email** | `ana@example.org` | `a***@example.org` |
| **Phone** | `+1 (202) 555-0143` | `+* (***) ***-0143` |
| **Custom** with the pattern `([A-Z]{2}-)[0-9]+(-[0-9]{2})` | `RO-123456-77` | `RO-******-77` |

For **Custom**, the characters in parentheses stay readable. The pattern must match the whole value.

A value that does not fit the format becomes `[redacted]`, so a mistake never shows it. Examples are
a card number with a wrong check digit, a phone number with fewer than 8 digits or a pattern that
hides nothing.

On a display, [PCI DSS](https://www.pcisecuritystandards.org/faqs/1492/) allows at most the bank
identification number, which has six or eight digits, and the last four digits. Your card brand or
bank may allow less. Masking a display does not replace the protection of stored numbers.

## Minimal XAML

```xml
<data:MaskValue
    xmlns:data="clr-namespace:Super.DataProtection.Activities;assembly=Super.DataProtection.Activities"
    DisplayName="Private: Mask the address" Value="ana@example.org" Format="Email" />
```
