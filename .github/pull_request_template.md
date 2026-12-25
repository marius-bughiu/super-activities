## What changed and why

<!-- Link the issue. Use "Closes #123" for completed work or "Part of #123" for partial work. -->

## Verification

<!-- List commands and results. Identify any Studio or Robot runs separately, including versions. Note any checks you could not run. -->

## Changelog

<!-- Describe the change in one sentence for users. Include migration steps for breaking changes. -->

## Checklist

<!-- Remove items that do not apply. -->

- [ ] Added or updated tests, including a regression test for a bug fix.
- [ ] Updated the relevant docs and examples.
- [ ] Included a changelog entry above and updated package release notes for breaking changes.
- [ ] Chose activity names distinct from UiPath's, avoided the `uip` namespace and used `SUPER-` for analyzer rule IDs.
- [ ] Updated the [cryptography inventory](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/cryptography.md) for new or changed cryptography. Any implementation outside `System.Security.Cryptography` has an accepted decision record.
- [ ] Updated the page of the package in the [security review pack](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/README.md#keep-this-pack-current) for a new or changed destination, data field, local file, secret, permission or failure behavior.
- [ ] Removed credentials, connection strings and personal data from examples, logs and screenshots.
