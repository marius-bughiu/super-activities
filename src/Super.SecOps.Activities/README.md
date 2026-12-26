![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.SecOps.Activities

Work with indicators of compromise in UiPath without a network connection, and find certificates that
end soon. **Extract IOCs** finds
addresses, domains, URLs, email addresses, hashes, CVE identifiers and MITRE ATT&CK techniques in a
text, also when they are defanged. Seven more activities defang, compare and exchange them. **Get Server
Certificate** is the only activity that makes a connection. The package
works in Windows and cross-platform projects without Super Initialize.

## Check a report

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the
   Studio designer dependency and install this package.
2. Read the report as text. Add **Extract IOCs** and bind **Text**.
3. Add **Match Indicators**. Bind **Indicators** to the result and **List** to your block list, which
   can be a DataTable. Ranges such as `203.0.113.0/24` and names such as `*.example.com` work.
4. Add **Defang Indicators** before you send the result to people. `https://login.example.com`
   becomes `hxxps://login[.]example[.]com`.
5. Use **Build STIX Bundle** to hand new indicators to a threat intelligence platform.

The [sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/ioc-report) has
this workflow and a report to try it with.

| Activity | Purpose |
| --- | --- |
| Extract IOCs | Finds indicators and returns them as an array and a DataTable |
| Defang Indicators, Refang Indicators | Change the indicators in a text and nothing else |
| Normalize URL | Gives equal URLs equal text, with Punycode and the registered domain |
| Classify Indicator | Tells what a single value is |
| Match Indicators | Compares with a list, including IP ranges and subdomains |
| Build STIX Bundle, Parse STIX Bundle | Write and read STIX 2.1 with TLP 2.0 labels |
| Get Server Certificate | Reads the certificate of a TLS server and reports every problem |
| Get Certificates From Store | Lists the certificates in a Windows store |
| Check Certificate Expiry | Sorts certificates by the days that are left and returns those that end soon |

## Find certificates that end soon

1. Add **Get Server Certificate** to a loop over your servers and collect **Certificate** in a list. On Windows, you can
   use **Get Certificates From Store** instead.
2. Give the list to **Check Certificate Expiry** and set **Warning days**.
3. Create a ticket for each item of **Expiring**.

An invalid certificate does not fail the step, so check **Is valid**. Revocation is not checked. The
[certificate guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/certificates.md) lists the
problems and limits.

## Know the limits

- Extraction makes mistakes. `build.rs` can be a file or a Serbian domain, and four numbers can be a version.
  Let a person check the result before it blocks anything. The [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/ioc-toolkit.md#know-the-mistakes)
  lists the known cases and the results of the test corpus.
- The indicator activities never open, resolve or look up an indicator. They cannot tell whether it is malicious.
- STIX patterns with more than one comparison are returned and not evaluated.
- The package has a copy of the [Public Suffix List](https://publicsuffix.org) under the MPL 2.0. New domain
  endings need a new package version or your own copy of the file.

Runs on a licensed Robot and in Studio are still open for the [indicator](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#check-the-ioc-activities)
and the [certificate](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#check-the-certificate-activities) activities.

## Package reference

Open `content/docs/overview.md` in the package for the reference of each activity. Studio
versions that mirror package docs also expose this file at
`.local/docs/packages/M.Super.SecOps.Activities/overview.md`.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.SecOps.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.SecOps.Activities.dll` against the release workflow and commit.
