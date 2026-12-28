"""Generate reference projects and verify package resolution with the UiPath CLI."""
import argparse
import base64
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import uuid
import xml.etree.ElementTree as ET
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
SINK = "M.Super.AppInsights.Activities"
EXTENSIONS = "M.Super.Extensions"
CORE = "M.Super.Extensions.Core"
ABSTRACTIONS = "M.Super.Extensions.Abstractions"
ACTIVITIES = "M.Super.Activities"
DIAGNOSTICS = "M.Super.Diagnostics.Activities"
HTTP = "M.Super.Http.Activities"
OPENTELEMETRY = "M.Super.OpenTelemetry.Activities"
SIEM = "M.Super.Siem.Activities"
COORDINATION = "M.Super.Coordination.Activities"
AUDIT = "M.Super.Audit.Activities"
CALENDAR = "M.Super.Calendar.Activities"
CONFIG = "M.Super.Config.Activities"
DATA = "M.Super.Data.Activities"
GOVERNANCE = "M.Super.Governance.Activities"
GUARDRAILS = "M.Super.Guardrails.Activities"
JSON_ACTIVITIES = "M.Super.Json.Activities"
MESSAGING = "M.Super.Messaging.Activities"
RUNTIME_PACKAGES = (SINK, EXTENSIONS, CORE, ABSTRACTIONS, ACTIVITIES)
DEPENDENCIES = json.loads((ROOT / ".github/release.json").read_text(encoding="utf-8"))["packages"]
# One project installs all broker packages. They bring the shared messaging package with them.
PROVIDERS = tuple(package for package, dependencies in DEPENDENCIES.items() if MESSAGING in dependencies)
# Every other activity package gets a project with the last part of its name, such as Json.
FEATURES = {package.split(".")[-2]: package for package in DEPENDENCIES
            if package.endswith(".Activities") and package not in (*RUNTIME_PACKAGES, *PROVIDERS)}
# The libraries of other publishers that a package brings along.
LIBRARIES = {JSON_ACTIVITIES: ("Corvus.Text.Json", "Newtonsoft.Json"), CONFIG: ("YamlDotNet",),
             CALENDAR: ("Cronos", "TimeZoneConverter"), COORDINATION: ("StackExchange.Redis",),
             DATA: ("Newtonsoft.Json", "Snappier", "YamlDotNet", "ZstdSharp.Port"),
             GUARDRAILS: ("Markdig", "AngleSharp"), HTTP: ("System.Security.Cryptography.ProtectedData",),
             "M.Super.Messaging.Kafka.Activities": ("Confluent.Kafka",),
             "M.Super.Messaging.RabbitMQ.Activities": ("RabbitMQ.Client",),
             "M.Super.Messaging.ServiceBus.Activities": ("Azure.Messaging.ServiceBus",)}
# The assembly of this package has another name.
ASSEMBLIES = {"ZstdSharp.Port": "ZstdSharp"}
OBSERVER = "Super.RobotProbe"
OBSERVER_DLL = Path(__file__).parent / "observer/bin/Release/net6.0" / f"{OBSERVER}.dll"
TARGETS = {"net6.0": "22.4", "net8.0": "24.10", "net10.0": "26.10"}
FIXTURES = ROOT / "tests/Super.Extensions.Tests/AnalyzerFixtures"
STANDALONE = ROOT / "tests/Super.AppInsights.Activities.Tests/Workflows/Child.xaml"
# Each of these workflows needs only the standalone package.
BUILDING_BLOCKS = {kind: ROOT / f"tools/robot-checks/{kind.lower()}/Main.xaml" for kind in ("Retry", "Poll", "Validate", "Template")}
# Two jobs share these projects on Windows, where they take longer.
PARTS = {"core": ("Control", "Probe", "Missing", "Standalone", *BUILDING_BLOCKS, "Scope", "Evidence"),
         "features": tuple(FEATURES)}
# Calendar brings a sample as a second workflow.
WITHOUT_WORKFLOW = {"Calendar"}
SLA_DEADLINE = ROOT / "samples/sla-deadline/SlaDeadline.xaml"
INVALID_ENTRIES = ("Late.xaml", "Branch.xaml", "FlowDisconnected.xaml", "MachineLate.xaml")
PLACEMENT_ERRORS = (*INVALID_ENTRIES, "Tests/Late.xaml")


def installed_packages(kind):
    """Return the packages that a project of this kind installs."""
    if kind == "Control":
        return ()
    if kind == "Messaging":
        return PROVIDERS
    if kind in BUILDING_BLOCKS:
        return (ACTIVITIES,)
    # Injected workflows also reference Extensions directly. The other probes reach it through App Insights.
    return (EXTENSIONS if kind in ("Scope", "Policy", "Inject") else FEATURES.get(kind, SINK),)


def closure(*packages):
    """Return the packages and all Super packages below them, each with its direct ones."""
    graph = {}
    for package in packages:
        graph[package] = set(DEPENDENCIES[package])
        graph.update(closure(*DEPENDENCIES[package]))
    return graph


def compile_only(main, root, **variables):
    """Return a sequence that is compiled but never runs, so its activities contact no server."""
    main.set("xmlns:sec", "clr-namespace:System.Security;assembly=System.Private.CoreLib")
    branch = ET.SubElement(root, "If", DisplayName="Compile only", Condition="False")
    steps = ET.SubElement(ET.SubElement(branch, "If.Then"), "Sequence", DisplayName="Private: Test bindings")
    declared = ET.SubElement(steps, "Sequence.Variables")
    for name, type_name in variables.items():
        ET.SubElement(declared, "Variable", {"x:TypeArguments": type_name, "Name": name})
    return steps


def reference_assemblies(main, *names):
    """List the assemblies of the expressions, as Studio does for the imports of a workflow."""
    main.set("xmlns:sco", "clr-namespace:System.Collections.ObjectModel;assembly=System.Private.CoreLib")
    references = ET.Element("TextExpression.ReferencesForImplementation")
    names = ("System.Private.CoreLib", "System.Runtime", "System.Activities", *names)
    items = ET.SubElement(references, "sco:Collection", {"x:TypeArguments": "AssemblyReference"})
    for name in names:
        ET.SubElement(items, "AssemblyReference").text = name
    main.insert(0, references)


def project(output, kind, target, platform, version):
    name = f"Super{kind}{platform}{target.split('.')[0][3:]}"
    folder = output / name
    folder.mkdir()
    entries = ("Main.xaml",)
    if kind == "Placement":
        entries = ("First.xaml", "FlowStart.xaml", "MachineEntry.xaml", *INVALID_ENTRIES)
        for path in entries:
            shutil.copyfile(FIXTURES / path, folder / path)
        # Only one of the nested workflows sharing an entry point's basename is a test.
        child = (FIXTURES / "Late.xaml").read_text(encoding="utf-8")
        for sub in ("Sub", "Tests"):
            (folder / sub).mkdir()
            (folder / sub / "Late.xaml").write_text(child.replace('x:Class="Late"', f'x:Class="{sub}_Late"'),
                                                    encoding="utf-8")
    manifest = {
        "name": name, "description": "Super Robot compatibility check", "main": entries[0],
        "dependencies": {package: f"[{version}]" for package in installed_packages(kind)},
        "schemaVersion": "4.0", "projectVersion": "1.0.0",
        "runtimeOptions": {
            "isAttended": False, "requiresUserInteraction": False, "executionType": "Workflow",
            "excludedLoggedData": ["Private:*", "*password*"],
        },
        "designOptions": {"projectProfile": "Development", "outputType": "Process", "modernBehavior": True},
        "expressionLanguage": "VisualBasic",
        "entryPoints": [{"filePath": path, "uniqueId": str(uuid.uuid5(uuid.NAMESPACE_URL, f"{name}/{path}")),
                         "input": [], "output": []} for path in entries],
        "targetFramework": platform, "dotNetVersion": target,
    }
    if kind == "Evidence":
        manifest["dependencies"][OBSERVER] = f"[{version}]"
    if kind == "Placement":
        manifest["designOptions"]["fileInfoCollection"] = [{
            "fileName": "Tests/Late.xaml", "editingStatus": "Publishable",
            "testCaseId": str(uuid.uuid5(uuid.NAMESPACE_URL, f"{name}/Tests/Late.xaml")),
        }]
    (folder / "project.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    if kind == "Placement":
        return folder
    if kind in BUILDING_BLOCKS:
        shutil.copyfile(BUILDING_BLOCKS[kind], folder / "Main.xaml")
        return folder
    if kind == "Standalone":
        child = STANDALONE.read_text(encoding="utf-8")
        (folder / "Main.xaml").write_text(child.replace('x:Class="Child"', 'x:Class="Main"'), encoding="utf-8")
        return folder
    if kind == "Calendar":
        # A second workflow, as in a real project. The entry point has no arguments, but the sample does.
        shutil.copyfile(SLA_DEADLINE, folder / SLA_DEADLINE.name)
    main = ET.Element("Activity", {
        "xmlns": "http://schemas.microsoft.com/netfx/2009/xaml/activities",
        "xmlns:x": "http://schemas.microsoft.com/winfx/2006/xaml",
        "x:Class": "Main",
    })
    root = ET.SubElement(main, "Sequence", DisplayName="Reference job")
    if kind == "Config":
        main.set("xmlns:config", "clr-namespace:Super.Config.Activities;assembly=Super.Config.Activities")
        ET.SubElement(root, "config:LoadConfiguration", DisplayName="Load local configuration")
    if kind in ("Probe", "Evidence", "Scope", "Policy", "Audit", "Guardrails", "Config", "Diagnostics", "Http",
                "Governance", "OpenTelemetry", "Siem", "Mcp", "Testing", "CodingAgents"):
        main.set("xmlns:super", "clr-namespace:Super.Extensions;assembly=Super.Extensions")
        init = ET.SubElement(root, "super:SuperInitialize", DisplayName="Attach monitoring")
        # App Insights and OpenTelemetry warn at every attach without these events.
        spans = "Hierarchy, Faults"
        events = {"Diagnostics": "Lifecycle, Faults", "Siem": "Lifecycle, Faults",
                  "OpenTelemetry": spans, "Probe": spans, "Evidence": spans}.get(kind)
        if events:
            init.set("AdditionalEvents", events)
    if kind in ("Probe", "Evidence"):
        ET.SubElement(root, "super:SuperInitialize", DisplayName="Repeat initialization")
    if kind == "Scope":
        outer = ET.SubElement(root, "super:SuperScope", DisplayName="Outer scope")
        ET.SubElement(outer, "WriteLine", DisplayName="Before nested scope", Text="Before")
        inner = ET.SubElement(outer, "super:SuperScope", DisplayName="Inner scope")
        ET.SubElement(inner, "Delay", DisplayName="Pause", Duration="00:00:01")
        ET.SubElement(inner, "WriteLine", DisplayName="Inside nested scope", Text="Inside")
        ET.SubElement(outer, "WriteLine", DisplayName="After nested scope", Text="After")
    elif kind == "Http":
        main.set("xmlns:http", "clr-namespace:Super.Http.Activities;assembly=Super.Http.Activities")
        main.set("xmlns:scg", "clr-namespace:System.Collections.Generic;assembly=System.Private.CoreLib")
        steps = compile_only(main, root, clientSecret="sec:SecureString", accessToken="sec:SecureString",
                             valid="x:Boolean", data="x:String", headers="scg:Dictionary(x:String, x:String)")
        reference_assemblies(main, "Super.Http.Activities")
        ET.SubElement(steps, "http:GetOAuthToken", DisplayName="Private: Check token binding",
                      TokenEndpoint="https://example.invalid/oauth/token", ClientId="probe",
                      ClientSecret="[clientSecret]", Authentication="ClientSecretPost", AccessToken="[accessToken]")
        ET.SubElement(steps, "http:SendGraphQLRequest", DisplayName="Private: Check GraphQL binding",
                      Endpoint="https://example.invalid/graphql", Query="query Probe { viewer { id } }",
                      OperationName="Probe", Headers="[headers]", AccessToken="[accessToken]", DataJson="[data]")
        ET.SubElement(steps, "http:ClearTokenCache", DisplayName="Clear token cache")
        ET.SubElement(steps, "http:CreateJwt", Algorithm="ES256", Issuer="probe", Audience="probe",
                      PrivateKey="[clientSecret]", Token="[clientSecret]")
        ET.SubElement(steps, "http:ValidateJwt", Token="a.b.c", AllowedAlgorithms="RS256, ES256", Issuer="probe",
                      Audience="probe", JwksUrl="https://example.invalid/keys", IsValid="[valid]")
        ET.SubElement(steps, "http:SignAwsRequest", Url="https://example.invalid/", Region="eu-central-1",
                      Service="execute-api", AccessKeyId="probe", SecretAccessKey="[clientSecret]",
                      SignedHeaders="[headers]")
        ET.SubElement(steps, "http:VerifyWebhookSignature", Preset="GitHub", Headers="[headers]", BodyText="probe",
                      Secret="[clientSecret]", IsValid="[valid]")
    elif kind == "Mcp":
        main.set("xmlns:mcp", "clr-namespace:Super.Mcp.Activities;assembly=Super.Mcp.Activities")
        steps = compile_only(main, root, secret="sec:SecureString", tools="mcp:McpTool[]", text="x:String")
        reference_assemblies(main, "Super.Mcp.Activities")
        for server in ({"Command": "npx", "Arguments": '[{"-y", "example-server@1.2.3"}]'},
                       {"Transport": "StreamableHttp", "Url": "https://example.invalid/mcp", "BearerToken": "[secret]",
                        "ProtocolVersion": "V2026_07_28"}):
            scope = ET.SubElement(steps, "mcp:McpClientScope", server)
            action = ET.SubElement(ET.SubElement(scope, "mcp:McpClientScope.Body"), "ActivityAction")
            body = ET.SubElement(action, "Sequence", DisplayName="Use the server")
            ET.SubElement(body, "mcp:ListMcpTools", Tools="[tools]")
            ET.SubElement(body, "mcp:CallMcpTool", Tool="[tools(0).Name]", ArgumentsJson='{}{"id":7}', Text="[text]")
            ET.SubElement(body, "mcp:ListMcpResources")
            ET.SubElement(body, "mcp:ReadMcpResource", Uri="example://note", Text="[text]")
            ET.SubElement(body, "mcp:GetMcpPrompt", Prompt="review", Text="[text]")
    elif kind == "CodingAgents":
        main.set("xmlns:agent", "clr-namespace:Super.CodingAgents.Activities;assembly=Super.CodingAgents.Activities")
        steps = compile_only(main, root, secret="sec:SecureString", text="x:String", cost="x:Decimal")
        reference_assemblies(main, "Super.CodingAgents.Activities")
        for inputs in ({"Agent": "ClaudeCode", "MaxTurns": "5", "MaxCostUsd": "1"}, {"Agent": "Codex", "Access": "EditFiles"}):
            scope = ET.SubElement(steps, "agent:CodingAgentScope", inputs, WorkingFolder="C:\\Probe", ApiKey="[secret]")
            action = ET.SubElement(ET.SubElement(scope, "agent:CodingAgentScope.Body"), "ActivityAction")
            ET.SubElement(action, "agent:RunCodingAgent", Prompt="Probe", OutputSchema='{}{"type":"object"}', Text="[text]",
                          CostUsd="[cost]")
    elif kind == "Coordination":
        main.set("xmlns:coord", "clr-namespace:Super.Coordination.Activities;assembly=Super.Coordination.Activities")
        main.set("xmlns:scg", "clr-namespace:System.Collections.Generic;assembly=System.Private.CoreLib")
        steps = compile_only(main, root, server="sec:SecureString", handle="coord:LockHandle",
                             state="coord:CircuitState",
                             outputs="scg:Dictionary(x:String, x:Object)")
        # The compiler of UiPath resolves the type of a variable through this list.
        reference_assemblies(main, "Super.Coordination.Activities")
        for activity, inputs in (("LockScope", {"Resource": "probe"}),
                                 ("SemaphoreScope", {"Resource": "probe", "MaxHolders": "3"}),
                                 ("EnsureSingleInstance", {"InstanceKey": "probe", "WhenRunning": "Wait"})):
            scope = ET.SubElement(steps, f"coord:{activity}", inputs, Provider="Redis", ConnectionString="[server]")
            body = ET.SubElement(ET.SubElement(scope, f"coord:{activity}.Body"), "ActivityAction")
            ET.SubElement(body, "WriteLine", Text="Inside")
        ET.SubElement(steps, "coord:AcquireLock", Resource="probe", Provider="AzureBlob",
                      ConnectionString="[server]", Handle="[handle]")
        ET.SubElement(steps, "coord:ReleaseLock", Handle="[handle]")
        once = ET.SubElement(steps, "coord:RunOnce", Key="probe", KeyScope="Job", Outputs="[outputs]",
                             Provider="SqlServer", ConnectionString="[server]")
        body = ET.SubElement(ET.SubElement(once, "coord:RunOnce.Body"), "ActivityAction")
        ET.SubElement(body, "WriteLine", Text="Inside")
        ET.SubElement(steps, "coord:MarkStepDone", Key="probe", KeyScope="QueueItem", QueueItem="probe/1",
                      Provider="PostgreSql", ConnectionString="[server]")
        for activity in ("WasStepDone", "ClearIdempotencyKey"):
            ET.SubElement(steps, f"coord:{activity}", Key="probe", Provider="Redis", ConnectionString="[server]")
        for activity, inputs in (("RateLimitScope", {"Permits": "10", "Burst": "1", "SharedBy": "ThisJob"}),
                                 ("CircuitBreakerScope", {"FailureThreshold": "3", "Provider": "SqlServer",
                                                          "ConnectionString": "[server]"})):
            scope = ET.SubElement(steps, f"coord:{activity}", inputs, Resource="probe")
            body = ET.SubElement(ET.SubElement(scope, f"coord:{activity}.Body"), "ActivityAction")
            ET.SubElement(body, "WriteLine", Text="Inside")
        ET.SubElement(steps, "coord:GetCircuitState", Resource="probe", State="[state]", Provider="PostgreSql",
                      ConnectionString="[server]")
        ET.SubElement(steps, "coord:ResetCircuit", Resource="probe", Provider="Redis", ConnectionString="[server]")
    elif kind == "Banking":
        main.set("xmlns:banking", "clr-namespace:Super.Banking.Activities;assembly=Super.Banking.Activities")
        main.set("xmlns:sd", "clr-namespace:System.Data;assembly=System.Data.Common")
        steps = compile_only(main, root, table="sd:DataTable", text="x:String", total="x:Decimal", rejected="x:Boolean")
        reference_assemblies(main, "Super.Banking.Activities", "System.Data.Common", "System.ComponentModel.TypeConverter",
                             "System.Private.Xml")
        for activity, inputs in (
                ("ReadBankStatement", {"FilePath": "probe.xml", "Transactions": "[table]", "Format": "[text]"}),
                ("CreatePaymentFile", {"FilePath": "probe.xml", "Payments": "[table]", "MessageId": "PROBE",
                                       "DebtorName": "Probe", "DebtorIban": "[text]", "ExecutionDate": "[Date.Today]",
                                       "ExpectedTotal": "[total]", "Version": "V03", "Total": "[total]"}),
                ("ReadPaymentStatusReport", {"FilePath": "probe.xml", "Statuses": "[table]",
                                             "HasRejections": "[rejected]"})):
            ET.SubElement(steps, f"banking:{activity}", inputs)
    elif kind == "Data":
        main.set("xmlns:files", "clr-namespace:Super.Data.Activities;assembly=Super.Data.Activities")
        main.set("xmlns:sd", "clr-namespace:System.Data;assembly=System.Data.Common")
        main.set("xmlns:linq", "clr-namespace:Newtonsoft.Json.Linq;assembly=Newtonsoft.Json")
        steps = compile_only(main, root, table="sd:DataTable", text="x:String", settings="linq:JToken")
        reference_assemblies(main, "Super.Data.Activities", "Newtonsoft.Json", "System.Data.Common")
        for activity, inputs in (
                ("ConvertCsvToParquet", {"SourceFile": "probe.csv", "TargetFile": "probe.parquet"}),
                ("GetParquetSchema", {"FilePath": "probe.parquet", "Columns": "[table]"}),
                ("ReadParquet", {"FilePath": "probe.parquet", "Columns": '[{"Id", "Amount"}]', "Table": "[table]"}),
                ("WriteParquet", {"FilePath": "probe.parquet", "Table": "[table]", "Compression": "Zstandard"}),
                ("ConvertParquetToCsv", {"SourceFile": "probe.parquet", "TargetFile": "probe.csv"}),
                ("WriteAvro", {"FilePath": "probe.avro", "Table": "[table]", "Compression": "Snappy"}),
                ("ReadAvro", {"FilePath": "probe.avro", "Table": "[table]", "Schema": "[text]"}),
                ("ReadYaml", {"Text": "retries: 3", "Result": "[settings]"}),
                ("WriteYaml", {"Value": "[settings]", "Text": "[text]"}),
                ("ConvertYamlToJson", {"Text": "[text]", "Json": "[text]"})):
            ET.SubElement(steps, f"files:{activity}", inputs)
        scope = ET.SubElement(steps, "files:ForEachDataBatch", FilePath="probe.parquet", BatchSize="500")
        action = ET.SubElement(ET.SubElement(scope, "files:ForEachDataBatch.Body"), "ActivityAction",
                               {"x:TypeArguments": "sd:DataTable"})
        ET.SubElement(ET.SubElement(action, "ActivityAction.Argument"), "DelegateInArgument",
                      {"x:TypeArguments": "sd:DataTable", "Name": "batch"})
        ET.SubElement(action, "WriteLine", Text="[batch.Rows.Count.ToString()]")
    elif kind == "DataProtection":
        main.set("xmlns:data", "clr-namespace:Super.DataProtection.Activities;assembly=Super.DataProtection.Activities")
        steps = compile_only(main, root, key="sec:SecureString", text="x:String", findings="data:SensitiveFinding[]")
        reference_assemblies(main, "Super.DataProtection.Activities")
        ET.SubElement(steps, "data:RedactText", Text="[text]", Detectors='[{"card", "email"}]',
                      RedactedText="[text]", Findings="[findings]")
        ET.SubElement(steps, "data:MaskValue", Value="[text]", Format="Phone", MaskedValue="[text]")
        ET.SubElement(steps, "data:TokenizeValue", Value="[text]", Key="[key]", KeyId="probe",
                      Context="probe.value", Token="[text]")
        ET.SubElement(steps, "data:DetokenizeValue", Token="[text]", Key="[key]", Context="probe.value",
                      Value="[text]")
        ET.SubElement(steps, "data:HashForJoin", Value="[text]", Key="[key]", Hash="[text]")
    elif kind == "Edi":
        main.set("xmlns:edi", "clr-namespace:Super.Edi.Activities;assembly=Super.Edi.Activities")
        main.set("xmlns:data", "clr-namespace:System.Data;assembly=System.Data.Common")
        main.set("xmlns:s", "clr-namespace:System;assembly=System.Private.CoreLib")
        steps = compile_only(main, root, text="x:String", tables="data:DataSet", issues="data:DataTable", parts="s:String[]",
                             accepted="x:Boolean")
        reference_assemblies(main, "Super.Edi.Activities", "System.Data.Common")
        for activity, inputs in (
                ("ParseX12", {"FilePath": "in.x12", "Map": "[text]", "FailOnIssues": "False", "Json": "[text]", "Tables": "[tables]",
                              "Issues": "[issues]"}),
                ("ParseEdifact", {"Text": "[text]", "Encoding": "iso-8859-1", "Json": "[text]"}),
                ("BuildX12", {"Tables": "[tables]", "Map": "[text]", "Header": "[text]", "ControlNumber": "1", "Output": "[text]"}),
                ("BuildEdifact", {"Json": "[text]", "OutputPath": "out.edi", "Output": "[text]"}),
                ("SplitEdiInterchange", {"FilePath": "in.x12", "SplitBy": "Group", "OutputFolder": "parts", "Files": "[parts]"}),
                ("CreateX12Acknowledgment", {"Text": "[text]", "Type": "Implementation999", "Version": "V1", "ControlNumber": "1",
                                             "RejectedReferences": '[New String() {"1/0001"}]', "IsAccepted": "[accepted]"}),
                ("CreateContrlAcknowledgment", {"Text": "[text]", "ControlNumber": "1", "Acknowledgment": "[text]"})):
            ET.SubElement(steps, f"edi:{activity}", inputs)
    elif kind == "SecOps":
        main.set("xmlns:secops", "clr-namespace:Super.SecOps.Activities;assembly=Super.SecOps.Activities")
        steps = compile_only(main, root, found="secops:Indicator[]", text="x:String", bundle="x:String",
                             server="secops:CertificateInfo", store="secops:CertificateInfo[]")
        reference_assemblies(main, "Super.SecOps.Activities")
        for activity, inputs in (
                ("ExtractIocs", {"Text": "hxxps://login[.]example and 203.0.113.5", "Indicators": "[found]"}),
                ("MatchIndicators", {"Indicators": "[found]", "List": '[New String() {"203.0.113.0/24"}]'}),
                ("DefangIndicators", {"Text": "203.0.113.5", "Result": "[text]"}),
                ("RefangIndicators", {"Text": "[text]"}),
                ("NormalizeUrl", {"Url": "https://login.example/a/../b"}),
                ("ClassifyIndicator", {"Value": "[found(0).Normalized]"}),
                ("BuildStixBundle", {"Indicators": "[found]", "Tlp": "Amber", "Bundle": "[bundle]"}),
                ("ParseStixBundle", {"Bundle": "[bundle]"}),
                ("GetServerCertificate", {"Host": "login.example", "Certificate": "[server]"}),
                ("GetCertificatesFromStore", {"Location": "CurrentUser", "Certificates": "[store]"}),
                ("CheckCertificateExpiry", {"Certificates": "[server]", "Expiring": "[store]"})):
            ET.SubElement(steps, f"secops:{activity}", inputs)
    elif kind == "Testing":
        main.set("xmlns:testing", "clr-namespace:Super.Testing.Activities;assembly=Super.Testing.Activities")
        main.set("xmlns:data", "clr-namespace:System.Data;assembly=System.Data.Common")
        steps = compile_only(main, root, table="data:DataTable", text="x:String", passed="x:Boolean")
        reference_assemblies(main, "System.Data.Common", "Super.Testing.Activities")
        ET.SubElement(steps, "testing:DiffDataTables", Expected="[table]", Actual="[table]", AreEqual="[passed]",
                      KeyColumns='[New String() {"Id"}]', Differences="[table]")
        ET.SubElement(steps, "testing:VerifySnapshot", Actual="[CObj(text)]", SnapshotName="order.json", Diff="[text]")
        ET.SubElement(steps, "testing:InjectFault", ExceptionType="System.TimeoutException", Times="2")
        ET.SubElement(steps, "testing:CheckActivityRuns", Recording="[text]", Activity="Send order",
                      Check="NeverRan", Passed="[passed]", Message="[text]")
    elif kind == "Messaging":
        main.set("xmlns:msg", "clr-namespace:Super.Messaging.Activities;assembly=Super.Messaging.Activities")
        steps = compile_only(main, root, secret="sec:SecureString", messages="msg:BrokerMessage[]")
        reference_assemblies(main, "Super.Messaging.Activities")
        for provider, activity, settings in (
                ("Kafka", "KafkaConnection", {"BootstrapServers": "broker.invalid:9093", "GroupId": "probe"}),
                ("RabbitMQ", "RabbitMqConnection",
                 {"Host": "broker.invalid", "Username": "probe", "Password": "[secret]"}),
                ("ServiceBus", "ServiceBusConnection", {"ConnectionString": "[secret]"})):
            name = f"Super.Messaging.{provider}.Activities"
            main.set(f"xmlns:{provider.lower()}", f"clr-namespace:{name};assembly={name}")
            tag = f"{provider.lower()}:{activity}"
            connection = ET.SubElement(steps, tag, DisplayName=f"Private: {provider}", **settings)
            action = ET.SubElement(ET.SubElement(connection, tag + ".Body"), "ActivityAction")
            body = ET.SubElement(action, "Sequence", DisplayName="Private: Use the connection")
            ET.SubElement(body, "msg:PublishMessage", Destination="orders", Body='[CObj("order")]')
            ET.SubElement(body, "msg:ReceiveMessages", Source="orders", Messages="[messages]")
            ET.SubElement(body, "msg:PeekMessages", Source="orders", Messages="[messages]")
            ET.SubElement(body, "msg:AcknowledgeMessage", Message="[messages(0)]")
            ET.SubElement(body, "msg:AbandonMessage", Message="[messages(0)]")
            ET.SubElement(body, "msg:DeadLetterMessage", Message="[messages(0)]", Reason="probe")
    elif kind == "Diagnostics":
        main.set("xmlns:diag", "clr-namespace:Super.Diagnostics.Activities;assembly=Super.Diagnostics.Activities")
        ET.SubElement(root, "diag:GetFlightRecorder", DisplayName="Read recent transitions")
        ET.SubElement(root, "diag:GetRunSummary", DisplayName="Read the counts so far")
        ET.SubElement(root, "diag:FlushFlightRecorder", DisplayName="Publish recent transitions")
        ET.SubElement(root, "diag:SaveFailureSnapshot", DisplayName="Save failure details")
        level = ET.SubElement(root, "diag:SetCaptureLevel", DisplayName="Record failures only", Level="Errors")
        action = ET.SubElement(ET.SubElement(level, "diag:SetCaptureLevel.Body"), "ActivityAction")
        ET.SubElement(action, "WriteLine", DisplayName="Read rows", Text="Reading rows")
    elif kind == "Governance":
        main.set("xmlns:gov", "clr-namespace:Super.Governance.Activities;assembly=Super.Governance.Activities")
        ET.SubElement(root, "gov:GetAiUsageSummary", DisplayName="Check the AI budget", FailIfBudgetUsedUp="True")
    elif kind == "Siem":
        main.set("xmlns:siem", "clr-namespace:Super.Siem.Activities;assembly=Super.Siem.Activities")
        ET.SubElement(root, "siem:SendSecurityEvent", DisplayName="Report approval", EventName="AccessApproved")
        ET.SubElement(root, "siem:SendSplunkEvent", DisplayName="Report approval to Splunk", EventName="AccessApproved",
                      Index="rpa_business", SourceType="contoso:access")
        ET.SubElement(root, "siem:TestSecuritySink", DisplayName="Check destinations")
        steps = compile_only(main, root, completed="x:Boolean")
        window = {"Scope": "OR.Default", "From": "[System.DateTimeOffset.UtcNow.AddHours(-1)]"}
        ET.SubElement(steps, "siem:ReadOrchestratorAuditEvents", window, Source="TenantAudit")
        ET.SubElement(steps, "siem:ReadJobEvents", window, FolderPath="Probe")
        ET.SubElement(steps, "siem:ForwardOrchestratorEvents", Source="Jobs", FolderPath="Probe", Scope="OR.Default",
                      CheckpointAsset="Probe", CheckpointFolder="Probe", Completed="[completed]")
    elif kind == "Audit":
        main.set("xmlns:audit", "clr-namespace:Super.Audit.Activities;assembly=Super.Audit.Activities")
        ET.SubElement(root, "audit:GetJobProvenance", DisplayName="Inspect job inventory")
        ET.SubElement(root, "audit:WriteAiAuditRecord", DisplayName="Record the AI call", Outcome="Completed",
                      Provider="example", Model="demo-model", Input="A synthetic question")
        # Both do nothing here, because no operator turned the audit trail on.
        seal = ET.SubElement(root, "audit:SealEvidence", DisplayName="Seal the result", Label="Totals match", ControlId="FIN-012")
        rows = ET.SubElement(seal, "audit:SealEvidence.Outputs")
        ET.SubElement(rows, "InArgument", {"x:TypeArguments": "x:String", "x:Key": "Result"}).text = "match"
        ET.SubElement(root, "audit:AttachEvidenceFile", DisplayName="Keep the report", FilePath="report.txt", Label="Report")
    elif kind == "Config":
        ET.SubElement(root, "config:GetConfigValue", DisplayName="Read retry count",
                      Key="Probe.RetryCount", ValueType="Integer", DefaultValue="3")
        ET.SubElement(root, "config:GetConfigValue", DisplayName="Read enabled flag",
                      Key="Probe.Enabled", ValueType="Boolean", DefaultValue="True")
        ET.SubElement(root, "config:ValidateConfiguration", DisplayName="Check configuration",
                      Schema='{}{"type":"object"}', ThrowOnInvalid="True")
    elif kind == "Guardrails":
        main.set("xmlns:guard", "clr-namespace:Super.Guardrails.Activities;assembly=Super.Guardrails.Activities")
        ET.SubElement(root, "guard:ScreenPromptInjection", DisplayName="Screen ticket", Text="Review ticket details.")
        ET.SubElement(root, "guard:WrapUntrustedText", DisplayName="Wrap ticket", Text="A sample request.")
        ET.SubElement(root, "guard:CheckOutputPolicy", DisplayName="Check reply", Text="Ticket received.")
        ET.SubElement(root, "guard:SanitizeMarkup", DisplayName="Clean reply", Text="**Status** <em>received</em>")
    elif kind == "Json":
        main.set("xmlns:json", "clr-namespace:Super.Json.Activities;assembly=Super.Json.Activities")
        ET.SubElement(root, "json:ValidateJsonSchema", DisplayName="Validate amount", Data='[CObj("{""amount"":7}")]',
                      Schema='{}{"type":"object","required":["amount"],"properties":{"amount":{"type":"integer"}}}')
        ET.SubElement(root, "json:QueryJson", {"x:TypeArguments": "x:String"}, DisplayName="Read amount",
                      Document='[CObj("{""amount"":7}")]', Query="amount", Language="JmesPath")
        ET.SubElement(root, "json:CompareJson", DisplayName="Compare amounts", Expected='[CObj("7")]',
                      Actual='[CObj("7.0")]')
    elif kind == "OpenTelemetry":
        main.set("xmlns:otel", "clr-namespace:Super.OpenTelemetry.Activities;assembly=Super.OpenTelemetry.Activities")
        span = ET.SubElement(root, "otel:StartSpan", DisplayName="Process one invoice", Name="Process invoice", Kind="Client")
        ET.SubElement(span, "WriteLine", DisplayName="Read invoice", Text="Invoice")
        for tag in ("StartSpan", "AddSpanAttributes", "AddSpanEvent"):
            step = span if tag == "StartSpan" else ET.SubElement(
                span, f"otel:{tag}", {"Target": "Root"} if tag == "AddSpanAttributes" else {"EventName": "Invoice approved"})
            rows = ET.Element(f"otel:{tag}.Attributes")
            ET.SubElement(rows, "InArgument", {"x:TypeArguments": "x:Int32", "x:Key": "invoice.lines"}).text = "[1 + 2]"
            step.insert(0, rows)
        ET.SubElement(span, "otel:RecordException", Exception='[New System.Exception("Synthetic failure")]', SetErrorStatus="True")
        ET.SubElement(span, "otel:RecordMetric", MetricName="invoice.amount", Value="[129.95]", Unit="EUR", Instrument="Gauge")
        ET.SubElement(span, "otel:IncrementCounter", CounterName="invoice.pages")
    elif kind in FEATURES and kind not in WITHOUT_WORKFLOW:
        raise ValueError(f"{Path(__file__).name} has no workflow with the activities of {FEATURES[kind]}")
    else:
        for step in range(1, 21):
            ET.SubElement(root, "WriteLine", DisplayName=f"Reference step {step}", Text=f"Checkpoint {step}")
    ET.indent(main)
    ET.ElementTree(main).write(folder / "Main.xaml", encoding="utf-8")
    return folder


def observer_feed(output, version, assembly):
    """Make the test extension resolvable without putting it in the shipping feed."""
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?", version):
        raise ValueError("Invalid local package version")
    feed = output / "observer-feed"
    feed.mkdir()
    with ZipFile(feed / f"{OBSERVER}.{version}.nupkg", "x") as archive:
        archive.writestr(f"{OBSERVER}.nuspec", f"""<package>
  <metadata>
    <id>{OBSERVER}</id><version>{version}</version>
    <authors>Super Activities contributors</authors>
    <description>Local test observer for Super Robot compatibility checks.</description>
    <dependencies>
      <group targetFramework="net6.0">
        <dependency id="{EXTENSIONS}" version="[{version}]" />
      </group>
    </dependencies>
  </metadata>
</package>""")
        archive.write(assembly, f"lib/net6.0/{OBSERVER}.dll")
    return feed


def sources(output, feed, test_feed=None):
    config = ET.Element("configuration")
    packages = ET.SubElement(config, "packageSources")
    ET.SubElement(packages, "clear")
    ET.SubElement(packages, "add", key="Super", value=str(feed))
    if test_feed:
        ET.SubElement(packages, "add", key="TestObserver", value=str(test_feed))
    ET.SubElement(packages, "add", key="LockedDependencies", value=str(ROOT / ".nuget/packages"))
    path = output / "nuget.config"
    ET.ElementTree(config).write(path, encoding="utf-8")
    return path


def package_hashes(feed, version, packages=RUNTIME_PACKAGES):
    """Use NuGet's SHA-512 format to detect reused versions from the local cache."""
    hashes = {}
    for package in packages:
        archive = feed / f"{package}.{version}.nupkg"
        hashes[f"{package}/{version}"] = base64.b64encode(hashlib.sha512(archive.read_bytes()).digest()).decode("ascii")
    return hashes


def lock_entries(package):
    lock = ROOT / "src" / package.removeprefix("M.") / "packages.lock.json"
    return json.loads(lock.read_text(encoding="utf-8-sig"))["dependencies"]["net6.0"]


def locked_libraries(package):
    """Return the lock file entries of the libraries that the package brings along."""
    locked = lock_entries(package)
    return {library: locked[library] for library in LIBRARIES.get(package, ())}


def check_runtime_dependencies(assets, locked):
    """Require the reviewed runtime binaries and allow compatible host Newtonsoft.Json patches."""
    unexpected = {"jsonschema.net", "newtonsoft.json.schema", "corvus.json.validator", "corvus.text.json"}
    unexpected.difference_update(package.lower() for package in locked)
    unexpected_dlls = {name + ".dll" for name in unexpected}
    for target, entries in assets["targets"].items():
        if (unexpected.intersection(key.split("/")[0].lower() for key in entries)
                or any(path.split("/")[-1].lower() in unexpected_dlls
                       for entry in entries.values() for path in entry.get("runtime", {}))):
            raise ValueError(f"Unexpected JSON schema evaluator on {target}")
        for package in locked:
            matches = [key for key in entries if key.startswith(package + "/")]
            if len(matches) != 1:
                raise ValueError(f"Expected one {package} package on {target}, found {matches}")
            key, = matches
            version = key.split("/")[1]
            expected = locked[package]["resolved"]
            if package == "Newtonsoft.Json":
                # Studio can select a newer compatible patch than our minimum.
                if (not re.fullmatch(r"13\.\d+\.\d+", version)
                        or tuple(map(int, version.split("."))) < tuple(map(int, expected.split(".")))):
                    raise ValueError(f"Incompatible {key} on {target}")
            elif (version != expected
                  or assets["libraries"].get(key, {}).get("sha512") != locked[package]["contentHash"]):
                raise ValueError(f"Unexpected {key} binary on {target}")
            if not any(path.endswith(f"/{ASSEMBLIES.get(package, package)}.dll") for path in entries[key].get("runtime", {})):
                raise ValueError(f"Missing runtime assembly for {key} on {target}")


def check_native_library(assets):
    """Require the reviewed native library of Kafka's client with a build for the project's own platform."""
    pin = lock_entries("M.Super.Messaging.Kafka.Activities")["librdkafka.redist"]
    key = f"librdkafka.redist/{pin['resolved']}"
    library = assets["libraries"].get(key, {})
    for target, entries in assets["targets"].items():
        # UiPath restores runtime assets only, so NuGet lists a placeholder here instead of the native files. The
        # activity looks for them in the package folder. A Windows RID can have a version, the folder has none.
        rid = re.sub("[0-9.]*-", "-", target.partition("/")[2], count=1)
        if (key not in entries or library.get("sha512") != pin["contentHash"]
                or rid and not any(path.startswith(f"runtimes/{rid}/native/librdkafka.") for path in library.get("files", []))):
            raise ValueError(f"Missing the native Kafka library on {target}")


def check_restore(folder, kind, hashes):
    # CLI 1.208.0 reports only success on stdout. Inspect the resolved assets for
    # both the framework and its runtime-specific target before running the job.
    path = folder / ".local/AllDependencies.json"
    if not path.is_file():
        raise ValueError(f"Missing restore assets for {folder.name}")
    assets = json.loads(path.read_text(encoding="utf-8-sig"))
    project_data = json.loads((folder / "project.json").read_text(encoding="utf-8-sig"))
    requested = project_data["dotNetVersion"]
    windows = project_data["targetFramework"] == "Windows"
    expected_os = "win" if windows or sys.platform == "win32" else "osx" if sys.platform == "darwin" else "linux"
    frameworks = list(assets.get("project", {}).get("frameworks", {}))
    runtimes = list(assets.get("project", {}).get("runtimes", {}))
    # A Windows TFM can include a minimum OS version. Always match the complete
    # selected .NET version and require a target for every requested runtime.
    tfm = re.escape(requested) + (r"(?:-windows[0-9.]*)?" if windows else "")
    if len(frameworks) != 1 or not re.fullmatch(tfm, frameworks[0]):
        raise ValueError(f"Expected restore target {requested} for {folder.name}, found {frameworks}")
    if not runtimes or any(not re.fullmatch(expected_os + r"[0-9.]*-[a-z0-9-]+", rid) for rid in runtimes):
        raise ValueError(f"Expected {expected_os} runtime targets for {folder.name}, found {runtimes}")
    targets = {frameworks[0]} | {f"{frameworks[0]}/{rid}" for rid in runtimes}
    if set(assets["targets"]) != targets:
        raise ValueError(f"Expected restore targets {sorted(targets)} for {folder.name}, found {list(assets['targets'])}")
    graph = closure(*installed_packages(kind))
    libraries = {name: entry for package in graph for name, entry in locked_libraries(package).items()}
    if libraries:
        check_runtime_dependencies(assets, libraries)
    if kind == "Messaging":
        check_native_library(assets)
    expected = {key: digest for key, digest in hashes.items() if key.split("/")[0] in graph}
    actual = {key: item["sha512"] for key, item in assets["libraries"].items() if key.startswith("M.Super.")}
    if len(expected) != len(graph) or actual != expected:
        raise ValueError(f"{folder.name} did not restore the expected local packages")
    for target in assets["targets"].values():
        for key in expected:
            package, version = key.split("/")
            entry = target.get(key, {})
            dependencies = entry.get("dependencies", {})
            if package == CONFIG and "YamlDotNet" not in dependencies:
                raise ValueError(f"Missing YamlDotNet dependency for {package} in {folder.name}")
            # Only the portable libraries prohibit third-party dependencies.
            if package not in (CORE, ABSTRACTIONS):
                dependencies = {name: pin for name, pin in dependencies.items() if name.startswith("M.Super.")}
            if dependencies != {name: version for name in graph[package]}:
                raise ValueError(f"Unexpected dependencies for {package} in {folder.name}")
            if f"lib/net6.0/{package.removeprefix('M.')}.dll" not in entry.get("runtime", {}):
                raise ValueError(f"Missing runtime assembly for {package} in {folder.name}")


# UiPath's own compiler and analyzer sometimes end this way on Windows: a process that read invalid memory, as the
# number of its exit code, in hexadecimal or as the exception of .NET, a fatal error inside the .NET runtime, and
# the exit code of a process that stopped itself (0x80000003).
CRASHES = ("3221225477", "0xC0000005", "System.AccessViolationException", "0x80131506", "2147483651")


def run_cli(cli, config, folder, verb, *arguments, report=None):
    cmd = [cli, "rpa", verb, str(folder), *map(str, arguments), "--exclude-configured-sources",
           "--nuget-sources-config-path", str(config), "--output", "json"]
    for last in (False, True):
        result = subprocess.run(cmd, stdout=subprocess.PIPE, text=True, encoding="utf-8", timeout=240)
        (folder.parent / f"{folder.name}-{report or verb}.json").write_text(result.stdout, encoding="utf-8")
        response = json.loads(result.stdout)
        crashed = response["Result"] != "Success" and any(crash in response.get("Message", "") for crash in CRASHES)
        if last or not crashed:
            return result, response
        print(f"::warning::The UiPath CLI crashed during {verb} of {folder.name}. Trying once more.")


def invoke(cli, config, folder, verb, *arguments):
    result, response = run_cli(cli, config, folder, verb, *arguments)
    if response["Result"] != "Success" or not response["Data"]["Success"]:
        raise RuntimeError(f"{verb} failed for {folder.name}. See the saved CLI response.")
    if verb != "analyze":
        result.check_returncode()
    return response["Data"]


def check_findings(data, folder, expected_files):
    # The CLI can report a successful invocation even when the analyzer found an error.
    prefix = str(folder).replace("\\", "/") + "/"
    findings = []
    for finding in data["Findings"]:
        level, code = finding["Level"], finding["ErrorCode"]
        if level in ("Error", "Critical") or code == "SUPER-001":
            path = (finding.get("FilePath") or "").replace("\\", "/").removeprefix(prefix)
            findings.append((level, code, path))
    expected = [("Error", "SUPER-001", path) for path in expected_files]
    if sorted(findings) != sorted(expected):
        raise RuntimeError(f"Expected analyzer findings {expected}, found {findings}")


def check_pack(data, folder, target):
    if data["MinimumRobotVersion"] != TARGETS[target]:
        raise RuntimeError(f"Unexpected minimum Robot version for {target}: {data['MinimumRobotVersion']}")
    with ZipFile(data["PackagePath"]) as package:
        dependencies = json.loads(package.read("content/project.json"))["dependencies"]
        expected = json.loads((folder / "project.json").read_text(encoding="utf-8"))["dependencies"]
        if dependencies != expected:
            raise RuntimeError(f"Dependencies changed during packaging: {dependencies}")
        if not any(path.startswith(f"lib/{target}") and path.endswith(f"/{folder.name}.dll")
                   for path in package.namelist()):
            raise RuntimeError(f"Missing compiled {target} workflow in {data['PackagePath']}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", required=True, help="Local package version used by dotnet pack")
    parser.add_argument("--feed", type=Path, required=True)
    parser.add_argument("--observer", type=Path, default=OBSERVER_DLL, help="Local test observer assembly")
    parser.add_argument("--output", type=Path, required=True, help="New directory for projects and evidence")
    parser.add_argument("--platform", choices=["Portable", "Windows"], default="Portable")
    parser.add_argument("--target", choices=TARGETS, action="append", help="Repeat to check multiple targets")
    parser.add_argument("--part", choices=PARTS, action="append",
                        help="Check only this part of the projects. Repeat to check several. The default is all of them.")
    args = parser.parse_args()
    cli = shutil.which("uip")
    if not cli:
        parser.error("Install UiPath CLI and add uip to PATH.")
    try:
        hashes = package_hashes(args.feed, args.version, (*RUNTIME_PACKAGES, *FEATURES.values(), *PROVIDERS))
    except FileNotFoundError as error:
        parser.error(f"Missing local package {error.filename}")
    if not args.observer.is_file():
        parser.error("Build tools/robot-checks/observer in Release before checking projects.")
    output = args.output.resolve()
    output.mkdir(parents=True)
    config = sources(output, args.feed.resolve(), observer_feed(output, args.version, args.observer))
    targets = args.target or ["net8.0", "net10.0"]
    parts = args.part or list(PARTS)
    for target in targets:
        for kind in (kind for part in parts for kind in PARTS[part]):
            folder = project(output, kind, target, args.platform, args.version)
            invoke(cli, config, folder, "restore")
            check_restore(folder, kind, hashes)
            analysis = invoke(cli, config, folder, "analyze")
            check_findings(analysis, folder, ("Main.xaml",) if kind in ("Missing", "Standalone") else ())
            if kind == "Missing":
                print(f"{folder.name} reported SUPER-001")
                continue
            # Standalone deliberately omits Super Initialize. Check the finding before ignoring it for compilation.
            options = ("--ignored-rules", "SUPER-001") if kind == "Standalone" else ()
            data = invoke(cli, config, folder, "pack", output / "packages", *options)
            check_pack(data, folder, target)
            print(f"{folder.name} packed for {target}, minimum Robot {data['MinimumRobotVersion']}")

    if "core" not in parts:
        return
    # Inspect all placement cases in a single analysis per platform.
    target = "net8.0" if "net8.0" in targets else targets[0]
    folder = project(output, "Placement", target, args.platform, args.version)
    invoke(cli, config, folder, "restore")
    check_restore(folder, "Placement", hashes)
    check_findings(invoke(cli, config, folder, "analyze"), folder, PLACEMENT_ERRORS)
    print(f"{folder.name} reported SUPER-001 only on {', '.join(PLACEMENT_ERRORS)}")


if __name__ == "__main__":
    main()
