# Send security events to a syslog receiver

The [Security Event Forwarder](security-events.md) in `M.Super.Siem.Activities` can send its records as syslog messages
([RFC 5424](https://datatracker.ietf.org/doc/html/rfc5424)) over TLS. Use it for a SIEM in your own network that accepts no
other input, directly or through a relay such as rsyslog or syslog-ng. The text of a message is the JSON record, or CEF for
ArcSight, or LEEF for QRadar.

No event has been sent to a real receiver yet. The automated tests use a
[receiver of their own](../tests/Super.Siem.Activities.Tests/SyslogServer.cs) and compare the text with the published formats.
The open checks are [listed here](robot-compatibility.md#verify-the-syslog-destination).

## Set it up

1. Set up a TCP input with TLS at the receiver. Its certificate must contain the DNS name or the IP address that the
   Robots use. The Robot must trust its [certificate authority](#certificates).
2. Turn on the forwarder as in the [first steps](security-events.md#turn-it-on-in-a-test-deployment).
   You can leave out the folder. We recommend keeping it, because the files survive an outage of the receiver.
3. Set this variable in the environment of the Robot and restart it. You can also use the protected
   [machine file](machine-configuration.md).

   ```text
   SUPER_SIEM_SYSLOG_ADDRESS=tls://siem.example.com:6514
   ```

4. For CEF or LEEF, also name the format. This example is for a receiver that wants LEEF and one message per line:

   ```text
   SUPER_SIEM_SYSLOG_FORMAT=leef
   SUPER_SIEM_SYSLOG_FRAMING=newline
   ```

5. Run a workflow with **Test Security Sink** after **Super Initialize**. **Delivered** is true when the receiver has
   read the test event. Then look for the event `test` in your SIEM, because syslog reports no
   [message that the receiver could not use](#what-syslog-does-not-tell).

**Check Super Connections** checks HTTP destinations only, so it does not list syslog.

### Settings

Set the keys in the environment or in the machine file. Projects, assets and workflows cannot set them.

| Variable | Default | Meaning |
| --- | --- | --- |
| `SUPER_SIEM_SYSLOG_ADDRESS` | None | `tls://` or `tcp://`, the host and the port. Without a port, `tls://` uses 6514. |
| `SUPER_SIEM_SYSLOG_FORMAT` | `json` | `json`, `cef` or `leef` |
| `SUPER_SIEM_SYSLOG_FRAMING` | `octet-counting` | `octet-counting` sends the length before each message, as [RFC 5425](https://datatracker.ietf.org/doc/html/rfc5425) requires for TLS. `newline` ends each message with a line break. Use it if the receiver expects lines. A wrong choice shows as numbers in front of the messages, or as many messages in one. |
| `SUPER_SIEM_SYSLOG_FACILITY` | `16` | Number of the syslog facility, 0 to 23. 16 is `local0`. |
| `SUPER_SIEM_SYSLOG_MAX_BYTES` | `8192` | Longest message in bytes, 4,096 to 65,536. Set the same limit at the receiver. |

### Certificates

Super always checks the certificate of the receiver, its name and its dates. No setting turns this off. It uses TLS 1.2 or 1.3.

- **A private authority.** Add its certificate to the trust store of the operating system. You can instead name a PEM
  file with `caBundle` in the [outbound HTTP settings](outbound-http.md#trust-private-services-and-present-a-client-certificate).
- **A client certificate.** If the receiver asks for one, Super presents the `clientCertificate` of the same settings.
- **Only TLS 1.3.** Set `minimumTls` in the same settings to `1.3`.

These settings also apply to the other destinations of Super that use them. Their proxy does not apply. Syslog always connects to
the receiver directly, so let the firewall pass this port.

### Plain TCP

`tcp://siem.example.com:514` sends the records without encryption and without a check of the receiver. Everybody on the network
path can read and change them, with the names of users, machines and processes. Use it only on a network that you trust,
for example to a relay on the same computer that forwards with TLS. The port is required.

UDP is not available. It loses messages without a sign.

## What arrives

A message has the header of RFC 5424 and then the text in the chosen format:

```text
<134>1 2026-03-19T10:15:30.125Z ROBOT01 super-activities 4711 http.request - {"io.github.marius_bughiu.super.security.time":"2026-03-19T10:15:30.1250000Z", ...}
```

| Part | Value |
| --- | --- |
| Priority | The facility times 8, plus the severity |
| Time | Time of the action in UTC with milliseconds. The record has seven decimals. |
| Host | `host.name` of the record. An underscore replaces each character that syslog does not allow. |
| Application | `super-activities` |
| Process | ID of the Robot executor. Orchestrator events have none. |
| Message ID | The [name of the event](telemetry/security/1.2.0.md#event-names) |
| Structured data | None. The job is in the text, because a private element needs a registered number. |

| Events | Syslog severity | CEF and LEEF severity |
| --- | --- | --- |
| `run.faulted`, `policy.rejected`, `policy.unavailable`, `policy.gap`, and `run.completed` with the outcome `Aborted` or `Terminated` | 3, error | 7 |
| Other events with the outcome `Faulted`, and `ai.budget` | 4, warning | 5 |
| All others | 6, informational | 3 |

A record that does not fit into the limit loses inputs and business properties first and then other long texts. Whole fields
are left out, and `security.omitted_fields` says how many. A message is never split.
The files and the other destinations keep the whole record.

### JSON

The text is the [record](telemetry/security/1.2.0.md) as in the files. It is pure ASCII, with `\u` escapes for other characters.

### CEF

The text follows the Common Event Format of ArcSight, `CEF:0`. The device vendor is `Super`, the product `Super Activities` and the
version that of the package. The event class ID is the name of the event. `rt` is the time of the action.
Super escapes backslashes, equals signs and line breaks in values. Other control characters become spaces.

| Key | Column | Label or note |
| --- | --- | --- |
| `externalId` | `EventId` | Use it to remove duplicates |
| `outcome` | `EventOutcome` | `Closed` [does not always mean success](telemetry/security/1.2.0.md#outcomes) |
| `dvchost` | `HostName` | |
| `dvcpid` | `ExecutorPid` | |
| `suser` | `UserName` | |
| `sourceServiceName` | `ServiceName` | Name of the process in Orchestrator |
| `src` | `OrchestratorClientIp` | IPv4 only |
| `act` | `OrchestratorAction` | |
| `msg` | `OrchestratorMessage` | |
| `reason` | `ExceptionType` | |
| `reason` | `AiErrorType` | If there is no exception type |
| `reason` | `PolicyReason` | If there is none of the two above |
| `cfp1` | `ActivityDurationMs` | `Duration in milliseconds` |
| `cs1` | `JobKey` | `Job key` |
| `cs2` | `ActivityDisplayName` | `Step` |
| `cs3` | `ActivityClrType` | `Activity class` |
| `cs4` | `EventLabel` | `Business event` |
| `cs5` | `FolderName` | `Folder` |
| `cs6` | `RobotName` | `Robot` |

The [list of columns](sentinel.md#columns) shows the field of the record behind each column. Every other field has the key
`SuperActivities` plus its column, such as `SuperActivitiesTraceId`. So does a value that is longer than
the CEF dictionary allows. `SuperActivitiesActivityArguments` and `SuperActivitiesProperties` hold recorded inputs and business
properties as JSON.

### LEEF

The text follows [LEEF 2.0](https://www.ibm.com/docs/en/SS42VS_DSM/com.ibm.dsm.doc/b_Leef_format_guide.pdf) of QRadar, with the same
vendor, product, version and event ID. A tab separates the attributes, and the header names it as `x09`. `devTime` is the
time of the action in milliseconds and `sev` the severity. LEEF has no escapes, so tabs, line breaks and other
control characters in a value become spaces.

| Key | Column | Note |
| --- | --- | --- |
| `cat` | `EventOutcome` | Together with the event ID, it tells a failed step from one that ended |
| `usrName` | `UserName` | |
| `resource` | `HostName` | |
| `src` | `OrchestratorClientIp` | IPv4 or IPv6 |

Every other field has its [column](sentinel.md#columns) as the key, such as `JobKey`. QRadar does not know these keys. Create custom
properties for the ones that you search. QRadar also needs a log source type for this product and a mapping of its events.
This package has none.

## Delivery

A batch leaves after one second or 256 records and has a connection of its own. After the last message Super ends its side of
the connection. It then waits up to 10 seconds until the receiver ends the other side. A receiver does this after it has read everything.
If messages are still unread at that moment, its operating system reports an error to Super. A job that always has
events, but fewer than 256 per second, opens about one connection per second.

If the connection fails or breaks before that, Super opens a new one and sends the whole batch again. The wait starts at one second
and grows to 30 seconds. Attempts for one batch end after ten minutes. At the end of the run, **all** destinations share one limit,
`SUPER_SIEM_FLUSH_TIMEOUT_SECONDS`. The default is 5 seconds. During this time Super tries again after one second at the
latest. Events that are still waiting at the limit are lost, and the run summary counts them.

The name of the receiver can have several IP addresses. If an address refuses the connection or nobody answers there, Super goes on with
the next one. With two addresses it waits 2.5 seconds for the first one, and with more addresses a shorter time for each. The next batch
begins with the address that took the last one. After a failed attempt Super begins with the address after the one that failed.

**Events can be missing or arrive twice.** After a broken connection nobody knows how much of the batch the receiver has read, so up to
256 events can arrive again. All copies have the same ID. It is `security.id` in JSON, `externalId` in CEF and `EventId` in LEEF.

### What syslog does not tell

Syslog has no acknowledgement. That the receiver ended the connection in order shows that something read the messages, and no
more than that. These losses stay hidden, also from **Delivered** and the counters:

- The receiver stops before it has written what it read. A relay can lose messages in its own queue.
- The receiver drops a message, for example because it is too long, has the wrong framing or matches a filter.
- A load balancer or proxy in between took the messages and could not hand them over.
- The receiver closes the connection without reading, for example at its limit for connections or because of the client
  certificate, and does this later than about 100 milliseconds and one round trip after it accepted it. Super notices an earlier end and tries again.

[Forward Orchestrator Events](orchestrator-events.md) moves its checkpoint on the same evidence. For a gapless record keep the
[files](security-events.md#read-the-files) or the [audit trail](audit-trail.md) as well.

If a receiver reads the messages but does not end the connection, Super counts the batch as failed and does not repeat it. The
messages have most likely arrived.

## If nothing arrives

Super writes each problem once per run to the Robot log, without the address. A job never fails because of it.

| Message | What to do |
| --- | --- |
| `SUPER-D014`, **The syslog receiver gets no security events in this run** | The message names the setting that is wrong. |
| **could not be reached** | Check the address, the DNS name, the firewall and whether the receiver runs. The proxy settings do not apply. |
| **the secure connection failed** | Compare the name in the address with the certificate. Check its dates and that the account of the Robot trusts the [authority](#certificates). |
| **broke the connection** | Look into the log of the receiver. It can demand a client certificate, limit the number of connections, or expect no TLS on this port. |
| **did not answer in time** | The receiver is overloaded, or a firewall drops the packets. Raise `SUPER_SIEM_FLUSH_TIMEOUT_SECONDS` if it happens at the end of short jobs. |
| **did not end the connection** | The messages left, and the receiver did not end the connection within 10 seconds or before the end of the run. It is overloaded, or it keeps connections open. |
| **do not fit into Super.Siem.Syslog.MaxBytes** | Set a higher limit here and at the receiver. |
| No message, and nothing in the SIEM | Check the framing, the longest message and the filters of the receiver. |
