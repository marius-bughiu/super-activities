# M.Super.SecOps.Activities

## Unreleased

- Add **Extract IOCs** to [find addresses, domains, URLs, email addresses, hashes, CVE identifiers and
  ATT&CK techniques](https://github.com/marius-bughiu/super-activities/blob/main/docs/ioc-toolkit.md) in a text,
  live or defanged.
- Add **Defang Indicators** and **Refang Indicators** to change the indicators in a text and nothing else.
- Add **Normalize URL** and **Classify Indicator** for single values.
- Add **Match Indicators** to compare indicators with a list, including IP ranges and subdomains.
- Add **Build STIX Bundle** and **Parse STIX Bundle** for STIX 2.1 with TLP 2.0 labels.
- Add **Get Server Certificate**, **Get Certificates From Store** and **Check Certificate Expiry** to
  [find certificates that end soon](https://github.com/marius-bughiu/super-activities/blob/main/docs/certificates.md).
  Get Server Certificate connects to the server in the step. No other activity uses the network.
- Bundle the Public Suffix List of 23 December 2026. A project can supply a newer file.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.SecOps.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.
