# Work with indicators of compromise

`M.Super.SecOps.Activities` reads indicators of compromise (IOCs) from reports, mails and tickets,
makes them safe to share, compares them with your lists and exchanges them as STIX 2.1. No activity
on this page uses the network. Run the [sample](../samples/ioc-report/README.md) for a first look. Each activity has a
[reference page](../src/Super.SecOps.Activities/Documentation/overview.md).

[Runs on a Robot and in Studio](robot-compatibility.md#check-the-ioc-activities) are still open.

## Find indicators

**Extract IOCs** returns one entry for each distinct value.

| Type | Examples | Normalized form |
| --- | --- | --- |
| `IPv4` | `203.0.113.5`, `203[.]0[.]113[.]0/24`, `0313.0.0161.5` | Four decimal numbers. A range starts with its first address. |
| `IPv6` | `2001:DB8::5`, `[2001:db8::5]:443`, `fe80::1%eth0` | [RFC 5952](https://www.rfc-editor.org/rfc/rfc5952) without zone |
| `Domain` | `login.example.com`, `bücher.example` | Lower case and Punycode |
| `Url` | `hxxps://login[.]example/a`, `evil[.]example/a` | Lower-case scheme and host, no default port, no `.` or `..`, a user name escaped as in browsers |
| `Email` | `ops@example.com`, `ops[at]example[.]com` | Lower case |
| `Md5`, `Sha1`, `Sha256` | 32, 40 or 64 hexadecimal digits | Lower case |
| `Cve` | `CVE-2026-31337` | Upper case |
| `AttackTechnique` | `T1566.002` | [MITRE ATT&CK](https://attack.mitre.org) technique or sub-technique |

URLs use one of the schemes http, https, ws, wss, ftp, ftps, sftp, ssh, telnet, smb, ldap, ldaps, rmi, tcp and udp.
A domain needs an ending in the [Public Suffix List](#update-the-public-suffix-list). An ATT&CK or CVE
identifier only has to look right. The activity does not know which ones exist.

The defanged forms are `hxxp`, `h**p`, `fxp`, `[.]`, `(.)`, `{.}`, `[dot]`, `(dot)`, `[.com]`, `\.`, `[@]`, `[at]`,
`(at)`, `[:]` and `[://]`, with or without a space around the brackets. A bare ` dot ` between words is not
recognized, because it also occurs in ordinary sentences.

In a host, bold, italic, circled and full-width letters are read as the plain ones, as browsers do. Behind the host
they name another page, so `/Ａ` becomes `/%EF%BC%A1`. Soft hyphens, zero-width spaces and non-breaking hyphens
are different. They usually come from the layout of a report and not from the URL, so they are left out or
become a plain hyphen everywhere. Look for the hint `HiddenCharacters`.

### Read the hints

**Hints** can have several of these values.

| Hint | Meaning |
| --- | --- |
| `NonPublicHost` | Private, reserved, documentation or multicast address in the [IANA registries](https://www.iana.org/assignments/iana-ipv4-special-registry), a reserved name such as `.local` or `.example`, or a name without a dot. A range has the hint only if none of its addresses is public. |
| `UnlistedSuffix` | The domain ending is not in the Public Suffix List |
| `LikelyFileName` | `setup.zip` or a name behind a folder |
| `LikelyVersion` | Four numbers behind a word such as `version`, in `Chrome/120.0.0.0`, or in `Server 11.2.0.4 and earlier` at the end of a clause |
| `LikelyCodeOrProse` | `System.IO`, `$env.name`, `name()`, a missing space after a full stop or a commit hash |
| `UnusualAddressForm` | An IPv4 address in octal, hexadecimal or fewer than four parts |
| `InternationalName` | The name has letters outside ASCII |
| `MixedScripts` | One label mixes Latin with similar letters, such as a Cyrillic `а` |
| `HiddenCharacters` | The source had zero-width characters, soft hyphens or direction marks inside |
| `AssumedScheme` | A URL without a scheme. The normalized value starts with `http://`. |

`LikelyFileName`, `LikelyVersion` and `LikelyCodeOrProse` values are left out unless you set **Include
uncertain values**. Brackets such as `setup[.]zip` or a scheme such as `hxxp` overrule them.

A look-alike name that uses one foreign script only, such as five Cyrillic letters, gets `InternationalName`
and not `MixedScripts`. Look at every international name in a phishing report.

### Know the mistakes

The [test corpus](../tests/Super.SecOps.Activities.Tests/Corpus) has eleven texts with 115 labelled
indicators. All of them are found and five other values are reported too, which is a recall of 100%
and a precision of 95.8%. CI fails below 99% and 95%.

The texts were written for this project in the style of public reports. They use invented and
documentation values. The engine was tuned on them, so expect more mistakes in real reports.
Measure it on some of your own texts before you rely on it.

| Text | What happens |
| --- | --- |
| `Agent 7.4.1.2` | Reported as an IPv4 address, because no word says that it is a version |
| `build.rs`, `parser.pl`, `x.id` | Reported as domains. The endings belong to Serbia, Poland and Indonesia. |
| `Evil.Com` | Left out, because the capital letters look like code |
| `evil dot com` | Left out |
| `https://exa` + line break + `mple.com` | Two lines are not joined. Text from a PDF often has such breaks. |
| `198.051.100.010` | Read as octal, as browsers do, and reported as `198.41.100.8` with `UnusualAddressForm`. Some logs pad decimal numbers with zeros. |
| `Host 203.0.113.5 and later, others` | Left out, because it looks like the version of a product with a capital letter |
| `2001:db8::1-2001:db8::9` | Left out. Only IPv4 ranges can have a hyphen. |
| `https://a.example,ops@example.com` | One URL with the host `example.com`, as in browsers. Attackers hide the real host like this. Put spaces between the entries of a list. |
| `https://a.example/?u=https://b.example/` | One URL. The address inside it is not listed on its own. |
| `https://example.com/❤` + space | Reported without the heart. Posts often put an emoji directly behind a URL. In the middle, as in `/a❤b`, it stays. |
| `user=ana@example.com` | Reported as `ana@example.com`, because logs and queries put a key in front. `$`, `/`, `{` and other signs that RFC 5322 also allows end the user name too. **Classify Indicator** reads the whole text as the address, except for a quotation mark, a hyphen or `//` in front. |
| `bounce+ana=example.com@list.example` | One address, like those that start with `SRS0=` or `prvs=`. Mail servers use them to receive errors. The address of the reader inside it is not listed on its own. |
| `first..last@example.com` | Only the domain is reported. Two dots in a row are not valid in front of the at sign. |
| `Server.corp` | Left out, because `corp` is not a public ending. **Classify Indicator** accepts it. |

Never block automatically what this activity finds. A report also names the victim, the vendor
and the pages of the security company. Remove them with an allow list in **Match Indicators**.

### Treat the text as hostile

Attackers write the mails and pages that you analyze. The activities assume that.

- The search needs no regular expressions. Its time grows with the length of the text only, whatever the
  text contains. [Tests](../tests/Super.SecOps.Activities.Tests/ExtractionTests.cs) run it on a million brackets,
  dots, colons and similar characters.
- **Extract IOCs**, **Defang Indicators** and **Refang Indicators** accept 4,000,000 characters, and invisible
  ones count. The characters of a defanged form such as `[.]` count as one, so **Refang Indicators** can read
  everything that **Defang Indicators** writes. **Parse STIX Bundle** accepts 50,000,000. Errors name the length
  or position and never quote the text.
- `Value` and `Normalized` are still the attacker's text. Defang them before you show them. Do not
  build a command line, a SQL statement or a spreadsheet formula from them.

An attacker can also hide an indicator, for example in a picture or with the word `version` in front.
An empty result does not prove that a mail is harmless.

## Share indicators

**Defang Indicators** changes the scheme, the dots of the host, the at sign and the colons of IPv6
addresses. The path stays, so that readers can still compare it. Only URLs inside the path or query change
too, because the target of a redirect or archive link is often the malicious one. An address there
stays live when it has no scheme, as in `?user=ops@example.com`, or a percent-encoded one, as in `https%3A%2F%2F`.

**Refang Indicators** returns the
same text again. This holds for every type and is [tested](../tests/Super.SecOps.Activities.Tests/DefangTests.cs)
together with random texts. The exception is a text that mixed live and defanged forms before. Refang makes all
of them live.

## Compare indicators

**Match Indicators** compares normalized values. Both inputs can be defanged or use different
spellings. A URL and an email address also match an entry for their host. IP ranges cover the
addresses inside and `*.example.com` covers the names below `example.com`. The most specific entry
wins. An IPv4 address equals its IPv6 form `::ffff:203.0.113.5`.

A value with a port, such as `203.0.113.5:4444` in a log, counts as a URL with that host. In the list, such
an entry covers only `http://203.0.113.5:4444/`. Write the address alone to cover every port.

The list can have several hundred thousand entries. It is read again in every call, so pass all
indicators at once instead of calling the activity in a loop.

## Update the Public Suffix List

The [Public Suffix List](https://publicsuffix.org) tells which endings exist and where a registered
domain starts. The package has an unmodified copy under the
[Mozilla Public License 2.0](https://www.mozilla.org/MPL/2.0/). The activities never download a newer one.

Set **Public Suffix List file** to use your own copy, for example after a new ending has appeared.

1. Download `https://publicsuffix.org/list/public_suffix_list.dat` at most once a day, as its
   maintainers ask, and store it in a folder that robots can only read.
2. Set the input in each activity that has it. A changed file is read again.

An incomplete file, such as the sign-in page of a proxy, is an error. Extraction uses the rules of the
registries only. **Registrable domain** in **Normalize URL** also uses the private section, where each
customer of a provider such as `github.io` counts as a separate owner. **Match Indicators** and the
STIX activities always use the copy in the package.

## Exchange STIX 2.1

**Build STIX Bundle** follows the [OASIS standard](https://docs.oasis-open.org/cti/stix/v2.1/os/stix-v2.1-os.html).
The tests validate its output with the [OASIS JSON schemas](../tests/Super.SecOps.Activities.Tests/Data/stix2.1),
including their formats.

| Indicator | Objects in the bundle |
| --- | --- |
| Address, domain, URL, email address or hash | Observable, `indicator` with a pattern, and a `related-to` relationship |
| `Cve` | `vulnerability` with an external reference |
| `AttackTechnique` | `attack-pattern` with an external reference to MITRE ATT&CK |

- Observables have the [deterministic identifiers](security/cryptography.md#sha-1-in-stix-identifiers) of the
  standard. The same address has the same identifier in every tool that follows it. Other objects have random ones.
- An observable can only have a name of [RFC 5890](https://www.rfc-editor.org/rfc/rfc5890). `_dmarc.example.com`, a name
  with an emoji and an email address with such a name or with letters outside ASCII get the `indicator` alone. A strict
  platform accepts the bundle then, and nothing is lost, because the pattern has the value.
- A range becomes a pattern with `ISSUBSET`.
- Times have milliseconds, as most tools expect. **Valid until** has to be at least one millisecond after **Valid from**.
- An `Indicator` that your workflow creates itself is checked again. An invalid value is an error.
- The labels are the [TLP 2.0 objects](https://github.com/oasis-open/cti-stix-common-objects/tree/main/extension-definition-specifications/tlp-2.0)
  of OASIS. A platform that only knows TLP 1.0 can ignore them. Check this before you send restricted data.
- An IPv6 address such as `::ffff:203.0.113.5` is written as `::ffff:cb00:7105`. The schemas reject the first form.

**Parse STIX Bundle** also reads bundles of other producers and responses of a TAXII 2.1 server. It returns the
pattern of each indicator and reads the value of patterns such as `[url:value = 'https://example.com/']`.
Patterns with `AND`, `OR`, `LIKE` or `MATCHES` are returned without a value. When a bundle has several versions
of an object, only the one with the latest `modified` counts. It does not validate the bundle
against the schemas and does not check who created it.

The object or property says which type a value has. The `domain-name` object `T1566` stays a domain, and an MD5 hash
can consist of digits only. There are two exceptions. Some feeds declare an address as a domain or the other way
round, and such a value gets its real type. A public ending such as `co.uk` is skipped, because a block list
could apply it to every name below.

No platform has been tested with these bundles yet. Import one into a test instance first.

## Maintain the package

- [update_psl.py](../tools/secops/README.md) replaces the Public Suffix List. Run it before each release.
- Add a text and its `.tsv` file to the corpus for each reported mistake. Use documentation values and
  never copy text from a vendor report. Raise the floors in
  [CorpusTests](../tests/Super.SecOps.Activities.Tests/CorpusTests.cs) when the results improve.
- `Indicator` is the contract for later SecOps features. Add new types and hints at the end of their
  enumerations and keep the numbers.
