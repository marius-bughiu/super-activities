# M.Super.Activities

## Unreleased

- Retry With Backoff adds exception filters, a condition, cleanup, a deadline and
  optional outputs. Choose fixed, exponential or decorrelated jitter delays.
  Fatal errors such as running out of memory are never retried.
- Poll Until repeats a check until its value meets a condition or the timeout is reached.
  It returns the typed value, the attempts and the elapsed time, and shares the delay
  strategies and diagnostics of Retry With Backoff. The timeout error names the last
  value only if you turn on Include last value.
- Validate Arguments and Validate Data Table collect every problem and raise one UiPath
  business exception or return the list. Rules cover required values, types, ranges,
  lengths, regular expressions, email addresses, Luhn check digits and IBANs. Validate Data
  Table also checks missing, extra and unique columns and separates valid rows from error
  rows. Messages contain rejected values only if you turn on Include rejected values.
- Retry With Backoff and Poll Until also stop at the exception that the validation
  activities raise in a project without UiPath.System.Activities.
- Render Template and Render Template File fill a text or HTML template with values from a
  dictionary, JSON object, data row, data table or list. Values are encoded for HTML by default,
  and an unknown name raises an error with its line and column. Without a culture, the same input gives
  the same text on every machine. Files can include other files of the project. Validate Template
  finds every mistake in a template.
- Run the Windows and cross-platform Robot checks before adopting any of these activities.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

## Migration from 1.0.1

- The next major release removes the Write Message sample and its designer.
  While 1.0.1 is still installed, replace each use with UiPath Write Line or Log Message.
- The standalone package has its own Studio reference and no dependency on Super Extensions.
