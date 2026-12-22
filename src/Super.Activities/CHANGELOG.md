# M.Super.Activities

## Unreleased

- Retry With Backoff adds exception filters, a condition, cleanup, a deadline and
  optional outputs. Choose fixed, exponential or decorrelated jitter delays.
  Run the Windows and cross-platform Robot checks before adoption.

## Migration from 1.0.1

- The next major release removes the Write Message sample and its designer.
  While 1.0.1 is still installed, replace each use with UiPath Write Line or Log Message.
- The standalone package has its own Studio reference and no dependency on Super Extensions.
