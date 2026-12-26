# Cryptography inventory

This page lists every algorithm that shipped Super code runs or configures, with its key and
the library that does the work. Use it for a security review, or to plan robots that must
follow a FIPS policy. Super is not FIPS validated or certified.

## Rules

- Use `System.Security.Cryptography` and `System.Net.Security`, which hand the work to
  [operating system libraries](https://learn.microsoft.com/en-us/dotnet/standard/security/cross-platform-cryptography).
  Any other implementation needs an accepted decision record (ADR) before it ships. The only one so far
  is for the [Kafka client](../kafka-client.md).
- A combination of platform algorithms that is not a standard mode needs such a record too. The
  [token format](../token-format.md) is the only one. Write a record as a page in `docs/`.
- Do not ship MD5, SHA-1, DES, TripleDES or RC2.
  [CA5350](https://learn.microsoft.com/en-us/dotnet/fundamentals/code-analysis/quality-rules/ca5350) and
  [CA5351](https://learn.microsoft.com/en-us/dotnet/fundamentals/code-analysis/quality-rules/ca5351)
  are errors in every shipped project. The only exceptions are SHA-1 [in SPDX reports](#sha-1-in-spdx-reports)
  and [in STIX identifiers](#sha-1-in-stix-identifiers), where a public format names the algorithm.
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
| SHA-256 | Keeps [dimension keys that are too long](../app-insights-transactions.md#long-names-and-values) apart. Sends 64 bits of the hash after the start of the key | None | None | Platform | Robot | [FieldLimits.cs](../../src/Super.AppInsights.Activities/FieldLimits.cs) | #104 |
| CMS | Reads the signer of a NuGet package without checking the signature | Set by the signer | Public certificate in the package | `System.Security.Cryptography.Pkcs` parser | Robot | [ProvenancePackage.cs](../../src/Super.Audit.Activities/ProvenancePackage.cs) | #112 |
| SHA-256 | Digests of the process package, its `project.json` and the signer's certificate | None | None | Platform | Robot | [ProvenancePackage.cs](../../src/Super.Audit.Activities/ProvenancePackage.cs) | #112 |
| SHA-256 | Fingerprint that follows a finding across reports | None | None | Platform | CLI | [SarifWriter.cs](../../src/Super.Cli/Sarif/SarifWriter.cs) | #66 |
| SHA-256 | Tells entitlements with the same shown name apart | None | None | Platform | CLI | [AccessReview.cs](../../src/Super.Cli/Access/AccessReview.cs) | #65 |
| SHA-256 | Checksums of packages and DLLs in a report | None | None | Platform | CLI | [PackageArchive.cs](../../src/Super.Cli/Sbom/PackageArchive.cs) | #113 |
| SHA-256 | ID of a report, derived from its content | None | None | Platform | CLI | [SbomWriter.cs](../../src/Super.Cli/Sbom/SbomWriter.cs) | #113 |
| SHA-1 | [Checksums that the SPDX format requires](#sha-1-in-spdx-reports) | None | None | Platform | CLI | [SpdxSha1.cs](../../src/Super.Cli/Sbom/SpdxSha1.cs) | #113 |
| CMS | Checks the author, repository and timestamp signatures of [audited packages](../dependency-audit.md#signatures) | Set by the signer | Public certificates in the package | `System.Security.Cryptography.Pkcs` | CLI | [SignatureCheck.cs](../../src/Super.Cli/Dependencies/SignatureCheck.cs) | #114 |
| X.509 | Builds the chain of a signer and of its timestamp, without a revocation check | Set by the certificates, with no minimum in Super | System store, or the root list of the .NET SDK outside Windows | Platform | CLI | [SignatureCheck.cs](../../src/Super.Cli/Dependencies/SignatureCheck.cs) | #114 |
| SHA-256 | Compares signer certificates with `trustedSigners`, which can also ask for SHA-384 or SHA-512 | None | None | Platform | CLI | [SignatureCheck.cs](../../src/Super.Cli/Dependencies/SignatureCheck.cs) | #114 |
| SHA-256 | Fingerprint that follows an audit finding across reports | None | None | Platform | CLI | [AuditWriter.cs](../../src/Super.Cli/Dependencies/AuditWriter.cs) | #114 |
| SHA-256 | Finds a damaged copy of an advisory snapshot | None | None | Platform | CLI | [Snapshot.cs](../../src/Super.Cli/Dependencies/Snapshot.cs) | #114 |
| SHA-256 | Names the committed content that somebody reviewed | None | None | Platform | CLI | [ProvenanceCheck.cs](../../src/Super.Cli/Provenance/ProvenanceCheck.cs) | #61 |
| SHA-256 | Names the content of a [file for agents](../agent-docs.md#policy), so that an accepted finding comes back after a change | None | None | Platform | CLI | [ContentCheck.cs](../../src/Super.Cli/AgentDocs/ContentCheck.cs) | #115 |
| SHA-256 | Hashes of the files in a comparison of two package versions | None | None | Platform | CLI | [AgentDocsDiff.cs](../../src/Super.Cli/AgentDocs/AgentDocsDiff.cs) | #115 |
| SHA-256 | Fingerprint that follows a finding across reports, and the replacement of a hidden name | None | None | Platform | CLI | [AgentDocsWriter.cs](../../src/Super.Cli/AgentDocs/AgentDocsWriter.cs) | #115 |
| SHA-1 | [Identifiers that STIX 2.1 requires](#sha-1-in-stix-identifiers) | None | None | Platform | Robot | [StixSha1.cs](../../src/Super.SecOps.Activities/Stix/StixSha1.cs) | #163 |
| ECDSA | Reads the size of an elliptic curve key. Verifies nothing by itself | Set by the certificate | Public key in a certificate | Platform | Robot | [CertificateReader.cs](../../src/Super.SecOps.Activities/Certificates/CertificateReader.cs) | #166 |
| RSA | Reads the size of an RSA key. Verifies nothing by itself | Set by the certificate | Public key in a certificate | Platform | Robot | [CertificateReader.cs](../../src/Super.SecOps.Activities/Certificates/CertificateReader.cs) | #166 |
| SHA-1 thumbprint | Names a certificate in a result, as Windows does | None | None | Platform | Robot | [CertificateReader.cs](../../src/Super.SecOps.Activities/Certificates/CertificateReader.cs) | #166 |
| SHA-256 | Names a certificate in a result | None | None | Platform | Robot | [CertificateReader.cs](../../src/Super.SecOps.Activities/Certificates/CertificateReader.cs) | #166 |
| X.509 | Checks the chain of a certificate that a workflow asks about, without a revocation check and without downloads | Set by the certificates, with no minimum in Super | System store | Platform | Robot | [CertificateReader.cs](../../src/Super.SecOps.Activities/Certificates/CertificateReader.cs) | #166 |
| TLS | Reads the certificate of a server. Accepts every certificate, sends no data and [reports every problem](../certificates.md) | Negotiated | TLS handshake | Platform | Robot | [ServerProbe.cs](../../src/Super.SecOps.Activities/Certificates/ServerProbe.cs) | #166 |
| TLS | Requests for leases in Azure Blob Storage. Super refuses a plain HTTP address outside the machine | Negotiated | TLS handshake | Platform | Robot | [BlobStore.cs](../../src/Super.Coordination.Activities/Stores/BlobStore.cs) | #69 |
| SHA-256 | Names a [locked resource](../coordination.md), [step](../run-once.md), [rate limit or circuit](../resilience.md) on the server and in the log, so its own name stays on the Robot | None | None | Platform | Robot | [ResourceKey.cs](../../src/Super.Coordination.Activities/Stores/ResourceKey.cs) | #69, #70, #74 |
| HMAC-SHA-256 | [Pseudonyms](../redaction-policy.md) in telemetry, from [Hash for Join](../data-protection.md), of the prompts and answers in [AI records](../ai-audit-records.md) and of inputs and [sealed values](../audit-evidence.md#keyed-hashes) in the [audit trail](../audit-trail.md#inputs-and-personal-data) | 256 bits | Orchestrator credential asset | Platform | Robot | [Pseudonym.cs](../../src/Shared/Redaction/Pseudonym.cs) | #108, #57, #44, #59 |
| AES | Encrypts [reversible tokens](../token-format.md) in CBC mode | 256 bits | HKDF from the user's key, an Orchestrator credential asset | Platform | Robot | [ValueToken.cs](../../src/Super.DataProtection.Activities/ValueToken.cs) | #57 |
| HKDF | Derives both keys of a token | 256 bits | Orchestrator credential asset | Platform | Robot | [ValueToken.cs](../../src/Super.DataProtection.Activities/ValueToken.cs) | #57 |
| HMAC-SHA-256 | Authenticates a token and gives its IV | 256 bits | HKDF from the user's key, an Orchestrator credential asset | Platform | Robot | [ValueToken.cs](../../src/Super.DataProtection.Activities/ValueToken.cs) | #57 |
| SHA-256 | Hash inside that HKDF | None | None | Platform | Robot | [ValueToken.cs](../../src/Super.DataProtection.Activities/ValueToken.cs) | #57 |
| SHA-256 | Names the file with the [AI usage of a process](../ai-usage.md#budgets-of-a-process), so its own name is not in the folder | None | None | Platform | Robot | [ProcessUsage.cs](../../src/Super.Governance.Activities/Usage/ProcessUsage.cs) | #46 |
| SHA-256 | Names a [part of a suspended job](../workflow-attachment.md#segments) in traces | None | None | Platform | Robot | [RunTrace.cs](../../src/Super.Extensions/RunTrace.cs) | #94 |
| HMAC-SHA-256 | Tells proxy passwords apart in the in-memory profile cache | 256 bits | Random, made when the process starts and never stored | Platform | Robot and CLI | [HttpProfile.cs](../../src/Super.Extensions.Core/Networking/HttpProfile.cs) | #91 |
| Random numbers | Key for that HMAC | 256 bits | Operating system | Platform | Robot and CLI | [HttpProfile.cs](../../src/Super.Extensions.Core/Networking/HttpProfile.cs) | #91 |
| SHA-256 | Names a set of proxy and TLS settings, without the password | None | None | Platform | Robot and CLI | [HttpProfile.cs](../../src/Super.Extensions.Core/Networking/HttpProfile.cs) | #91 |
| TLS | HTTP connections that use Super's [network settings](../outbound-http.md), with an optional client certificate | Negotiated | TLS handshake | Platform | Robot and CLI | [HttpProfile.cs](../../src/Super.Extensions.Core/Networking/HttpProfile.cs) | #91, #54, #92, #41 |
| TLS | Allowed versions: system default, 1.2 and later, or 1.3 | Negotiated | TLS handshake | Platform | Robot and CLI | [HttpProfileSettings.cs](../../src/Super.Extensions.Core/Networking/HttpProfileSettings.cs) | #91 |
| SHA-1 thumbprint | Finds the client certificate in its store | None | None | Platform | Robot and CLI | [OutboundTls.cs](../../src/Super.Extensions.Core/Networking/OutboundTls.cs) | #91 |
| SHA-256 | Fingerprints of the client and CA certificates | None | None | Platform | Robot and CLI | [OutboundTls.cs](../../src/Super.Extensions.Core/Networking/OutboundTls.cs) | #91 |
| TLS | Server checks and the client certificate for mutual TLS | Set by the certificate, with no minimum in Super | Certificate store | Platform | Robot and CLI | [OutboundTls.cs](../../src/Super.Extensions.Core/Networking/OutboundTls.cs) | #91 |
| X.509 | Checks a server certificate against the configured CA file | Set by the certificates, with no minimum in Super | Public certificates in a PEM file | Platform | Robot and CLI | [OutboundTls.cs](../../src/Super.Extensions.Core/Networking/OutboundTls.cs) | #91 |
| HMAC-SHA-256 | Recognizes [secret values](../secret-masking.md) that a workflow has read, so that they stay out of telemetry. The hashes stay in memory | 256 bits | Random, made for each workflow and never stored | Platform | Robot | [SecretFingerprints.cs](../../src/Super.Extensions/SecretFingerprints.cs) | #18 |
| Random numbers | Key for that HMAC and for the hash that selects candidates | 256 bits | Operating system | Platform | Robot | [SecretFingerprints.cs](../../src/Super.Extensions/SecretFingerprints.cs) | #18 |
| SHA-256 | Digest of each loaded assembly | None | None | Platform | Robot | [AssemblyDigest.cs](../../src/Super.Extensions/AssemblyDigest.cs) | #111, #112 |
| TLS | The same settings for a sink that opens its own connection | Negotiated | TLS handshake | Platform | Robot | [OutboundHttp.cs](../../src/Super.Extensions/OutboundHttp.cs) | #91 |
| SHA-256 | Digest of the screened text in a decision record | None | None | Platform | Robot | [GuardrailRecord.cs](../../src/Super.Guardrails.Activities/GuardrailRecord.cs) | #28 |
| Random numbers | Marker around untrusted text in a prompt | 128 bits | Operating system | Platform | Robot | [TextPreparation.cs](../../src/Super.Guardrails.Activities/TextPreparation.cs) | #28 |
| SHA-256 | ID of an [Orchestrator event](../orchestrator-events.md), the same in every run, and the name of its list in the checkpoint | None | None | Platform | Robot | [OrchestratorRecords.cs](../../src/Super.Siem.Activities/OrchestratorRecords.cs) | #20 |
| TLS | Connection to a [syslog receiver](../syslog.md), always with a check of its certificate. The other choice is an address with `tcp://`, without encryption | Negotiated, with TLS 1.2 as the minimum | TLS handshake | Platform | Robot | [SyslogSink.cs](../../src/Super.Siem.Activities/SyslogSink.cs) | #90 |
| TLS | Allowed versions for syslog: 1.2 and 1.3, unless the network settings allow only 1.3 | Negotiated | TLS handshake | Platform | Robot | [SyslogSettings.cs](../../src/Super.Siem.Activities/SyslogSettings.cs) | #90 |
| ECDSA | Accepts an elliptic curve key for mutual TLS | At least 256 bits | PFX file or Windows certificate store | Platform | Robot | [OAuthCertificate.cs](../../src/Shared/OAuthClient/OAuthCertificate.cs) | #54 |
| PKCS#12 | Opens a PFX file | Set by the file | Password input of the activity | Platform | Robot | [OAuthCertificate.cs](../../src/Shared/OAuthClient/OAuthCertificate.cs) | #54 |
| RSA | Signs client assertions with PS256 or RS256, or serves as the mutual TLS key | At least 2048 bits | PFX file or Windows certificate store | Platform | Robot | [OAuthCertificate.cs](../../src/Shared/OAuthClient/OAuthCertificate.cs) | #54 |
| SHA-1 thumbprint | Finds the client certificate in its store | None | None | Platform | Robot on Windows | [OAuthCertificate.cs](../../src/Shared/OAuthClient/OAuthCertificate.cs) | #54 |
| SHA-256 | Hash that RSA signs, and the `x5t#S256` header | None | None | Platform | Robot | [OAuthCertificate.cs](../../src/Shared/OAuthClient/OAuthCertificate.cs) | #54 |
| DPAPI | Encrypts the optional [token cache](../oauth.md) on disk | Chosen by Windows | Windows profile of the Robot account | Windows DPAPI | Robot on Windows | [OAuthDisk.cs](../../src/Super.Http.Activities/OAuthDisk.cs) | #54 |
| SHA-256 | Key of a cached token, and the fingerprint of the client certificate in it | None | None | Platform | Robot | [OAuthRequest.cs](../../src/Shared/OAuthClient/OAuthRequest.cs) | #54 |
| SHA-256 | Digest of the body of an [AWS request](../signing.md#sign-an-aws-request) | None | None | Platform | Robot | [AwsRequest.cs](../../src/Super.Http.Activities/Signing/AwsRequest.cs) | #50 |
| ECDSA | Checks the ES256, ES384 and ES512 signatures of a [JSON Web Token](../signing.md) | P-256, P-384 or P-521, fixed by the algorithm | Public key input or the [key set](../signing.md#keys) at the address in the step | Platform | Robot | [JwtKeys.cs](../../src/Super.Http.Activities/Signing/JwtKeys.cs) | #50 |
| RSA | Checks the RS and PS signatures of a token | 2048 to 8192 bits | Public key input or the [key set](../signing.md#keys) at the address in the step | Platform | Robot | [JwtKeys.cs](../../src/Super.Http.Activities/Signing/JwtKeys.cs) | #50 |
| HMAC-SHA-256 | HS256 of a token, and the signature of a [webhook](../signing.md#verify-a-webhook) | At least 256 bits for a token. The sender decides for a webhook | Shared secret input of the activity | Platform | Robot | [JwtKeys.cs](../../src/Super.Http.Activities/Signing/JwtKeys.cs) | #50 |
| HMAC-SHA-384 | HS384 of a token, and the signature of a custom webhook | At least 384 bits for a token. The sender decides for a webhook | Shared secret input of the activity | Platform | Robot | [JwtKeys.cs](../../src/Super.Http.Activities/Signing/JwtKeys.cs) | #50 |
| HMAC-SHA-512 | HS512 of a token, and the signature of a custom webhook | At least 512 bits for a token. The sender decides for a webhook | Shared secret input of the activity | Platform | Robot | [JwtKeys.cs](../../src/Super.Http.Activities/Signing/JwtKeys.cs) | #50 |
| SHA-256 | Hash of the token algorithms that end in 256 | None | None | Platform | Robot | [JwtKeys.cs](../../src/Super.Http.Activities/Signing/JwtKeys.cs) | #50 |
| SHA-384 | Hash of the token algorithms that end in 384 | None | None | Platform | Robot | [JwtKeys.cs](../../src/Super.Http.Activities/Signing/JwtKeys.cs) | #50 |
| SHA-512 | Hash of the token algorithms that end in 512 | None | None | Platform | Robot | [JwtKeys.cs](../../src/Super.Http.Activities/Signing/JwtKeys.cs) | #50 |
| ECDSA | Signs a token with ES256, ES384 or ES512 | P-256, P-384 or P-521, fixed by the algorithm | PEM input, PFX file or Windows certificate store | Platform | Robot | [SigningInput.cs](../../src/Super.Http.Activities/Signing/SigningInput.cs) | #50 |
| RSA | Signs a token with an RS or PS algorithm | 2048 to 8192 bits | PEM input, PFX file or Windows certificate store | Platform | Robot | [SigningInput.cs](../../src/Super.Http.Activities/Signing/SigningInput.cs) | #50 |
| SHA-256 | Hash inside the HMAC of a webhook | None | None | Platform | Robot | [WebhookVerifier.cs](../../src/Super.Http.Activities/Signing/WebhookVerifier.cs) | #50 |
| SHA-384 | Hash inside the HMAC of a custom webhook, if you choose it | None | None | Platform | Robot | [WebhookVerifier.cs](../../src/Super.Http.Activities/Signing/WebhookVerifier.cs) | #50 |
| SHA-512 | Hash inside the HMAC of a custom webhook, if you choose it | None | None | Platform | Robot | [WebhookVerifier.cs](../../src/Super.Http.Activities/Signing/WebhookVerifier.cs) | #50 |
| SHA-256 | Links the records of the [audit trail](../audit-trail.md), and the digest that a checkpoint signature covers | None | None | Platform | Robot and CLI | [AuditChain.cs](../../src/Shared/Chain/AuditChain.cs) | #59 |
| ECDSA | Signs a checkpoint with P-256 | 256 bits | Azure Key Vault or AWS KMS, or as a weaker mode the Windows or user certificate store | The key service signs. Platform for a certificate | Key service, or Robot for a certificate | [DigestSigners.cs](../../src/Shared/Cloud/DigestSigners.cs) | #59 |
| RSA | Signs a checkpoint with PSS and a 32-byte salt | At least 2048 bits for a certificate. The key service decides otherwise | The same | The key service signs. Platform for a certificate | Key service, or Robot for a certificate | [DigestSigners.cs](../../src/Shared/Cloud/DigestSigners.cs) | #59 |
| SHA-256 | Hash that RSA signs, and the fingerprint of the certificate | None | None | Platform | Robot | [DigestSigners.cs](../../src/Shared/Cloud/DigestSigners.cs) | #59 |
| SHA-1 thumbprint | Finds the signing certificate in its store | None | None | Platform | Robot | [DigestSigners.cs](../../src/Shared/Cloud/DigestSigners.cs) | #59 |
| SHA-256 | Key of a cached token of a managed identity or a federated one | None | None | Platform | Robot | [AzureCredential.cs](../../src/Shared/Azure/AzureCredential.cs) | #59, #19 |
| HMAC-SHA-256 | Signs a request to AWS | Set by AWS | Secret access key from the environment, the asset provider of a custom host, the role of the EC2 instance or the input of [Sign AWS Request](../signing.md#sign-an-aws-request) | Platform | Robot | [AwsSignature.cs](../../src/Shared/Cloud/AwsSignature.cs) | #59, #50 |
| SHA-256 | Digest of a request to AWS | None | None | Platform | Robot | [AwsSignature.cs](../../src/Shared/Cloud/AwsSignature.cs) | #59, #50 |
| SHA-256 | Checksum of an object that S3 locks | None | None | Platform | Robot | [AuditStores.cs](../../src/Super.Audit.Activities/Trail/AuditStores.cs) | #59 |
| CMS | Checks that a timestamp token answers the request | Set by the authority | Public certificate in the token | `System.Security.Cryptography.Pkcs` | Robot | [TimestampClient.cs](../../src/Super.Audit.Activities/Trail/TimestampClient.cs) | #59 |
| Random numbers | Nonce of a timestamp request | 128 bits | Operating system | Platform | Robot | [TimestampClient.cs](../../src/Super.Audit.Activities/Trail/TimestampClient.cs) | #59 |
| SHA-256 | Digest algorithm of a timestamp request | None | None | Platform | Robot | [TimestampClient.cs](../../src/Super.Audit.Activities/Trail/TimestampClient.cs) | #59 |
| ECDSA | Reads the curve of a public key, because ES256 needs P-256 | 256 bits | Certificate of the signer or public key file of the verifier | Platform | Robot, CLI | [AuditChain.cs](../../src/Shared/Chain/AuditChain.cs) | #59 |
| ECDSA | `super audit verify` checks ES256 signatures | 256 bits | Public key file that you pass | Platform | CLI | [ChainVerifier.cs](../../src/Super.Cli/Trail/ChainVerifier.cs) | #59 |
| RSA | `super audit verify` checks PS256 signatures | At least 2048 bits | Public key file that you pass | Platform | CLI | [ChainVerifier.cs](../../src/Super.Cli/Trail/ChainVerifier.cs) | #59 |
| SHA-256 | Hash that those signatures and timestamps cover | None | None | Platform | CLI | [ChainVerifier.cs](../../src/Super.Cli/Trail/ChainVerifier.cs) | #59 |
| CMS | `super audit verify` checks timestamp tokens | Set by the authority | Public certificate in the token | `System.Security.Cryptography.Pkcs` | CLI | [ChainVerifier.cs](../../src/Super.Cli/Trail/ChainVerifier.cs) | #59 |
| X.509 | Checks the authority of a timestamp against a CA file | Set by the certificates, with no minimum in Super | Public certificates in a PEM file | Platform | CLI | [ChainVerifier.cs](../../src/Super.Cli/Trail/ChainVerifier.cs) | #59 |
| SHA-256 | Digest of an [attached evidence file](../audit-evidence.md) | None | None | Platform | Robot | [EvidenceFiles.cs](../../src/Super.Audit.Activities/Trail/EvidenceFiles.cs) | #144 |
| SHA-256 | `super audit verify` compares an attached file with its record | None | None | Platform | CLI | [ChainVerifier.cs](../../src/Super.Cli/Trail/ChainVerifier.cs) | #144 |
| SCRAM | Signs in to Kafka with SCRAM-SHA-256 or SCRAM-SHA-512, if you choose one | 256 or 512 bits | Password input of the activity | [OpenSSL inside librdkafka](../kafka-client.md) | Robot | [KafkaConnection.cs](../../src/Super.Messaging.Kafka.Activities/KafkaConnection.cs) | #128 |
| TLS | Connection to Kafka, on by default | Negotiated | TLS handshake | [OpenSSL inside librdkafka](../kafka-client.md) | Robot | [KafkaConnection.cs](../../src/Super.Messaging.Kafka.Activities/KafkaConnection.cs) | #128 |
| TLS | Connection to RabbitMQ, on by default | Negotiated | TLS handshake | Platform | Robot | [RabbitMqConnection.cs](../../src/Super.Messaging.RabbitMQ.Activities/RabbitMqConnection.cs) | #128 |
| ECDSA | Checks the ES256 signature of a [signed policy](../signed-policy.md) | 256 bits, P-256 only | Public key in the document, accepted only if the operator pinned its SHA-256 | Platform | Robot and CLI | [SignedDocument.cs](../../src/Shared/Policy/SignedDocument.cs) | #49 |
| RSA | Checks the PS256 signature of a policy | 2048 to 8192 bits | Public key in the document, accepted only if the operator pinned its SHA-256 | Platform | Robot and CLI | [SignedDocument.cs](../../src/Shared/Policy/SignedDocument.cs) | #49 |
| SHA-256 | Hash that these signatures use, key pin, and hash of the policy in logs and events | None | None | Platform | Robot and CLI | [SignedDocument.cs](../../src/Shared/Policy/SignedDocument.cs) | #49 |
| ECDSA | Signs a policy with ES256 | 256 bits, P-256 only | PEM file or environment variable of the operator. A key in a KMS signs outside Super. | Platform | CLI | [PolicySigner.cs](../../src/Super.Cli/Policies/PolicySigner.cs) | #49 |
| ECDSA | Names the algorithm for a signature that is made elsewhere. No cryptography runs. | 256 bits, P-256 only | Public key in a PEM file | Platform | CLI | [PolicyCommand.cs](../../src/Super.Cli/Policies/PolicyCommand.cs) | #49 |
| PEM private key | Opens the signing key, which can be encrypted | Set by the file | PEM file or environment variable, with the password in another variable | Platform | CLI | [PolicySigner.cs](../../src/Super.Cli/Policies/PolicySigner.cs) | #49 |
| RSA | Signs a policy with PS256 | 2048 to 8192 bits | PEM file or environment variable of the operator. A key in a KMS signs outside Super. | Platform | CLI | [PolicySigner.cs](../../src/Super.Cli/Policies/PolicySigner.cs) | #49 |
| SHA-256 | Hash inside these signatures | None | None | Platform | CLI | [PolicySigner.cs](../../src/Super.Cli/Policies/PolicySigner.cs) | #49 |
<!-- /CRYPTO -->

A **SHA-1 thumbprint** is the name that Windows and .NET give a certificate in a store. Super
uses it only to find the certificate you chose or to name one in a result. No signature or trust decision depends on it.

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
  - App Insights: `Microsoft.Identity.Client` 4.90.0 (RSA, SHA-256, CNG keys, random numbers), its
    `Extensions.Msal` package with `System.Security.Cryptography.ProtectedData` 4.5.0 (DPAPI),
    `Azure.Core` 1.63.0 (RSA, certificates), `Azure.Monitor.OpenTelemetry.Exporter` 1.10.0 and
    `System.ClientModel` 1.16.0 (SHA-256).
  - Audit: `System.Security.Cryptography.Pkcs` 10.0.16 and its dependency
    `Microsoft.Bcl.Cryptography` 10.0.16. Super decodes the signature of a package and requests and checks
    timestamps with them.
  - App Insights and Audit: `System.Security.Cryptography.Cng` 5.0.0 (AES, DSA, ECDH, ECDSA, RSA). The
    identity client and `Pkcs` bring it in. Super does not call it.
  - HTTP: `System.Security.Cryptography.ProtectedData` 10.0.16 (DPAPI).
  - Coordination: `StackExchange.Redis` 2.7.33 (TLS, certificates and SHA-1). It uses TLS when the
    connection string says `ssl=true`. A Redis server names a cached script by its SHA-1, and the
    client sends that name back. No trust decision depends on it. For SQL Server and PostgreSQL,
    each project adds its own driver, which brings its own TLS. Npgsql uses TLS by default only if the
    server offers it.
  - CLI: `NuGet.Packaging` 7.6.0 with `NuGet.Common` and `NuGet.Configuration` (certificates, CMS signatures, RFC 3161 timestamps,
    CNG keys, SHA-1, SHA-256 and random numbers), `Newtonsoft.Json` (SHA-256), `System.Security.Cryptography.Pkcs` 10.0.16 and
    `System.Security.Cryptography.ProtectedData` 8.0.0 (DPAPI), which reads feed passwords on Windows.
    `NuGet.Packaging` also computes the SHA-512 content hash that compares an [audited package](../dependency-audit.md#dependency-confusion)
    with the one on a public feed.
  - CLI: [`super trace`](../trace-command.md) signs in to Azure with `Azure.Identity` 1.21.0, which brings `Azure.Core` 1.53.0,
    `Microsoft.Identity.Client` 4.83.1 with its `Extensions.Msal` package and `System.ClientModel` 1.10.0. They use the same
    cryptography as in App Insights above. Requests to Azure, Tempo and Jaeger use the TLS of the platform.
  - JSON and Config: `Corvus.Text.Json` 5.8.15 (random numbers). `System.Text.Json` 10.0.16, which
    most packages restore, uses them too.
  - Messaging: `RabbitMQ.Client` 7.2.2 and `Microsoft.Azure.Amqp` 2.7.0 (TLS, certificates),
    `Azure.Messaging.ServiceBus` 7.20.1 (HMAC-SHA-256 for its access tokens, random numbers) and
    `Azure.Core` 1.50.0 (certificates). `Confluent.Kafka` 2.16.0 has no such reference. It uses
    [its own OpenSSL](../kafka-client.md).

  `Pkcs`, `Microsoft.Bcl.Cryptography` and `Cng` also refer to MD5, SHA-1, DES, TripleDES and RC2.

  The list leaves out assemblies that the Robot supplies. Super builds against `UiPath.Workflow` and
  the `Microsoft.CodeAnalysis` packages that it needs. They refer to MD5 and SHA-1.
- **Azure Monitor's own connections.** The exporter sends statistics about itself, called Statsbeat,
  through its own HTTP clients. They use system defaults and ignore Super's proxy, `caBundle` and
  `minimumTls`. You can [turn them off](M.Super.AppInsights.Activities.md#traffic-that-the-azure-sdk-adds) before the Robot starts.
- **Proxy sign-in.** The proxy chooses the method. .NET answers a Digest challenge
  [with MD5](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Net.Http/src/System/Net/Http/SocketsHttpHandler/AuthenticationHelper.Digest.cs)
  unless the proxy asks for SHA-256. NTLM uses
  [MD4 and MD5](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-nlmp/5e550938-91d4-459f-b67d-75d70009e3f3).
  The build rule cannot see this. To avoid these hashes, change the methods that the proxy offers.
- **Random identifiers.** GUIDs, trace IDs and span IDs only have to be unique. Super never uses one
  as a key or a secret.
- **Other programs.** `super sbom` starts `dotnet restore` and `dotnet nuget verify`, and `super deps audit` starts `dotnet restore`.
  `super diff` and the batch commands start Git, which names its objects with SHA-1 or SHA-256. `super trace` can start `az` to get a token. The Robot,
  Studio and Orchestrator protect credential assets and their own connections.

## Planned

These open issues are expected to add cryptography. The check ignores this list. **Not decided** means
that the issue leaves it open. Key sizes are open too, except where the algorithm's name gives one.
**KMS** is a key management service such as Azure Key Vault or AWS KMS.

| Issue | Cryptography | Key source | Implementation | Runs in |
| --- | --- | --- | --- | --- |
| [#35](https://github.com/marius-bughiu/super-activities/issues/35) | Signed statements about a package, named by its SHA-256 | Key in a KMS, or `actions/attest` on GitHub | The KMS or GitHub signs | CLI, KMS and GitHub |
| [#36](https://github.com/marius-bughiu/super-activities/issues/36) | SHA-256 list of collected files, with an optional signature | Not decided | Platform for SHA-256. The signature is not decided | CLI |
| [#51](https://github.com/marius-bughiu/super-activities/issues/51) | Negotiate sign-in, which is Kerberos or NTLM | Not decided | Operating system | Robot |
| [#52](https://github.com/marius-bughiu/super-activities/issues/52) | TLS for HL7 messages, which do not use HTTP. FHIR sign-in reuses the OAuth code of #54 | Not decided | Not decided | Robot |
| [#56](https://github.com/marius-bughiu/super-activities/issues/56) | AES-256-GCM for fields, with data keys wrapped by the customer's key | Data key made on the Robot. Wrapping key in the customer's KMS | `AesGcm`. The KMS wraps the data key | Robot and KMS |
| [#97](https://github.com/marius-bughiu/super-activities/issues/97) | DPAPI for the offline outbox on Windows. Elsewhere an optional key | Windows user or machine profile. Elsewhere a configured key | Windows DPAPI. Not decided elsewhere | Robot |
| [#153](https://github.com/marius-bughiu/super-activities/issues/153), [#154](https://github.com/marius-bughiu/super-activities/issues/154) | TLS and sign-in for more message brokers | Credential assets for sign-in. TLS is not decided | The client library of each broker | Robot |
| [#144](https://github.com/marius-bughiu/super-activities/issues/144) | A signed package with evidence | Not decided | Not decided | Robot, CLI checks |
| [#148](https://github.com/marius-bughiu/super-activities/issues/148) | CMS signatures in PDF files, with optional RFC 3161 timestamps | PFX file, Windows certificate store or asset | Not decided. It depends on the PDF library | Robot |
| [#156](https://github.com/marius-bughiu/super-activities/issues/156) | XML signatures, Negotiate sign-in and the digest form of UsernameToken. That digest [is SHA-1](https://docs.oasis-open.org/wss-m/wss/v1.1.1/os/wss-UsernameTokenProfile-v1.1.1-os.html), which the rules forbid, so it needs a decision first | PFX file or Windows certificate store | `System.Security.Cryptography.Xml` | Robot |
| [#166](https://github.com/marius-bughiu/super-activities/issues/166) | Revocation checks and PFX files for the certificate activities | A password for PFX files | Platform | Robot |

The list leaves out feasibility studies (#58, #135 and #159) and issues that only reuse the hashes,
TLS settings or OAuth code above.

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

## SHA-1 in STIX identifiers

**Build STIX Bundle** gives an address, domain, URL, email address or file hash the identifier that
[STIX 2.1](https://docs.oasis-open.org/cti/stix/v2.1/os/stix-v2.1-os.html) describes in section 2.9. It is a
[version 5 UUID](https://www.rfc-editor.org/rfc/rfc9562#section-5.5), which is a SHA-1 of a fixed namespace and
the value. Other tools compute the same identifier for the same value, so another hash would break the exchange.
[One small file](../../src/Super.SecOps.Activities/Stix/StixSha1.cs) computes it and turns off CA5350 for that line.

- The identifier is a public name. It protects nothing and Super trusts nothing because of it.
- Two different values with the same identifier would be shown as one object by a platform. An attacker could
  prepare such a pair, but the pattern and the value in the bundle stay correct.
- If the operating system refuses SHA-1, the activity fails. It never uses another hash.
- **Extract IOCs** recognizes MD5 and SHA-1 values in a text by their length. It computes no hash.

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
- The policy does not reach the [OpenSSL of the Kafka client](../kafka-client.md#fips).

A CI job runs all test suites with the policy on. See [how to find the run and what it shows](../robot-compatibility.md#windows-fips-policy).

## Linux with the OpenSSL FIPS provider

This is untested and could follow if someone needs it. .NET uses the system's OpenSSL, so a test needs
an image where [the FIPS provider is active by default](https://docs.openssl.org/3.4/man7/fips_module/).
Run the same suites there. The provider [includes SHA-1 and not MD5](https://docs.openssl.org/3.4/man7/OSSL_PROVIDER-FIPS/).
The test would not cover the Kafka client, which [brings its own OpenSSL](../kafka-client.md#fips).
