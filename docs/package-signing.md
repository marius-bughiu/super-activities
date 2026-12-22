# Package and DLL signing

**Accepted 2026-12-22 for [ENG-16](https://github.com/marius-bughiu/super-activities/issues/2).**

Keep NuGet.org repository signatures and use GitHub attestations to identify the release
workflow and commit. Defer NuGet author signatures and Windows Authenticode signatures.
The project has no confirmed requirement for either publisher policy. This decision adds
no certificate subscription or signing key to maintain.

## Which bytes to verify

NuGet.org [adds a repository signature](https://devblogs.microsoft.com/dotnet/introducing-repository-signatures/)
in `.signature.p7s` or countersigns an existing author signature. This changes the SHA-256
digest of the entire `.nupkg` while preserving the DLL bytes. Verify the archive attestation
against the GitHub release asset. For a NuGet.org download, check the repository signature
with `dotnet nuget verify --all` and verify the provenance of each extracted DLL against
the triggering release tag. See [verification instructions](../SECURITY.md#verify-a-release).

## When to reconsider

### NuGet author signatures

Revisit if consumers require an author certificate across mirrors. One potential source,
[SSL.com](https://www.ssl.com/products/software-integrity/signing-service/), lists individual
code signing at US$129 per year plus a cloud signing tier starting at US$15 per month.
Confirm the signer supports unattended NuGet package signing before purchase.

First rehearse signing the final packed archive, applying one RFC 3161 timestamp and
verifying both certificate chains against [NuGet.org requirements](https://learn.microsoft.com/en-us/nuget/reference/signed-packages-reference#signature-requirements-on-nugetorg).
Attest the resulting bytes. Test renewal and revocation recovery across every publishing
pipeline for the account before [registering the public certificate](https://learn.microsoft.com/en-us/nuget/create-packages/sign-a-package#register-the-certificate-on-nugetorg).
Once registered, every submission by that account must use a registered certificate.

### Windows Authenticode

Revisit if a Robot deployment requires a Windows publisher rule for DLLs.
[Azure Artifact Signing Basic](https://learn.microsoft.com/en-us/azure/artifact-signing/how-to-change-sku)
lists US$9.99 per month for 5,000 signatures. For [Public Trust](https://learn.microsoft.com/en-us/azure/artifact-signing/quickstart),
individual developers must be in the US or Canada and have an individual Azure billing
account. Organizations have separate eligibility rules. Maintainer eligibility is unverified.

Restrict the signing profile to the approved release job. [Sign and timestamp](https://learn.microsoft.com/en-us/azure/artifact-signing/how-to-signing-integrations)
each built DLL before packing, then verify the extracted DLLs against the target Windows
policy before generating the inventory and attestations. Azure issues three-day certificates.
Using them for NuGet author signing would also require proving that certificate registration
and renewal work with that rotation schedule.
