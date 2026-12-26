# M.Super.SecOps.Activities

Activities that find, rewrite and compare [indicators of compromise](../ioc-toolkit.md) such as addresses, domains and hashes. The
package works without any other Super package.

## Destinations

None. The package has no network code. It never opens a URL or looks up a name that it finds. `attack.mitre.org` appears in a
STIX bundle only as the text of a reference.

## Data

It reads text, tables and STIX bundles from its inputs and returns indicators. They are **text of an attacker**. Use
**Defang Indicators** before you put them into a mail or a ticket. Errors never quote the text. If you turn on argument
capture in another Super package, the inputs are captured like those of any other activity.

## Local files

It writes none. **Build STIX Bundle** returns the text of the bundle. Some activities can read a newer Public Suffix List from a
path in the step. Without one they use the copy in the package.

## Secrets

None.

## Permissions

None beyond those of the job, and read access to the list if a step names one.

## Cryptography

SHA-1, only for the [identifiers that STIX 2.1 requires](cryptography.md#sha-1-in-stix-identifiers).

## When it fails

It fails closed. An invalid bundle, watchlist or limit raises an error. Extraction is not complete. An indicator that is written
in an unusual way can be missed, so an empty result does not prove that a text is harmless.
