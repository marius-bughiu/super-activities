# Test against real services

Some tests need a real server, such as the OpenTelemetry Collector, Prometheus, a message broker or Splunk. In
[ci.yml](../../.github/workflows/ci.yml), the `integration` job runs those for the collector and Prometheus and the `brokers` job
those for Kafka and RabbitMQ, on Linux for every pull request and release. If a
service cannot be downloaded or started, the job fails and also stops a release. A normal test run
reports these tests as skipped.

## Run them locally

Use 64-bit Intel Linux with the .NET 10 SDK, `curl` and `sha256sum`. From the repository root, run

```sh
dotnet build tests/Super.OpenTelemetry.Activities.Tests -f net10.0 -c Release
bash tools/integration/run.sh otel-collector \
  dotnet test tests/Super.OpenTelemetry.Activities.Tests -f net10.0 -c Release --no-build \
  --filter FullyQualifiedName~CollectorTests \
  -- RunConfiguration.TreatNoTestsAsError=true xUnit.FailSkips=true
```

[run.sh](run.sh) downloads the pinned version to a temporary folder and compares its SHA-256.
It starts the service, waits up to a minute until it is ready and runs the command. It then stops
the service and deletes the folder. After a failure it prints the service's log.

Services listen on the loopback interface only and get unused ports for each run. The
[configuration](otel-collector/config.yaml) of the collector writes the traces and logs that it received to a file as JSON.
The [test](../../tests/Super.OpenTelemetry.Activities.Tests/CollectorTests.cs) compares that file with
the activities that the workflow runtime recorded. A second test compares a [log message](../../docs/logs.md) with its span.

## Prometheus

The same job sends the [metrics](../../docs/metrics.md) of 21 jobs to the OTLP receiver of a pinned Prometheus, some one
after another and some at the same time. The [test](../../tests/Super.OpenTelemetry.Activities.Tests/PrometheusTests.cs)
then asks Prometheus for the sums and for the number of series. Two more tests send an export of several requests, a request whose
answer gets lost and a gauge of two jobs. To run it locally, use the commands above with the service
`prometheus` and the filter `FullyQualifiedName~PrometheusTests`. Prometheus is licensed under Apache-2.0. The check
passed on 2026-12-26.

## Kafka and RabbitMQ

The `brokers` job tests the [messaging activities](../../docs/messaging.md) against one Kafka broker and one RabbitMQ
broker in their official containers. To run it locally with Docker, build a suite and start its broker:

```sh
dotnet build tests/Super.Messaging.Kafka.Activities.Tests -c Release
bash tools/integration/run.sh kafka \
  dotnet test tests/Super.Messaging.Kafka.Activities.Tests -f net10.0 -c Release --no-build \
  --filter FullyQualifiedName~BrokerTests \
  -- RunConfiguration.TreatNoTestsAsError=true xUnit.FailSkips=true
```

For RabbitMQ, use `rabbitmq` and `tests/Super.Messaging.RabbitMQ.Activities.Tests`. The password is random for each run.

## Azure Service Bus emulator

The `service-bus-emulator` job uses Microsoft's emulator, which needs a SQL Server container. The containers start
only with a yes to the [emulator terms](https://github.com/Azure/azure-service-bus-emulator-installer/blob/main/EMULATOR_EULA.txt)
and the [SQL Server terms](https://go.microsoft.com/fwlink/?LinkId=746388). Only the owner of the repository can
decide that. To turn the job on, read both and create the repository variable `SUPER_SERVICE_BUS_EMULATOR_LICENSE`
with the value `accepted` under **Settings → Secrets and variables → Actions → Variables**. Without it the job is
skipped, and the `brokers` job says in its summary that the emulator was not tested. With it, a failure also stops
a release. Delete the variable to turn the job off again.

Nobody has run this job yet. To run it locally with Docker, accept the terms in the same way:

```sh
export SUPER_SERVICE_BUS_EMULATOR_LICENSE=   # accepted, after you have read both terms
dotnet build tests/Super.Messaging.ServiceBus.Activities.Tests -c Release
bash tools/integration/run.sh service-bus \
  dotnet test tests/Super.Messaging.ServiceBus.Activities.Tests -f net10.0 -c Release --no-build \
  --filter FullyQualifiedName~EmulatorTests \
  -- RunConfiguration.TreatNoTestsAsError=true xUnit.FailSkips=true
```

The emulator needs port 5672 of your machine. The [script](service-bus/service.sh) creates the
[queues](service-bus/emulator.json), a private network and a password for each run, and removes the network and both
containers at the end.

Microsoft's registry can name a digest for a tag that it does not serve. Check that this prints 200 for a new version:

```sh
curl -sS -o /dev/null -w '%{http_code}\n' "https://mcr.microsoft.com/v2/mssql/server/manifests/$digest"
```

## Splunk Enterprise

The `splunk` job sends security events to Splunk Enterprise in its official container. It compares the index,
source type, host and time, and it restarts Splunk while events wait for an acknowledgement.

The container starts only with a yes to the [Splunk General Terms](https://www.splunk.com/en_us/legal/splunk-general-terms.html).
Only the owner of the repository can decide that. To turn the job on, read the terms and create the repository
variable `SUPER_SPLUNK_LICENSE` with the value `accepted` under **Settings → Secrets and variables → Actions → Variables**.
Without it the job is skipped, and the `integration` job says in its summary that Splunk was not tested.
With it, a failure also stops a release.

Nobody has run this job yet, so its script and tests are unverified. The image has almost 2 GB and is for 64-bit
Intel. To run it locally with Docker, accept the terms in the same way:

```sh
export SUPER_SPLUNK_LICENSE=   # accepted, after you have read the terms
dotnet build tests/Super.Siem.Activities.Tests -f net10.0 -c Release
bash tools/integration/run.sh splunk \
  dotnet test tests/Super.Siem.Activities.Tests -f net10.0 -c Release --no-build \
  --filter FullyQualifiedName~SplunkServerTests \
  -- RunConfiguration.TreatNoTestsAsError=true xUnit.FailSkips=true
```

The [script](splunk/service.sh) creates a password and a token for each run and opens the ports on the
loopback interface only. The container is removed at the end.

## Add a service

1. Create a folder for the service with a `service.sh`. Follow the [collector](otel-collector/service.sh).
   The runner gives it `$work`, an empty temporary folder, and `$service`, the folder of the script.
   Take the ports from `free_ports`, so the readiness check cannot reach another program.
2. For a binary, set `url` and `sha256` to an exact release. The verified file is `$download`.
   For a container, leave both out and pin the image by digest in `start`.
3. Define `start` and `ready`. Finish `start` with `exec`, so the runner can stop the process.
   Return success from `ready` only when the service accepts requests. A service that needs more than a
   minute can set `limit` to a number of seconds.
4. Export the variable that the tests need. Mark each test with
   [IntegrationFact](../../tests/Super.OpenTelemetry.Activities.Tests/IntegrationFactAttribute.cs)
   and the name of the variable. Link the file into another test project if necessary.
5. Add a step to the `integration` job, or a job of its own for a service that needs more time. Keep both settings after `--`. They fail the step if a test
   is missing or skipped.

Use synthetic data and bind every port to the loopback interface. Dependabot does not update these
versions. Check for a new release when you change the code under test.

After editing the runner, run `python3 -B -m unittest discover tools/integration`.
