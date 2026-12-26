# Find certificates that end soon

Three activities of `M.Super.SecOps.Activities` read the certificates of servers and Windows stores and tell which
ones end soon. Public TLS certificates get shorter lives. New ones may last at most
[200 days since 15 March 2026, 100 days from 15 March 2027 and 47 days from 15 March 2029](https://cabforum.org/2025/04/11/ballot-sc081v3-introduce-schedule-of-reducing-validity-and-data-reuse-periods/).

| Activity | Purpose |
| --- | --- |
| [Get Server Certificate](../src/Super.SecOps.Activities/Documentation/activities/GetServerCertificate.md) | Reads the certificate of one TLS server and reports every problem |
| [Get Certificates From Store](../src/Super.SecOps.Activities/Documentation/activities/GetCertificatesFromStore.md) | Lists the certificates in a Windows store |
| [Check Certificate Expiry](../src/Super.SecOps.Activities/Documentation/activities/CheckCertificateExpiry.md) | Sorts certificates by the days that are left and returns those that end soon |

[Runs on a Robot and in Studio](robot-compatibility.md#check-the-certificate-activities) are still open.

## Create renewal tickets

1. Put the names of your servers into a list or a DataTable.
2. Use **For Each** with **Get Server Certificate** in a **Try Catch**. Add **Certificate** to a
   `List(Of Super.SecOps.Activities.CertificateInfo)`. In the catch, keep the name and the error message for the
   report. A server that does not answer has no certificate in the list.
3. On a Windows Robot, add the results of **Get Certificates From Store** if you want them in the same report.
4. Give the list to **Check Certificate Expiry**. Set **Warning days** to the time that your team needs.
5. Create one ticket for each item of **Expiring**. `Sha256Thumbprint` names the certificate. Use it to avoid a second
   ticket for the same one.

Check the **Problems** column too. A certificate with the wrong name can have many days left.

## Read the result

`CertificateInfo` has the subject, names, issuer, dates in UTC, key, signature, thumbprints and chain.
`IsValid` is true only if `Problems` is `None`.

| Problem | Meaning |
| --- | --- |
| `Expired`, `NotYetValid` | The date is outside the validity of the certificate. |
| `WrongName` | The certificate does not cover **Server name**. Only for servers. |
| `SelfSigned` | The certificate signed itself and the robot does not trust it. |
| `UntrustedRoot` | The robot found the last issuer and does not trust it. |
| `IncompleteChain` | An issuer is missing. Either the server does not send an intermediate certificate, or the robot does not know the root. |
| `IssuerNotInDate` | The certificate of an issuer has ended or starts later. |
| `BadSignature` | A signature is wrong or uses a weak algorithm. |
| `WrongUsage` | The certificate is not meant for servers, or an issuer may not issue it. |
| `Other` | See `ChainStatus`, which has the names that .NET uses. |

One certificate can have several problems. The operating system decides about trust, so another computer can come to
another result. An internal certificate is valid only where your internal root is installed.

## Know the limits

- **An invalid certificate does not fail the step.** Check **Is valid**. The step fails when there is no answer, no TLS or
  no complete handshake.
- **Revocation is not checked.** A revoked certificate can be valid here.
- **The connection is direct.** The activity uses no proxy and ignores Super's [network settings](outbound-http.md).
- **STARTTLS is not supported.** Use a port that starts with TLS, such as 443, 465, 636, 993 or 8443.
- The operating system chooses the TLS versions. A server that offers only older ones fails the step.
- The activity sends no client certificate. A server that requires one can end the handshake, and then the step fails.
- A name can have several servers. The step reads the certificate of the first address that accepts a connection. To check one of them, set
  **Host** to its address and **Server name** to the name.
- Certificate stores exist only on Windows. On other systems the step fails, because an empty list would look like a
  machine without certificates.
- A new Windows machine does not have every public root. Windows can
  [add a missing one](https://learn.microsoft.com/en-us/windows/win32/api/wincrypt/nf-wincrypt-certgetcertificatechain) while it checks
  a certificate. With .NET 8 and later the step does not allow this, because .NET has one setting for this and for the download
  of issuers. A good certificate can then have `IncompleteChain`. Install the root on the Robot in this case.
- Certificates in files, Azure Key Vault and other vaults are not supported.

The activity sends the server name, as every TLS client does, and nothing after the handshake. It does not open the
addresses in a certificate. The system itself can still download a missing issuer from the address in the certificate
in two cases:

- On macOS with every version of .NET. macOS does it before .NET applies the setting against it.
- With .NET 6 on every operating system, because .NET 6 has no setting against it here. It also cannot refuse to resume an earlier
  TLS session, so the step can return the certificate from before a renewal. The tests do not run on .NET 6.

A slow download does not hold the step. **Timeout** or a cancellation ends the step and closes the connection. The system can
go on with the download for a while.

The names in a certificate are text of its owner. Treat them like other text of a stranger when you write them into a
spreadsheet, a mail or a web page.
