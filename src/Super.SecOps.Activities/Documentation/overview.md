Use these activities to work with indicators of compromise (IOCs) such as addresses, domains, URLs
and file hashes. They find indicators in reports and tickets, make them safe to share, compare them
with your lists and exchange them as STIX 2.1. They work offline. Three more activities find certificates
that end soon. Of all activities, only **Get Server Certificate** makes a connection. The package works in
Windows and cross-platform projects without Super Initialize. Verification on a live Robot and in
Studio is pending.

## Choose an activity

- [Extract IOCs](activities/ExtractIocs.md) finds the indicators in a text.
- [Defang Indicators](activities/DefangIndicators.md) writes `hxxps://login[.]example` instead of a
  link that people can click.
- [Refang Indicators](activities/RefangIndicators.md) restores the live form.
- [Normalize URL](activities/NormalizeUrl.md) gives equal URLs equal text and names the registered domain.
- [Classify Indicator](activities/ClassifyIndicator.md) tells what a single value is.
- [Match Indicators](activities/MatchIndicators.md) compares indicators with a block list or allow list.
- [Build STIX Bundle](activities/BuildStixBundle.md) and [Parse STIX Bundle](activities/ParseStixBundle.md)
  exchange indicators with a threat intelligence platform.
- [Get Server Certificate](activities/GetServerCertificate.md) reads the certificate of a TLS server and reports
  every problem.
- [Get Certificates From Store](activities/GetCertificatesFromStore.md) lists the certificates in a Windows store.
- [Check Certificate Expiry](activities/CheckCertificateExpiry.md) sorts certificates by the days that are left.

## Use an indicator

Most activities return or accept `Super.SecOps.Activities.Indicator`.

| Property | Meaning |
| --- | --- |
| `Type` | `IPv4`, `IPv6`, `Domain`, `Url`, `Email`, `Md5`, `Sha1`, `Sha256`, `Cve` or `AttackTechnique` |
| `Value` | The text as the source has it |
| `Normalized` | Live value in one standard form. Use it for comparisons and requests to other tools. |
| `Offset` | Position in the text, starting at 0 |
| `IsDefanged` | True if the source used `hxxp`, `[.]` or a similar form |
| `Hints` | Reasons to look twice, such as `NonPublicHost`, `LikelyFileName` or `MixedScripts` |

`Normalized` holds live addresses. Use **Defang Indicators** before you put them into a mail or ticket.

The [online guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/ioc-toolkit.md)
explains every hint, the known mistakes, the Public Suffix List and the STIX details.

## Use a certificate

The certificate activities return `Super.SecOps.Activities.CertificateInfo`. `IsValid` is true only if `Problems` is
`None`. An invalid certificate does not fail a step, and revocation is not checked. The
[certificate guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/certificates.md) explains the
problems and the limits.
