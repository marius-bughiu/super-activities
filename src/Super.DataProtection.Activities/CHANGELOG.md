# M.Super.DataProtection.Activities

## Unreleased

- Add **Redact Text** to [remove sensitive values](https://github.com/marius-bughiu/super-activities/blob/main/docs/data-protection.md)
  from a text or a JSON document on the Robot. It returns the type, offset and length of each finding.
- Add **Mask Value** for card numbers, email addresses, phone numbers and your own formats.
- Add **Tokenize Value** and **Detokenize Value** to replace a value with an
  [encrypted token](https://github.com/marius-bughiu/super-activities/blob/main/docs/token-format.md) and to restore it.
- Add **Hash for Join** to create the same pseudonym as Super's telemetry redaction.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.DataProtection.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.
