# M.Super.SecOps.Activities

Activities that find, rewrite and compare [indicators of compromise](../ioc-toolkit.md) such as addresses, domains and hashes, and
three that find [certificates that end soon](../certificates.md). The package works without any other Super package.

## Destinations

| Destination | When | What is sent |
| --- | --- | --- |
| The server in **Host** and **Port** of **Get Server Certificate** | The step runs | A DNS lookup and a TLS handshake with the server name. No data after the handshake, no client certificate and no credentials |

No other activity has network code. A [test](../../tests/Super.SecOps.Activities.Tests/Certificates/ServerCertificateTests.cs) checks this in the
assembly. The package never opens a URL or looks up a name that it finds in a text. `attack.mitre.org` appears in a
STIX bundle only as the text of a reference.

The connection is direct, without a proxy. A workflow that takes **Host** from a stranger lets that person choose a
server and a port, also in your internal network. Use a list of your own.

A certificate can name addresses for its issuer and for revocation. The package turns off these downloads and does not
check revocation. Some downloads by the system remain possible:

- macOS can fetch a missing issuer during the handshake, from an address that the server chose. The version of .NET does not
  matter, because macOS does it before .NET applies the setting against it.
- .NET 6 can do the same on every operating system. It has no setting against it for this connection. The tests do not run on
  .NET 6, so this is not tested on Windows and Linux.
- .NET 6 on Windows can also fetch trusted roots from Microsoft. Later versions turn this off here together with the download of issuers.

**Timeout** ends the step and the connection during such a download too. The system can go on with the download for a while.

.NET 6 also has no setting against resuming an earlier TLS session. The result can then be the certificate from before a renewal.

## Data

It reads text, tables and STIX bundles from its inputs and returns indicators. They are **text of an attacker**. Use
**Defang Indicators** before you put them into a mail or a ticket. Errors never quote the text. If you turn on argument
capture in another Super package, the inputs are captured like those of any other activity.

The certificate activities return public data: names, dates, key size, thumbprints and the chain. The names are text of
the owner of the certificate. **Get Certificates From Store** also tells whether a private key exists. It never reads or
exports the key.

## Local files

It writes none. **Build STIX Bundle** returns the text of the bundle. Some activities can read a newer Public Suffix List from a
path in the step. Without one they use the copy in the package.

## Secrets

None.

## Permissions

None beyond those of the job, and read access to the list if a step names one. **Get Certificates From Store** opens a
Windows store of this machine read-only. Outbound TCP is needed only for **Get Server Certificate**.

## Cryptography

SHA-1, only for the [identifiers that STIX 2.1 requires](cryptography.md#sha-1-in-stix-identifiers).

The certificate activities use the TLS and X.509 code of the system. **Get Server Certificate** completes the handshake with every
certificate, because it only reads it. No data follows, and the result has every problem. The key size comes from the RSA or ECDSA key in the
certificate. The SHA-1 thumbprint and the SHA-256 hash name a certificate and decide nothing. See the [inventory](cryptography.md#inventory).

## When it fails

It fails closed. An invalid bundle, watchlist or limit raises an error. Extraction is not complete. An indicator that is written
in an unusual way can be missed, so an empty result does not prove that a text is harmless.

An invalid certificate is a result and not an error. **Is valid** is false and **Problems** names the reasons. The step fails
when the server does not answer in time or the handshake does not complete, and for a store that is missing or on a
system other than Windows. A revoked certificate is not recognized.
