# Cryptography inventory

This page lists every algorithm that shipped Super code runs or configures, with its key and
the library that does the work. Use it for a security review, or to plan robots that must
follow a FIPS policy. Super is not FIPS validated or certified.

## Rules

- Use `System.Security.Cryptography` and `System.Net.Security`, which hand the work to
  [operating system libraries](https://learn.microsoft.com/en-us/dotnet/standard/security/cross-platform-cryptography).
  Any other implementation needs an accepted decision record (ADR) before it ships. Write it as a
  page in `docs/`, like the [JSON Schema decision](../json-schema-engine.md). There are none today.
- Do not ship MD5, SHA-1, DES, TripleDES or RC2.
  [CA5350](https://learn.microsoft.com/en-us/dotnet/fundamentals/code-analysis/quality-rules/ca5350) and
  [CA5351](https://learn.microsoft.com/en-us/dotnet/fundamentals/code-analysis/quality-rules/ca5351)
  are errors in every shipped project. The only exception is [SHA-1 in SPDX reports](#sha-1-in-spdx-reports).
- Name the algorithm in the code. `HashAlgorithm.Create("MD5")` would hide it from the build and
  from this page. So would an `Rfc2898DeriveBytes` constructor, which can default to SHA-1, and
  `Export(X509ContentType.Pfx)`, which can default to
  [TripleDES with SHA-1](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/UnixExportProvider.cs#L53).
- If the operating system refuses an algorithm, stop with a clear error. Never try another one.
- Update the table in the same pull request as the code.

## Inventory

**Platform** means the .NET classes above. They use CNG and Schannel on Windows, OpenSSL on Linux
and Apple's libraries on macOS. **Robot** is the process that runs the workflow. **CLI** is the
[`super` tool](../cli.md). Hashes without a key show None in both key columns.

<!-- CRYPTO -->
| Algorithm | Use | Key size | Key source | Implementation | Runs in | Source | Issue |
| --- | --- | --- | --- | --- | --- | --- | --- |
| SHA-256 | Names the offline telemetry folder of a sender | None | None | Platform | Robot | [AzureMonitorEventSink.cs](../../src/Super.AppInsights.Activities/AzureMonitorEventSink.cs) | #103 |
| CMS | Reads the signer of a NuGet package without checking the signature | Set by the signer | Public certificate in the package | `System.Security.Cryptography.Pkcs` parser | Robot | [ProvenancePackage.cs](../../src/Super.Audit.Activities/ProvenancePackage.cs) | #112 |
| SHA-256 | Digests of the process package, its `project.json` and the signer's certificate | None | None | Platform | Robot | [ProvenancePackage.cs](../../src/Super.Audit.Activities/ProvenancePackage.cs) | #112 |
| SHA-256 | Fingerprint that follows a finding across reports | None | None | Platform | CLI | [SarifWriter.cs](../../src/Super.Cli/Sarif/SarifWriter.cs) | #66 |
| SHA-256 | Checksums of packages and DLLs in a report | None | None | Platform | CLI | [PackageArchive.cs](../../src/Super.Cli/Sbom/PackageArchive.cs) | #113 |
| SHA-256 | ID of a report, derived from its content | None | None | Platform | CLI | [SbomWriter.cs](../../src/Super.Cli/Sbom/SbomWriter.cs) | #113 |
| SHA-1 | [Checksums that the SPDX format requires](#sha-1-in-spdx-reports) | None | None | Platform | CLI | [SpdxSha1.cs](../../src/Super.Cli/Sbom/SpdxSha1.cs) | #113 |
| HMAC-SHA-256 | Tells proxy passwords apart in the in-memory profile cache | 256 bits | Random, made when the process starts and never stored | Platform | Robot and CLI | [HttpProfile.cs](../../src/Super.Extensions.Core/Networking/HttpProfile.cs) | #91 |
| Random numbers | Key for that HMAC | 256 bits | Operating system | Platform | Robot and CLI | [HttpProfile.cs](../../src/Super.Extensions.Core/Networking/HttpProfile.cs) | #91 |
| SHA-256 | Names a set of proxy and TLS settings, without the password | None | None | Platform | Robot and CLI | [HttpProfile.cs](../../src/Super.Extensions.Core/Networking/HttpProfile.cs) | #91 |
| TLS | Every HTTP connection that Super opens, with an optional client certificate | Negotiated | TLS handshake | Platform | Robot and CLI | [HttpProfile.cs](../../src/Super.Extensions.Core/Networking/HttpProfile.cs) | #91, #54 |
| TLS | Allowed versions: system default, 1.2 and later, or 1.3 | Negotiated | TLS handshake | Platform | Robot and CLI | [HttpProfileSettings.cs](../../src/Super.Extensions.Core/Networking/HttpProfileSettings.cs) | #91 |
| SHA-1 thumbprint | Finds the client certificate in its store | None | None | Platform | Robot and CLI | [OutboundTls.cs](../../src/Super.Extensions.Core/Networking/OutboundTls.cs) | #91 |
| SHA-256 | Fingerprints of the client and CA certificates | None | None | Platform | Robot and CLI | [OutboundTls.cs](../../src/Super.Extensions.Core/Networking/OutboundTls.cs) | #91 |
| TLS | Server checks and the client certificate for mutual TLS | Set by the certificate, with no minimum in Super | Certificate store | Platform | Robot and CLI | [OutboundTls.cs](../../src/Super.Extensions.Core/Networking/OutboundTls.cs) | #91 |
| X.509 | Checks a server certificate against the configured CA file | Set by the certificates, with no minimum in Super | Public certificates in a PEM file | Platform | Robot and CLI | [OutboundTls.cs](../../src/Super.Extensions.Core/Networking/OutboundTls.cs) | #91 |
| SHA-256 | Digest of each loaded assembly | None | None | Platform | Robot | [AssemblyDigest.cs](../../src/Super.Extensions/AssemblyDigest.cs) | #111, #112 |
| TLS | The same settings for a sink that opens its own connection | Negotiated | TLS handshake | Platform | Robot | [OutboundHttp.cs](../../src/Super.Extensions/OutboundHttp.cs) | #91 |
| HMAC-SHA-256 | [Pseudonyms](../redaction-policy.md) for redacted values | 256 bits | Orchestrator credential asset | Platform | Robot | [ValueRedaction.Policy.cs](../../src/Super.Extensions/ValueRedaction.Policy.cs) | #108 |
| SHA-256 | Digest of the screened text in a decision record | None | None | Platform | Robot | [GuardrailRecord.cs](../../src/Super.Guardrails.Activities/GuardrailRecord.cs) | #28 |
| Random numbers | Marker around untrusted text in a prompt | 128 bits | Operating system | Platform | Robot | [TextPreparation.cs](../../src/Super.Guardrails.Activities/TextPreparation.cs) | #28 |
| ECDSA | Accepts an elliptic curve key for mutual TLS | At least 256 bits | PFX file or Windows certificate store | Platform | Robot | [OAuthCertificate.cs](../../src/Super.Http.Activities/OAuthCertificate.cs) | #54 |
| PKCS#12 | Opens a PFX file | Set by the file | Password input of the activity | Platform | Robot | [OAuthCertificate.cs](../../src/Super.Http.Activities/OAuthCertificate.cs) | #54 |
| RSA | Signs client assertions with PS256 or RS256, or serves as the mutual TLS key | At least 2048 bits | PFX file or Windows certificate store | Platform | Robot | [OAuthCertificate.cs](../../src/Super.Http.Activities/OAuthCertificate.cs) | #54 |
| SHA-1 thumbprint | Finds the client certificate in its store | None | None | Platform | Robot on Windows | [OAuthCertificate.cs](../../src/Super.Http.Activities/OAuthCertificate.cs) | #54 |
| SHA-256 | Hash that RSA signs, and the `x5t#S256` header | None | None | Platform | Robot | [OAuthCertificate.cs](../../src/Super.Http.Activities/OAuthCertificate.cs) | #54 |
| DPAPI | Encrypts the optional [token cache](../oauth.md) on disk | Chosen by Windows | Windows profile of the Robot account | Windows DPAPI | Robot on Windows | [OAuthDisk.cs](../../src/Super.Http.Activities/OAuthDisk.cs) | #54 |
| SHA-256 | Key of a cached token, and the fingerprint of the client certificate in it | None | None | Platform | Robot | [OAuthRequest.cs](../../src/Super.Http.Activities/OAuthRequest.cs) | #54 |
<!-- /CRYPTO -->

A **SHA-1 thumbprint** is the name that Windows and .NET give a certificate in a store. Super
uses it only to find the certificate you chose. No signature or trust decision depends on it.

### Check the table

```bash
python3 -B tools/release-checks/crypto.py
```

[The check](../../tools/release-checks/crypto.py) reads every C# file under `src/`, so a new package
needs no setup. CI fails if the code and the table differ, and prints the row to add or delete.
[Its test](../../tools/release-checks/test_crypto.py) compares the names it looks for with every
cryptography type in the .NET 10 runtime, so an SDK update shows which names to add.

The check only reads names in source text. Review these yourself:

- Key sizes, and a second use of an algorithm in the same file.
- A type that the code leaves out or renames, as in `return new(handler)`.
- An algorithm selected by other text, such as an object identifier or the URL in an XML signature.
- What a dependency does. The [next section](#outside-the-table) lists the known cases.
- Libraries and native code from outside .NET. The check rejects only well-known names.

### Outside the table

- **Dependencies.** A scan of the restored assemblies on 2026-12-23 found references to platform
  cryptography in these packages. A reference shows what a package can call, not what runs.
  - App Insights: `Microsoft.Identity.Client` 4.90.0 (RSA, SHA-256, random numbers) and its
    `Extensions.Msal` package (DPAPI), `Azure.Core` 1.63.0 (RSA, certificates),
    `Azure.Monitor.OpenTelemetry.Exporter` 1.10.0 and `System.ClientModel` 1.16.0 (SHA-256).
  - Audit: `System.Security.Cryptography.Pkcs` 10.0.16 and its dependency
    `Microsoft.Bcl.Cryptography` 10.0.16. Both also refer to DES and RC2. Super only decodes a
    signature with them.
  - HTTP: `System.Security.Cryptography.ProtectedData` 10.0.16 (DPAPI).
  - JSON and Config: `Corvus.Text.Json` 5.8.15 (random numbers). `System.Text.Json` 10.0.16, which
    most packages restore, uses them too.
- **Proxy sign-in.** The proxy chooses the method. .NET answers a Digest challenge
  [with MD5](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Net.Http/src/System/Net/Http/SocketsHttpHandler/AuthenticationHelper.Digest.cs)
  unless the proxy asks for SHA-256. NTLM uses
  [MD4 and MD5](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-nlmp/5e550938-91d4-459f-b67d-75d70009e3f3).
  The build rule cannot see this. To avoid these hashes, change the methods that the proxy offers.
- **Other programs.** `super sbom` starts `dotnet restore` and `dotnet nuget verify`. The Robot,
  Studio and Orchestrator protect credential assets and their own connections.

## Planned

These issues are expected to add rows. The check ignores this list.

| Issue | Cryptography |
| --- | --- |
| [#18](https://github.com/marius-bughiu/super-activities/issues/18) | Keyed hashes of secret values, in memory only |
| [#49](https://github.com/marius-bughiu/super-activities/issues/49) | ES256 or X.509 signature checks on policies |
| [#50](https://github.com/marius-bughiu/super-activities/issues/50) | JWT, webhook HMAC and AWS request signing |
| [#56](https://github.com/marius-bughiu/super-activities/issues/56) | AES-256-GCM, with data keys wrapped by a key management service |
| [#57](https://github.com/marius-bughiu/super-activities/issues/57) | Deterministic tokens. .NET has no AES-SIV or FF1, so this needs a decision record |
| [#59](https://github.com/marius-bughiu/super-activities/issues/59) | SHA-256 hash chain, HMAC fingerprints, signed checkpoints and optional RFC 3161 timestamps |
| [#90](https://github.com/marius-bughiu/super-activities/issues/90), [#92](https://github.com/marius-bughiu/super-activities/issues/92) | TLS for new sinks |
| [#97](https://github.com/marius-bughiu/super-activities/issues/97) | DPAPI for the offline outbox |

## SHA-1 in SPDX reports

[SPDX 2.3](https://spdx.github.io/spdx-spec/v2.3/file-information/) requires a SHA-1 checksum for
every listed file and builds the
[package verification code](https://spdx.github.io/spdx-spec/v2.3/package-information/) from SHA-1 values.
[One small file](../../src/Super.Cli/Sbom/SpdxSha1.cs) computes them and turns off CA5350 for that line.
Super signs nothing with these values and trusts nothing because of them. Each listed file also has a SHA-256.

- With the Windows FIPS policy on, .NET does not block SHA-1. The report should stay the same.
- If the operating system refuses SHA-1, `super sbom` stops with an error that names SHA-1 and
  writes no report. It never puts another hash in a SHA-1 field.
- To avoid SHA-1, use the default `cyclonedx-1.6` format or `cyclonedx-1.7`. Neither computes it.

NIST plans to [end SHA-1 for cryptographic protection](https://csrc.nist.gov/news/2022/nist-transitioning-away-from-sha-1-for-all-apps)
by December 31, 2030.

## Windows FIPS policy

Some organizations turn on the Windows setting **System cryptography: Use FIPS compliant
algorithms for encryption, hashing, and signing**. Microsoft calls it
[the legacy FIPS policy](https://learn.microsoft.com/en-us/windows/security/security-foundations/certification/fips-140-validation).
With current updates, Windows 11, Windows Server 2022 and later need it only for some BitLocker setups.

- .NET [does not enforce approved algorithms or key sizes](https://learn.microsoft.com/en-us/dotnet/standard/security/fips-compliance).
  Its `CryptoConfig.AllowOnlyFipsAlgorithms` is always false, even with the policy on.
- Windows stops offering some TLS key exchange groups,
  [including curve25519](https://learn.microsoft.com/en-us/windows/win32/secauthn/tls-supported-groups-in-windows-11-24h2-and-later).
  A server that accepts only those groups cannot connect. [Check Super Connections](../outbound-http.md)
  reports a failed handshake as `Tls`.

A CI job runs all test suites with the policy on. See [how to find the run and what it shows](../robot-compatibility.md#windows-fips-policy).

## Linux with the OpenSSL FIPS provider

This is untested and could follow if someone needs it. .NET uses the system's OpenSSL, so a test needs
an image where [the FIPS provider is active by default](https://docs.openssl.org/3.4/man7/fips_module/).
Run the same suites there. The provider [includes SHA-1 and not MD5](https://docs.openssl.org/3.4/man7/OSSL_PROVIDER-FIPS/).
