# Decision on the Kafka client and its OpenSSL

**Decision for [#128](https://github.com/marius-bughiu/super-activities/issues/128).** Merging this
page accepts it. `M.Super.Messaging.Kafka.Activities` uses
[Confluent.Kafka 2.16.0](https://www.nuget.org/packages/Confluent.Kafka/2.16.0). That client calls
librdkafka, a native library with its own OpenSSL.

The [cryptography rules](security/cryptography.md#rules) require this record, because OpenSSL inside
librdkafka is not the operating system's library. The decision covers this one package. The RabbitMQ
and Service Bus clients use the TLS of .NET.

## What OpenSSL does

- **TLS** to the brokers. **Kafka Connection** turns it on by default. The client checks the server's
  certificate and host name. It [turns off SSL 3](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_ssl.c)
  and sets no minimum version of its own. It trusts the current user's `Root` store on Windows. On
  Linux and macOS it looks for the usual certificate files, such as `/etc/ssl/certs/ca-certificates.crt`.
- **SCRAM-SHA-256** and **SCRAM-SHA-512** for sign-in, if you choose them. OpenSSL derives the key from
  the **Password** input. The broker sets the number of rounds. librdkafka
  [refuses more than 1,000,000](https://github.com/confluentinc/librdkafka/blob/v2.16.0/src/rdkafka_sasl_scram.c)
  and has no minimum.

With **Plain**, the client sends the password itself. Keep **Use TLS** on for every method.

## Alternatives

| Option evaluated on 2026-12-23 | Reason for the choice |
| --- | --- |
| Confluent.Kafka 2.16.0 | Runs on .NET 6, 8 and 10 and adds no `System.Diagnostics.DiagnosticSource`. It contains a simulated cluster, so every CI leg can test commits and rebalances. The cost is a native library with its own OpenSSL. |
| [Confluent.Kafka 4.4.0 beta](https://www.nuget.org/packages/Confluent.Kafka/4.4.0-beta.1) | A new client with another native library. Confluent does not recommend it for production yet. |
| [Dekaf 1.36.1](https://www.nuget.org/packages/Dekaf/1.36.1) | MIT and written in C# without a native library. Its version for .NET 8 needs `Microsoft.Extensions.Logging.Abstractions` 10, which brings the `DiagnosticSource` 10 that [fails in some hosts](app-insights-exporter.md#binding-experiment). Version 1.0 is from July 2026. We have not tested it. |
| librdkafka with the system's OpenSSL | The published package has no such build. Super would have to build and update native files for each platform. |

Look at Dekaf again if the native library causes trouble on a Robot, or when the `DiagnosticSource`
conflict is solved.

## Security updates

Updates of Windows or Linux do not reach this OpenSSL. A fix arrives only with a new version of
`librdkafka.redist`. The NuGet audit and Dependabot know the NuGet package, not the libraries inside it.

| Files in 2.16.0 | OpenSSL | curl |
| --- | --- | --- |
| Linux and macOS, inside librdkafka | 3.5.8 from 25 August 2026 | 8.22.0 |
| Windows, as separate DLLs | 3.6.3 from 9 June 2026 | 8.21.0 |

The files themselves contain these versions, except curl 8.22.0. That one is from the
[changelog](https://github.com/confluentinc/librdkafka/blob/v2.16.0/CHANGELOG.md).

**The Windows files are behind.** OpenSSL 3.6.4 [fixes several flaws](https://openssl-library.org/news/vulnerabilities/).

- CVE-2026-75803 is rated Low. A program can accept a forged empty message if it calls `EVP_Cipher()` with
  ChaCha20-Poly1305 or AES-OCB. librdkafka does not call that function. OpenSSL's own TLS library does,
  and the advisory does not say whether TLS connections are affected.
- CVE-2026-18798 is rated Moderate and concerns QUIC servers. The Kafka client is neither a server nor does it
  use QUIC.

Until an update is available, you can run Kafka jobs on a Linux Robot or accept the risk.

## FIPS

- The package has no FIPS provider for OpenSSL. By default the client therefore does not run in a FIPS mode.
- The [Windows FIPS policy](security/cryptography.md#windows-fips-policy) does not reach this OpenSSL.
- librdkafka can load a provider that you install yourself, through `ssl.providers` in **Client settings**.
  We have not tested that.

If your policy requires a validated module, do not use this package without your own assessment.

## Licenses

- Confluent.Kafka is Apache-2.0 and librdkafka is BSD-2-Clause.
- `librdkafka.redist` has a license link instead of a license name, so the
  [license checks](../.github/workflows/dependencies.yml) have an exception for the version that we reviewed. Its
  license file covers librdkafka and the source code copied into it. It does not mention OpenSSL, curl, zlib,
  Zstandard or Microsoft's C++ runtime, which are in the package too.
- Super does not put any of these files into its own package. NuGet downloads them from nuget.org for your
  project. The [notices](../src/Super.Messaging.Kafka.Activities/THIRD-PARTY-NOTICES) of the Kafka package name them
  nevertheless.

## When the version changes

1. Read the [librdkafka changelog](https://github.com/confluentinc/librdkafka/blob/master/CHANGELOG.md) and compare
   the OpenSSL versions with the [OpenSSL advisories](https://openssl-library.org/news/vulnerabilities/). Update the
   table above. The Windows files can have another version than the others.
2. List the files under `runtimes` in the new package. Compare them with `NATIVE` in the
   [notices check](../tools/release-checks/notices.py) and with the platforms in the [messaging guide](messaging.md#the-native-library).
3. Read the license files of the new package again. Then change the version of the exception in the
   [workflow](../.github/workflows/dependencies.yml) and in the [license check](../tools/dependencies/licenses.py).
4. Run the [Kafka tests](../tests/Super.Messaging.Kafka.Activities.Tests). They load the library from the package
   folder, as a workflow host does, and use the simulated cluster.
5. Check the CI job **Integration tests (Kafka and RabbitMQ)**, and the Kafka step in the Windows **Activity tests**.
6. Repeat the [checks on a Robot](robot-compatibility.md#verify-messaging-on-a-licensed-test-robot).
