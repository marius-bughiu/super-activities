# Send security events to Splunk

The [Security Event Forwarder](security-events.md) in `M.Super.Siem.Activities` can send its records
straight to the Splunk [HTTP Event Collector](https://help.splunk.com/en/splunk-enterprise/get-data-in/collect-http-event-data)
(HEC). Use it on Robots without a universal forwarder. If a forwarder already runs on the
machine, let it read the [files](security-events.md#read-the-files) or the
[Windows event log](event-log.md) instead. Those outlast a longer outage of Splunk.

No check with a real Splunk instance has been run yet. The automated tests use a
[model of the collector](../tests/Super.Siem.Activities.Tests/HecServer.cs) that follows Splunk's
documentation and [published answers](https://github.com/ConduitIO/conduit-connector-http/pull/114) of
Splunk Enterprise 10.6.2. The open checks are [listed here](robot-compatibility.md#verify-the-splunk-destination).

## Set it up

1. In Splunk, create an index for the events, such as `rpa_security`. Create a HEC token that may
   write to it. Leave **Enable indexer acknowledgement** off unless you follow
   [the section below](#ask-for-acknowledgements).
2. Turn on the forwarder as in the [first steps](security-events.md#turn-it-on-in-a-test-deployment).
   You can leave out the folder. We recommend keeping it, because the files survive an outage of Splunk.
3. Set these variables in the environment of the Robot and restart it:

   ```text
   SUPER_SIEM_SPLUNK_URL=https://splunk.example.org:8088
   SUPER_SIEM_SPLUNK_TOKEN=asset:SplunkToken
   SUPER_SIEM_SPLUNK_INDEX=rpa_security
   ```

4. Run a workflow with **Check Super Connections** and **Test Security Sink** after **Super Initialize**.
   The first one reports the network route to `SecuritySplunk`. It does not send the token, so it
   cannot tell whether Splunk accepts it. **Delivered** of the second one can.
5. Search for the test event:

   ```spl
   index=rpa_security sourcetype="super:security" event_name=test
   ```

[All settings](security-events.md#settings) are in one table. The [network profile](outbound-http.md)
of Super applies, with its proxy, certificate authorities, client certificate and timeout.
Certificates are always checked. For a private authority, add its certificate to that profile.

### The address

Give the address without a path, or with the whole path of the collector.

| Splunk | Address |
| --- | --- |
| Enterprise | `https://<host>:8088`, unless your administrator changed the port |
| Cloud on AWS | `https://http-inputs-<stack>.splunkcloud.com:443` |
| Cloud on Azure or Google Cloud | `https://http-inputs.<stack>.splunkcloud.com:443` |

Trials of Splunk Cloud can use port 8088. Splunk lists
[every variant](https://help.splunk.com/en/splunk-cloud-platform/get-data-in/get-started-with-getting-data-in/10.4.2604/get-data-with-http-event-collector/set-up-and-use-http-event-collector-in-splunk-web).
Plain HTTP works only for an address on the same computer.

### The token

The token is a secret. It has two places:

- The environment variable, with the token itself or with `asset:Name`.
- The [machine file](machine-configuration.md), with `asset:Name` only. A token in the file is ignored.

The operator names the asset. Its value comes from **Credentials** on Super Initialize, as in
[Supply assets from the workflow](configuration.md#supply-assets-from-the-workflow). A workflow can
supply a wrong token, but it cannot change the address. Super ignores a token in Project Settings, and
analyzer rule [SUPER-006](governance.md) warns about one. Messages, status and diagnostics never contain it.

## What arrives

Each record becomes one HEC event with these keys:

| Key | Value |
| --- | --- |
| `time` | Time of the action in seconds with three decimals. The record keeps all seven. |
| `host` | `SUPER_SIEM_SPLUNK_HOST`, or the machine name of the record |
| `source` | `SUPER_SIEM_SPLUNK_SOURCE`, or `M.Super.Siem.Activities` |
| `sourcetype` | `SUPER_SIEM_SPLUNK_SOURCE_TYPE`, or `super:security` |
| `index` | `SUPER_SIEM_SPLUNK_INDEX`. Without it the token decides. |
| `event` | The unchanged [record](telemetry/security/1.2.0.md) |
| `fields` | A few [short names](#field-names) for fast searches |

### Field names

These names are indexed fields. Every other field stays in the record under its full name.
Names in the first part follow the
[Common Information Model](https://help.splunk.com/en/data-management/common-information-model/6.4/data-models/cim-fields-per-associated-data-model)
(CIM).

| Field | From the record | In the CIM |
| --- | --- | --- |
| `dest` | `host.name`, for actions on the machine itself | Yes |
| `src` | `host.name`, for actions on another system | Yes |
| `user` | `user.name` | Yes |
| `app` | `service.name`, the process name | Yes |
| `vendor_product` | Always `Super Activities` | Yes |
| `event_id` | `security.id` | No |
| `event_name` | `security.event` | No |
| `event_outcome` | `security.outcome` | No |
| `job_key` | `job.key` | No |

Use the following names when you write your own `props.conf` or search macros. The
[detection rules](../detections/README.md#install-them-in-splunk) contain an add-on with the fields above and saved searches.
It has no tags for the CIM.

| Events | Machine | CIM data model | Suggested `action` | More CIM fields |
| --- | --- | --- | --- | --- |
| `credential.read`, `asset.read`, `secret.read` | `src` | Data Access | `read` | `object` from the input `AssetName` |
| `http.request` | `src` | Web | None, the result is unknown | `url` from the input `RequestUrl` |
| `mail.send` | `src` | Email | None, it can be a draft | None |
| `database.execute` | `src` | Databases | None | None |
| `ai.invoke`, `ai.call`, `ai.budget`, `ai.usage`, `mcp.invoke` | `src` | No match | None | None |
| `file.write`, `file.move` | `dest` | Endpoint, dataset Filesystem | `modified` | `file_path`, if you allow the input |
| `file.delete` | `dest` | Endpoint, dataset Filesystem | `deleted` | `file_path`, if you allow the input |
| `process.start`, `powershell.invoke`, `python.invoke`, `code.invoke` | `dest` | Endpoint, dataset Processes | None | `process_name`, if you allow the input |
| `run.started`, `run.completed`, `run.faulted`, `ui.target`, `business`, `test`, `policy.rejected`, `policy.unavailable`, `policy.gap` | `dest` | No match | None | None |

`ai.call` comes from [AI audit records](ai-audit-records.md), and `ai.budget` and `ai.usage` from the
[AI usage](ai-usage.md) of a run. The [summary of a run](run-summary.md) and the
[provenance of a job](job-provenance.md) are no security records, so they do not arrive here.

Inputs are recorded only if [the operator and the project allow them](security-events.md#record-selected-inputs).
`Closed` in `event_outcome` does not prove success. Do not map it to `success`.
`executor.pid` of the record belongs to the Robot executor, so it is the parent of a started program.

## Send Splunk Event

**Send Splunk Event** sends a business event to Splunk only. It works like
[Send Security Event](security-events.md#record-business-events) and can also choose an index and a source type:

```xml
<siem:SendSplunkEvent EventName="AccessApproved" Index="rpa_business" SourceType="contoso:access" />
```

The token must allow the index. The other destinations do not get the event. The operator still decides
whether anything is sent at all and where.

## Delivery

A batch leaves after one second or 1,024 records, in requests of at most 1 MB. That is the
[limit of Splunk Cloud](https://help.splunk.com/en/splunk-cloud-platform/get-started/service-terms-and-policies/10.4.2604/information-about-the-service/splunk-cloud-platform-service-details).
`SUPER_SIEM_SPLUNK_COMPRESS=true` turns on gzip. We found no page in Splunk's documentation that promises
support for it, so it is off by default. The Splunk exporter of the OpenTelemetry Collector uses it by default.

Super repeats a request after a network error, after an answer that breaks off and after HTTP 408, 429, 500, 502,
503 and 504. The wait starts at one second and grows to 30 seconds. If the server asks for a longer one with
`Retry-After`, all requests for events wait, up to five minutes. Attempts for one batch end after ten minutes.

Splunk refuses a whole request if its index is wrong, so each index has its own requests. The events for your own index
go first. If Splunk refuses another index, only the events for that one are lost. After ten refused indexes in one batch,
Super leaves out the rest of the batch.

If Splunk cannot use one event, it names its position in the request, with code 6, 12, 13 or 15. Super leaves this event
out and sends the ones after it, up to ten times in a batch. After any other refusal the whole request counts as lost.
Splunk's documentation does not say what happens to the events before the refused one. In
the published answers above, Splunk Enterprise 10.6.2 keeps them, and Super relies on that. With
[acknowledgements](#ask-for-acknowledgements) it waits for theirs, or sends them again if Splunk gives them no number.
The run summary and [Get Super Status](diagnostics.md) count only the events that Splunk refused or did not confirm as
failed, not the others of their batch.

Events count as delivered only if the answer is one of a collector, with the code 0, 24 or 25. The last two mean that
Splunk took the events but is close to its capacity limit, and the Robot log gets a warning. A proxy with a sign-in page
can answer every request with HTTP 200.

At the end of the run, **all** destinations share one limit, `SUPER_SIEM_FLUSH_TIMEOUT_SECONDS`. The default is
5 seconds. During this time Super repeats a failed request after one second at the latest, so the last events still
arrive if Splunk came back shortly before. A wait that the server asks for counts here too. Events that are still
waiting at the limit are lost, and the run summary counts them.

**Events can be missing or arrive twice.** Super repeats a request only within the limits above, so events are lost if
Splunk stays away for longer. A connection can also break after Splunk took the events, and Super then sends them again.
All copies have the same `event_id`:

```spl
index=rpa_security sourcetype="super:security" | dedup event_id
```

### Ask for acknowledgements

Splunk answers as soon as it has received a request. If the indexer stops before it has written the
events, they are gone. With
[indexer acknowledgement](https://help.splunk.com/en/splunk-enterprise/get-data-in/collect-http-event-data/about-http-event-collector-indexer-acknowledgment)
Super asks until they are written and sends the missing ones again.

1. Turn on **Enable indexer acknowledgement** for the token in Splunk Enterprise.
2. Set `SUPER_SIEM_SPLUNK_ACKNOWLEDGE=true`.
3. Set `SUPER_SIEM_FLUSH_TIMEOUT_SECONDS=30`. The end of a job now waits until Splunk has written the last events.

Splunk Cloud supports acknowledgements only for certain clients, and Super is not one of them. Leave the option off there.

New events never wait for the acknowledgement of earlier ones, also not while Splunk is slow to answer. Super sends them
at once and asks for all missing acknowledgements together. It sends events at most three times:

- At once, if there is a sign of a restart after they were accepted. The connection breaks, Splunk says that it is
  shutting down, a proxy answers 502 or 503 because it finds no server, or Splunk starts to count from zero again.
  Super then asks about all requests again and repeats those that Splunk does not confirm. An acknowledgement does not
  count if it can also belong to an older request with the same number.
- After two minutes without an acknowledgement. If Splunk confirms nothing at all in that time, Super first repeats one
  batch only. If that never helps, later batches are sent only once until Splunk confirms something or restarts.

Super stops asking after ten minutes, or earlier for the oldest events if more than 16 MB wait.

**The end of a job has less time.** The flush limit is at most 60 seconds, and Super does not wait for the two minutes.
It asks for missing acknowledgements about once a second during that time.
Events that Splunk accepted are lost if it stops before it wrote them and

- it is not back within the flush limit, or
- it restarts so that Super sees no sign of it, for example behind a proxy that holds back requests in the meantime.

The run summary counts all events without an acknowledgement as failed, although most of them can be in Splunk. If you
cannot accept this gap, keep the [files](security-events.md#read-the-files) as well.

Behind a load balancer, all requests of a client must reach the same indexer, because only this one knows its
acknowledgements. Super keeps no cookies. Use a rule that depends on the address of the client. Without
one, the events still arrive, some of them up to three times, and each job can wait for the whole flush limit at its end.

## If nothing arrives

Problems never change the outcome of a job. The Robot log names each cause once per run.

| Message | What to do |
| --- | --- |
| `Splunk gets no security events in this run` (`SUPER-D014`) | A setting or the [outbound HTTP configuration](outbound-http.md) is missing or invalid. The message names it. Other destinations continue. |
| `Splunk refused the token` (`SUPER-D009`) | Check the token, whether it is enabled and whether HEC is enabled in its global settings |
| `Splunk refused an index` | Create the index or add it to the allowed ones of the token |
| `Splunk requires acknowledgements for this token` | Set `SUPER_SIEM_SPLUNK_ACKNOWLEDGE=true` or turn the option off for the token |
| `Splunk does not acknowledge events for this token` | The opposite case. The events arrived, but nobody confirms them. |
| `Splunk accepted security events but is close to its capacity limit` | The events arrived. Splunk can refuse the next ones for a while, and Super repeats those. Check the load on the indexer |
| `Splunk accepted security events but did not confirm in time` | They were sent and can be missing or appear twice. Check the load on the indexer and the rule of the load balancer |
| `Splunk could not be reached`, `broke off its answer` or `did not answer in time` | Run **Check Super Connections**. Check the port, the proxy and the certificate. |
| `Splunk returned HTTP 503` or another number | Splunk is busy or stopping, or a proxy cannot reach it. Super repeats the request. |
| `Splunk sent no usable answer` | Something else answers at this address, such as a proxy. Check `SUPER_SIEM_SPLUNK_URL`. |

The number after `code` is from Splunk's
[list of error codes](https://help.splunk.com/en/splunk-cloud-platform/get-started/get-data-in/10.4.2604/get-data-with-http-event-collector/troubleshoot-http-event-collector).

## Use the OpenTelemetry Collector instead

Choose this route if you already run a collector, want to keep the token away from the Robots or need a
queue that survives a restart. The [Splunk HEC exporter](https://github.com/open-telemetry/opentelemetry-collector-contrib/tree/main/exporter/splunkhecexporter)
is in the `contrib` distribution of the collector.

- **Security events.** Let the collector read the [files](security-events.md#read-the-files) of the forwarder.
- **Traces.** Send them over OTLP with the [OpenTelemetry exporter](opentelemetry.md) of Super. They contain all
  steps of a job, but not the classification of security events.

```yaml
receivers:
  file_log:
    include: ['C:\ProgramData\SuperActivities\Security\super-security-*.jsonl']
    start_at: beginning
    storage: file_storage
    operators:
      - type: json_parser
        parse_to: body
        timestamp:
          parse_from: body["io.github.marius_bughiu.super.security.time"]
          layout_type: gotime
          layout: '2006-01-02T15:04:05.0000000Z07:00'
  otlp:
    protocols:
      http:
        endpoint: 127.0.0.1:4318
exporters:
  splunk_hec:
    endpoint: https://splunk.example.org:8088/services/collector
    token: ${env:SPLUNK_HEC_TOKEN}
    index: rpa_security
    sourcetype: super:security
    sending_queue:
      storage: file_storage
    retry_on_failure:
      max_elapsed_time: 0
extensions:
  file_storage:
    directory: 'C:\ProgramData\otelcol\storage'
    create_directory: true
service:
  extensions: [file_storage]
  pipelines:
    logs:
      receivers: [file_log]
      exporters: [splunk_hec]
    traces:
      receivers: [otlp]
      exporters: [splunk_hec]
```

Both uses of `file_storage` are necessary. The receiver keeps its position in the files there, and the exporter keeps
what it has read and not yet sent. Without the second one, a restart loses the records in the memory of the exporter.
By default the exporter gives up after five minutes, and `max_elapsed_time: 0` changes that. Its queue still ends at 1,000 batches. Set
`queue_size` for the longest outage that you expect. See the
[options](https://github.com/open-telemetry/opentelemetry-collector/blob/main/exporter/exporterhelper/README.md#persistent-queue).

This example has not been run. Older versions of the collector call the receiver `filelog`.
The short [field names](#field-names) are missing on this route.
