import base64
import contextlib
import hashlib
import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import MagicMock, patch
import xml.etree.ElementTree as ET
from zipfile import ZipFile

import check


def restore_assets(folder, feed, version):
    """Create the subset of CLI 1.208.0's NuGet assets file used by the verifier."""
    project = json.loads((folder / "project.json").read_text())
    target = project["dotNetVersion"]
    packages = check.closure(*(check.DEPENDENCIES.keys() & project["dependencies"].keys()))
    packages = {package: dict.fromkeys(sorted(dependencies), version) for package, dependencies in packages.items()}
    if check.EXTENSIONS in packages:
        packages[check.EXTENSIONS]["System.Activities.ViewModels"] = "1.20251103.2"
    libraries, resolved = {}, {}
    for package, dependencies in packages.items():
        key = f"{package}/{version}"
        archive = feed / f"{package}.{version}.nupkg"
        libraries[key] = {"sha512": base64.b64encode(hashlib.sha512(archive.read_bytes()).digest()).decode()}
        resolved[key] = {"dependencies": dependencies, "runtime": {f"lib/net6.0/{package[2:]}.dll": {}}}
    for owner in packages:
        for package, pin in check.locked_libraries(owner).items():
            key = f"{package}/{pin['resolved']}"
            resolved[f"{owner}/{version}"]["dependencies"][package] = pin["resolved"]
            libraries[key] = {"sha512": pin["contentHash"]}
            assembly = "ZstdSharp" if package == "ZstdSharp.Port" else package
            resolved[key] = {"runtime": {f"lib/netstandard2.0/{assembly}.dll": {}}}
    path = folder / ".local/AllDependencies.json"
    path.parent.mkdir()
    runtime = "win-x64" if project["targetFramework"] == "Windows" or sys.platform == "win32" else (
        "osx-arm64" if sys.platform == "darwin" else "linux-x64")
    if check.MESSAGING in packages:
        pin = check.lock_entries("M.Super.Messaging.Kafka.Activities")["librdkafka.redist"]
        # The CLI asks for runtime assets only, so NuGet writes a placeholder instead of the native files.
        resolved[f"librdkafka.redist/{pin['resolved']}"] = {"native": {f"runtimes/{runtime}/native/_._": {}}}
        libraries[f"librdkafka.redist/{pin['resolved']}"] = {
            "sha512": pin["contentHash"], "files": [f"runtimes/{runtime}/native/librdkafka.so"]}
    path.write_text(json.dumps({"libraries": libraries, "targets": {target: resolved, target + "/" + runtime: resolved},
                                "project": {"frameworks": {target: {}}, "runtimes": {runtime: {}}}}))
    return path


class RobotCheckTests(unittest.TestCase):
    def test_basic_examples_keep_credentials_inside_the_selected_provider_branch(self):
        root = ET.parse(check.ROOT / "samples/oauth-basic/Main.xaml").getroot()
        argument, = root.findall("./{*}Members/{*}Property")
        self.assertEqual(argument.get("Name"), "in_Provider")
        self.assertIsNone(argument.get("Default"))
        init, okta, keycloak = root.find("./{*}Sequence")
        self.assertTrue(init.tag.endswith("}SuperInitialize"))
        for gate, provider, url, scopes in (
                (okta, "Okta", "https://okta.example.org/oauth2/default/v1/token", "orders.read"),
                (keycloak, "Keycloak", "https://id.example.org/realms/orders/protocol/openid-connect/token", None)):
            self.assertEqual(gate.get("Condition"), f'[in_Provider = "{provider}"]')
            self.assertIsNone(gate.find("./{*}If.Else"))
            variables, credential, token = gate.find("./{*}If.Then/{*}Sequence")
            secure = {"[" + v.get("Name") + "]" for v in variables
                      if v.get("{http://schemas.microsoft.com/winfx/2006/xaml}TypeArguments") == "sec:SecureString"}
            self.assertEqual(credential.get("AssetName"), "Super" + provider)
            self.assertEqual(credential.get("Password"), token.get("ClientSecret"))
            self.assertEqual(secure, {token.get("AccessToken"), token.get("ClientSecret")})
            self.assertEqual(token.get("TokenEndpoint"), url)
            self.assertEqual(token.get("Authentication"), "Basic")
            self.assertEqual(token.get("Scopes"), scopes)
            self.assertIsNone(token.get("ExposeBearerToken"))
            self.assertIsNone(token.get("BearerToken"))

    def test_entra_sample_is_opt_in_and_never_logs_the_token_or_response(self):
        root = ET.parse(check.ROOT / "samples/oauth-entra/Main.xaml").getroot()
        argument, = root.findall("./{*}Members/{*}Property")
        self.assertEqual((argument.get("Name"), argument.get("Type")), ("in_RunExample", "InArgument(x:Boolean)"))
        self.assertIsNone(argument.get("Default"))
        self.assertIsNone(root.get("in_RunExample"))
        self.assertIsNone(root.find("./{*}Main.in_RunExample"))
        init, gate = root.find("./{*}Sequence")
        self.assertEqual(init.tag, "{clr-namespace:Super.Extensions;assembly=Super.Extensions}SuperInitialize")
        self.assertEqual(gate.get("Condition"), "[in_RunExample]")
        self.assertIsNone(gate.find("./{*}If.Else"))
        branch = gate.find("./{*}If.Then/{*}Sequence")
        for action in ("GetRobotCredential", "GetOAuthToken", "NetHttpRequest", "Throw"):
            step, = root.findall(".//{*}" + action)
            self.assertIn(step, branch.iter())
            self.assertTrue(step.get("DisplayName", "").startswith("Private:"), action)
        for action in ("WriteLine", "LogMessage", "AddLogFields", "TrackEvent"):
            self.assertIsNone(root.find(".//{*}" + action), action)
        failure = branch.find("./{*}If")
        self.assertIn("graphResponse.StatusCode<>System.Net.HttpStatusCode.OK", "".join(failure.get("Condition").split()))
        self.assertRegex(failure.find("./{*}If.Then/{*}Throw").get("Exception"),
                         r'^\[New System\.InvalidOperationException\("[^"]+"\)\]$')

    def test_entra_sample_hands_the_local_bearer_only_to_the_fixed_graph_request(self):
        root = ET.parse(check.ROOT / "samples/oauth-entra/Main.xaml").getroot()
        branch = root.find("./{*}Sequence/{*}If/{*}If.Then/{*}Sequence")
        types = "{http://schemas.microsoft.com/winfx/2006/xaml}TypeArguments"
        acquire = branch.find("./{*}Sequence")
        secret = acquire.find("./{*}Sequence.Variables/{*}Variable[@Name='clientSecret']")
        self.assertEqual(secret.get(types), "sec:SecureString")
        credential = acquire.find("./{*}GetRobotCredential")
        self.assertEqual(credential.get("AssetName"), "SuperEntraGraph")
        self.assertEqual(credential.get("Username"), "[clientId]")
        self.assertEqual(credential.get("Password"), "[clientSecret]")
        token = acquire.find("./{*}GetOAuthToken")
        self.assertEqual(token.get("ClientId"), credential.get("Username"))
        self.assertEqual(token.get("ClientSecret"), credential.get("Password"))
        self.assertEqual(token.get("Authentication"), "ClientSecretPost")
        self.assertEqual(token.get("TokenEndpoint"),
                         "https://login.microsoftonline.com/00000000-0000-0000-0000-000000000000/oauth2/v2.0/token")
        self.assertEqual(token.get("Scopes"), "https://graph.microsoft.com/.default")
        self.assertEqual(token.get("ExposeBearerToken"), "True")
        bearer = branch.find("./{*}Sequence.Variables/{*}Variable[@Name='bearerToken']")
        self.assertEqual(bearer.get(types), "x:String")
        self.assertEqual(token.get("BearerToken"), "[bearerToken]")
        request = branch.find("./{*}NetHttpRequest")
        self.assertEqual(request.get("OAuthToken"), token.get("BearerToken"))
        # Also catch accidental interpolation into a second destination, header or diagnostic.
        uses = [(node, key) for node in root.iter() for key, value in node.items()
                if key != "Name" and "bearertoken" in value.lower()]
        self.assertCountEqual(uses, [(token, "BearerToken"), (request, "OAuthToken")])
        self.assertFalse(any("bearertoken" in text.lower() for text in root.itertext()))
        self.assertEqual(request.get("AuthenticationType"), "OAuthToken")
        self.assertEqual(request.get("Method"), "GET")
        self.assertEqual(request.get("RequestUrl"), "https://graph.microsoft.com/v1.0/organization?$select=id")
        self.assertEqual(request.get("Result"), "[graphResponse]")
        for setting in ("FollowRedirects", "EnableCookies", "SaveRawRequestResponse", "ContinueOnError"):
            self.assertEqual(request.get(setting), "False", setting)
        self.assertEqual(request.get("DisableSslVerification", "False"), "False")

    def test_failure_sample_requires_explicit_upload_and_rethrows_the_original(self):
        sample = check.ROOT / "samples" / "reframework-failure" / "Main.xaml"
        root = ET.parse(sample).getroot()
        self.assertEqual(root.find(".//{*}SuperInitialize").get("AdditionalEvents"), "Lifecycle, Faults")
        design = "{http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation}"
        self.assertEqual(root.find(".//{*}Throw").get(design + "WorkflowViewState.IdRef"), "Throw_1")
        handler = root.find(".//{*}Catch/{*}ActivityAction/{*}Sequence")
        self.assertEqual([item.tag.split("}")[-1] for item in handler], ["TryCatch", "Rethrow"])
        save = handler.find(".//{*}SaveFailureSnapshot")
        self.assertEqual(save.get("Failure"), "[transactionError]")
        self.assertEqual(save.get("Saved"), "[snapshotSaved]")
        self.assertEqual(save.get("FilePath"), "[snapshotPath]")
        self.assertIsNone(save.get("Json"))
        upload = handler.find(".//{*}If")
        self.assertTrue(upload.get("Condition").startswith("[in_UploadSnapshot AndAlso snapshotSaved AndAlso "))
        self.assertEqual(upload.findall("./{*}If.Then/{*}UploadStorageFile"), root.findall(".//{*}UploadStorageFile"))
        self.assertEqual(upload.find("./{*}If.Then/{*}UploadStorageFile").get("Path"), "[snapshotPath]")
        self.assertTrue(upload.find(".//{*}UploadStorageFile").get("DisplayName").startswith("Private:"))
        self.assertNotIn("snapshotError", handler.find(".//{*}LogMessage").get("Message"))

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def test_reference_projects_run_the_same_work(self):
        for kind, count in (("Probe", 2), ("Control", 0), ("Missing", 0)):
            project = check.project(self.root, kind, "net10.0", "Portable", "2.0.0")
            dependencies = json.loads((project / "project.json").read_text())["dependencies"]
            self.assertEqual(dependencies, {} if kind == "Control" else {check.SINK: "[2.0.0]"})
            main = ET.parse(project / "Main.xaml")
            # The first one selects what App Insights needs, so a configured job attaches without a warning.
            self.assertEqual([node.get("AdditionalEvents") for node in main.findall(".//{*}SuperInitialize")],
                             ["Hierarchy, Faults", None][:count])
            self.assertEqual([node.get("Text") for node in main.findall(".//{*}WriteLine")],
                             [f"Checkpoint {step}" for step in range(1, 21)])

    def test_standalone_uses_typed_child_as_the_main_workflow(self):
        project = check.project(self.root, "Standalone", "net6.0", "Windows", "2.0.0")
        manifest = json.loads((project / "project.json").read_text())
        self.assertEqual(manifest["dependencies"], {check.SINK: "[2.0.0]"})
        self.assertEqual(manifest["main"], "Main.xaml")
        main = ET.parse(project / "Main.xaml")
        x = "{http://schemas.microsoft.com/winfx/2006/xaml}"
        self.assertEqual(main.getroot().get(x + "Class"), "Main")
        self.assertIsNone(main.find(".//{*}SuperInitialize"))
        row, = main.findall(".//{*}TrackEvent/{*}TrackEvent.EventProperties/{*}InArgument")
        self.assertEqual((row.get(x + "Key"), row.get(x + "TypeArguments"), row.text), ("ItemCount", "x:Int32", "42"))

    def test_evidence_adds_one_observer_without_changing_the_steps(self):
        for platform in ("Windows", "Portable"):
            project = check.project(self.root, "Evidence", "net8.0", platform, "2.0.0-probe.5")
            probe = check.project(self.root, "Probe", "net8.0", platform, "2.0.0-probe.5")
            self.assertEqual((project / "Main.xaml").read_bytes(), (probe / "Main.xaml").read_bytes())
            self.assertEqual(json.loads((project / "project.json").read_text())["dependencies"],
                             {check.SINK: "[2.0.0-probe.5]", "Super.RobotProbe": "[2.0.0-probe.5]"})

    def test_scope_uses_direct_extensions_dependency_and_nested_content(self):
        wf = "{http://schemas.microsoft.com/netfx/2009/xaml/activities}"
        extensions = "{clr-namespace:Super.Extensions;assembly=Super.Extensions}"
        for platform in ("Windows", "Portable"):
            with self.subTest(platform=platform):
                folder = check.project(self.root, "Scope", "net8.0", platform, "2.0.0-probe.5")
                manifest = json.loads((folder / "project.json").read_text())
                self.assertEqual(manifest["dependencies"], {"M.Super.Extensions": "[2.0.0-probe.5]"})
                main = ET.parse(folder / manifest["main"])
                sequence, = main.getroot()
                self.assertEqual(sequence.tag, wf + "Sequence")
                init, outer = sequence
                self.assertEqual(init.tag, extensions + "SuperInitialize")
                self.assertEqual(outer.tag, extensions + "SuperScope")
                self.assertEqual([step.tag for step in outer],
                                 [wf + "WriteLine", extensions + "SuperScope", wf + "WriteLine"])
                self.assertEqual([step.tag for step in outer[1]], [wf + "Delay", wf + "WriteLine"])
                self.assertEqual(outer[1][0].get("Duration"), "00:00:01")

    def test_config_loads_before_initialization_then_reads_typed_defaults_and_validates_without_files(self):
        config = "{clr-namespace:Super.Config.Activities;assembly=Super.Config.Activities}"
        extensions = "{clr-namespace:Super.Extensions;assembly=Super.Extensions}"
        for platform in ("Windows", "Portable"):
            with self.subTest(platform=platform):
                folder = check.project(self.root, "Config", "net8.0", platform, "2.0.0-probe.5")
                manifest = json.loads((folder / "project.json").read_text())
                self.assertEqual(manifest["dependencies"], {"M.Super.Config.Activities": "[2.0.0-probe.5]"})
                main = ET.parse(folder / manifest["main"])
                load, init, retries, enabled, validate = main.find("{*}Sequence")
                self.assertEqual(load.tag, config + "LoadConfiguration")
                self.assertEqual(set(load.attrib), {"DisplayName"})
                self.assertEqual(len(load), 0)
                self.assertEqual(init.tag, extensions + "SuperInitialize")
                for step, key, kind, value in ((retries, "Probe.RetryCount", "Integer", "3"),
                                               (enabled, "Probe.Enabled", "Boolean", "True")):
                    self.assertEqual(step.tag, config + "GetConfigValue")
                    self.assertEqual((step.get("Key"), step.get("ValueType"), step.get("DefaultValue")),
                                     (key, kind, value))
                self.assertEqual(validate.tag, config + "ValidateConfiguration")
                self.assertEqual(validate.get("Schema"), '{}{"type":"object"}')
                self.assertEqual(validate.get("ThrowOnInvalid"), "True")

    def test_config_requires_both_sibling_pins_and_the_locked_yaml_and_schema_runtimes(self):
        version = "2.0.0-probe.5"
        folder = check.project(self.root, "Config", "net8.0", "Windows", version)
        packages = (check.CONFIG, check.JSON_ACTIVITIES, check.EXTENSIONS, check.CORE, check.ABSTRACTIONS)
        for package in packages:
            (self.root / f"{package}.{version}.nupkg").write_bytes(package.encode())
        hashes = check.package_hashes(self.root, version, packages)
        path = restore_assets(folder, self.root, version)
        original = path.read_text()
        check.check_restore(folder, "Config", hashes)
        for target in ("net8.0", "net8.0/win-x64"):
            for package in (check.EXTENSIONS, check.JSON_ACTIVITIES, "YamlDotNet"):
                with self.subTest(target=target, edge=package):
                    assets = json.loads(original)
                    deps = assets["targets"][target][f"{check.CONFIG}/{version}"]["dependencies"]
                    if package == "YamlDotNet":
                        del deps[package]
                    else:
                        deps[package] = "1.0.0"
                    path.write_text(json.dumps(assets))
                    with self.assertRaisesRegex(ValueError, "M.Super.Config.Activities"):
                        check.check_restore(folder, "Config", hashes)
            for package in ("YamlDotNet", "Corvus.Text.Json", "Newtonsoft.Json"):
                with self.subTest(target=target, runtime=package):
                    assets = json.loads(original)
                    entries = assets["targets"][target]
                    key, = [name for name in entries if name.startswith(package + "/")]
                    del entries[key]["runtime"]
                    path.write_text(json.dumps(assets))
                    with self.assertRaisesRegex(ValueError, package):
                        check.check_restore(folder, "Config", hashes)
        assets = json.loads(original)
        key, = [name for name in assets["libraries"] if name.startswith("YamlDotNet/")]
        assets["libraries"][key]["sha512"] = "stale"
        path.write_text(json.dumps(assets))
        with self.assertRaisesRegex(ValueError, "YamlDotNet"):
            check.check_restore(folder, "Config", hashes)

    def test_guardrails_uses_one_direct_package_and_four_literal_inputs_after_initialization(self):
        guard = "{clr-namespace:Super.Guardrails.Activities;assembly=Super.Guardrails.Activities}"
        extensions = "{clr-namespace:Super.Extensions;assembly=Super.Extensions}"
        for platform in ("Windows", "Portable"):
            with self.subTest(platform=platform):
                folder = check.project(self.root, "Guardrails", "net8.0", platform, "2.0.0-probe.5")
                manifest = json.loads((folder / "project.json").read_text())
                self.assertEqual(manifest["dependencies"], {"M.Super.Guardrails.Activities": "[2.0.0-probe.5]"})
                main = ET.parse(folder / manifest["main"])
                init, *steps = main.find("{*}Sequence")
                self.assertEqual(init.tag, extensions + "SuperInitialize")
                self.assertEqual([step.tag for step in steps], [
                    guard + name for name in ("ScreenPromptInjection", "WrapUntrustedText", "CheckOutputPolicy",
                                              "SanitizeMarkup")])
                for step in steps:
                    self.assertEqual(set(step.attrib), {"DisplayName", "Text"})
                    self.assertRegex(step.get("Text"), r"^[A-Za-z*]")
                    self.assertEqual(len(step), 0)
                self.assertIn("**Status** <em>received</em>", steps[-1].get("Text"))

    def test_guardrails_requires_both_markup_parsers_without_schema_evaluators_on_every_target(self):
        version = "2.0.0-probe.5"
        folder = check.project(self.root, "Guardrails", "net8.0", "Windows", version)
        packages = (check.GUARDRAILS, check.EXTENSIONS, check.CORE, check.ABSTRACTIONS)
        for package in packages:
            (self.root / f"{package}.{version}.nupkg").write_bytes(package.encode())
        hashes = check.package_hashes(self.root, version, packages)
        path = restore_assets(folder, self.root, version)
        original = path.read_text()
        check.check_restore(folder, "Guardrails", hashes)
        for target in ("net8.0", "net8.0/win-x64"):
            with self.subTest(target=target, bundled=True):
                assets = json.loads(original)
                owner = assets["targets"][target][f"{check.GUARDRAILS}/{version}"]
                owner["runtime"]["lib/net6.0/Corvus.Text.Json.dll"] = {}
                path.write_text(json.dumps(assets))
                with self.assertRaisesRegex(ValueError, "Unexpected JSON schema"):
                    check.check_restore(folder, "Guardrails", hashes)
            for package in ("Corvus.Text.Json", "JsonSchema.Net", "Newtonsoft.Json.Schema", "Corvus.Json.Validator"):
                with self.subTest(target=target, package=package):
                    assets = json.loads(original)
                    assets["targets"][target][f"{package}/1.0.0"] = {}
                    path.write_text(json.dumps(assets))
                    with self.assertRaisesRegex(ValueError, "Unexpected JSON schema"):
                        check.check_restore(folder, "Guardrails", hashes)
            for package in ("Markdig", "AngleSharp"):
                for failure in ("missing", "runtime", "hash"):
                    with self.subTest(target=target, package=package, failure=failure):
                        assets = json.loads(original)
                        entries = assets["targets"][target]
                        key, = [name for name in entries if name.startswith(package + "/")]
                        if failure == "missing":
                            del entries[key]
                        elif failure == "runtime":
                            del entries[key]["runtime"]
                        else:
                            assets["libraries"][key]["sha512"] = "stale"
                        path.write_text(json.dumps(assets))
                        with self.assertRaisesRegex(ValueError, package):
                            check.check_restore(folder, "Guardrails", hashes)

    def test_governance_reads_the_ai_usage_and_brings_only_extensions(self):
        version = "2.0.0-probe.5"
        for platform in ("Windows", "Portable"):
            folder = check.project(self.root, "Governance", "net8.0", platform, version)
            manifest = json.loads((folder / "project.json").read_text())
            self.assertEqual(manifest["dependencies"], {"M.Super.Governance.Activities": f"[{version}]"})
            init, usage = ET.parse(folder / "Main.xaml").find("{*}Sequence")
            self.assertEqual(init.tag, "{clr-namespace:Super.Extensions;assembly=Super.Extensions}SuperInitialize")
            self.assertEqual(usage.tag, "{clr-namespace:Super.Governance.Activities;"
                                        "assembly=Super.Governance.Activities}GetAiUsageSummary")
        folder = self.root / "SuperGovernanceWindows8"
        packages = (check.GOVERNANCE, check.EXTENSIONS, check.CORE, check.ABSTRACTIONS)
        self.assertEqual(set(check.closure(check.GOVERNANCE)), set(packages))
        for package in packages:
            (self.root / f"{package}.{version}.nupkg").write_bytes(package.encode())
        hashes = check.package_hashes(self.root, version, packages)
        path = restore_assets(folder, self.root, version)
        check.check_restore(folder, "Governance", hashes)
        assets = json.loads(path.read_text())
        assets["targets"]["net8.0"][f"{check.GOVERNANCE}/{version}"]["dependencies"][check.SINK] = version
        path.write_text(json.dumps(assets))
        with self.assertRaisesRegex(ValueError, "Unexpected dependencies for M.Super.Governance.Activities"):
            check.check_restore(folder, "Governance", hashes)

    def test_json_is_an_independent_package_with_a_literal_schema_and_object_input(self):
        for platform in ("Windows", "Portable"):
            with self.subTest(platform=platform):
                folder = check.project(self.root, "Json", "net8.0", platform, "2.0.0-probe.5")
                manifest = json.loads((folder / "project.json").read_text())
                self.assertEqual(manifest["dependencies"], {"M.Super.Json.Activities": "[2.0.0-probe.5]"})
                main = ET.parse(folder / manifest["main"])
                validate, query, compare = main.find("{*}Sequence")
                self.assertTrue(query.tag.endswith("}QueryJson"))
                self.assertEqual((query.get("Language"), query.get("Query")), ("JmesPath", "amount"))
                self.assertEqual((compare.get("Expected"), compare.get("Actual")), ('[CObj("7")]', '[CObj("7.0")]'))
                self.assertEqual(validate.tag, "{clr-namespace:Super.Json.Activities;assembly=Super.Json.Activities}"
                                               "ValidateJsonSchema")
                self.assertEqual(validate.get("Data"), '[CObj("{""amount"":7}")]')
                self.assertTrue(validate.get("Schema").startswith("{}"))
                self.assertEqual(json.loads(validate.get("Schema")[2:]), {
                    "type": "object", "required": ["amount"], "properties": {"amount": {"type": "integer"}}})

    def test_json_resolves_reviewed_schema_binaries_on_every_target_and_allows_compatible_host_patches(self):
        version = "2.0.0-probe.5"
        folder = check.project(self.root, "Json", "net8.0", "Windows", version)
        (self.root / f"{check.JSON_ACTIVITIES}.{version}.nupkg").write_bytes(b"fixture")
        hashes = check.package_hashes(self.root, version, (check.JSON_ACTIVITIES,))
        path = restore_assets(folder, self.root, version)
        original = path.read_text()
        check.check_restore(folder, "Json", hashes)
        for package in ("JsonSchema.Net", "Newtonsoft.Json.Schema", "Corvus.Json.Validator"):
            with self.subTest(package=package), self.assertRaisesRegex(ValueError, "Unexpected JSON schema"):
                assets = json.loads(original)
                assets["targets"]["net8.0/win-x64"][f"{package}/1.0.0"] = {}
                path.write_text(json.dumps(assets))
                check.check_restore(folder, "Json", hashes)
        for package in ("Corvus.Text.Json", "Newtonsoft.Json"):
            failures = ["missing", "runtime", "major"]
            failures += ["old", "prerelease"] if package == "Newtonsoft.Json" else ["hash"]
            for failure in failures:
                with self.subTest(package=package, failure=failure):
                    assets = json.loads(original)
                    target = assets["targets"]["net8.0/win-x64"]
                    key, = [name for name in target if name.startswith(package + "/")]
                    if failure == "missing":
                        del target[key]
                    elif failure == "runtime":
                        del target[key]["runtime"]
                    elif failure == "hash":
                        assets["libraries"][key]["sha512"] = "stale"
                    else:
                        bad = {"old": "13.0.1", "prerelease": "13.0.4-preview", "major": "14.0.0"}[failure]
                        target[f"{package}/{bad}"] = target.pop(key)
                    path.write_text(json.dumps(assets))
                    with self.assertRaisesRegex(ValueError, package):
                        check.check_restore(folder, "Json", hashes)
        patched = original.replace("Newtonsoft.Json/13.0.3", "Newtonsoft.Json/13.0.4")
        self.assertNotEqual(patched, original)
        path.write_text(patched)
        check.check_restore(folder, "Json", hashes)

    def test_calendar_includes_the_sample_and_restores_only_reviewed_binaries(self):
        version = "2.0.0-probe.5"
        folder = check.project(self.root, "Calendar", "net8.0", "Windows", version)
        manifest = json.loads((folder / "project.json").read_text())
        self.assertEqual(manifest["dependencies"], {"M.Super.Calendar.Activities": f"[{version}]"})
        self.assertIsNone(ET.parse(folder / "Main.xaml").find("{*}Members"))
        self.assertEqual((folder / "SlaDeadline.xaml").read_bytes(), check.SLA_DEADLINE.read_bytes())
        # The CLI resolves the type of the calendar variable through the list of assemblies.
        sample = ET.parse(folder / "SlaDeadline.xaml").getroot()
        self.assertEqual(sample.get("{http://schemas.microsoft.com/winfx/2006/xaml}Class"), "SlaDeadline")
        self.assertIn("Super.Calendar.Activities", [item.text for item in sample.findall(".//{*}AssemblyReference")])
        (self.root / f"{check.CALENDAR}.{version}.nupkg").write_bytes(b"fixture")
        hashes = check.package_hashes(self.root, version, (check.CALENDAR,))
        path = restore_assets(folder, self.root, version)
        original = path.read_text()
        check.check_restore(folder, "Calendar", hashes)
        for package in ("Cronos", "TimeZoneConverter"):
            for failure in ("missing", "runtime", "hash"):
                with self.subTest(package=package, failure=failure), self.assertRaisesRegex(ValueError, package):
                    assets = json.loads(original)
                    target = assets["targets"]["net8.0/win-x64"]
                    key, = [name for name in target if name.startswith(package + "/")]
                    if failure == "missing":
                        del target[key]
                    elif failure == "runtime":
                        del target[key]["runtime"]
                    else:
                        assets["libraries"][key]["sha512"] = "stale"
                    path.write_text(json.dumps(assets))
                    check.check_restore(folder, "Calendar", hashes)

    def test_coordination_is_an_independent_package_that_compiles_every_activity_without_a_server(self):
        coordination = "{clr-namespace:Super.Coordination.Activities;assembly=Super.Coordination.Activities}"
        types = "{http://schemas.microsoft.com/winfx/2006/xaml}TypeArguments"
        for platform in ("Windows", "Portable"):
            with self.subTest(platform=platform):
                folder = check.project(self.root, "Coordination", "net8.0", platform, "2.0.0-probe.5")
                manifest = json.loads((folder / "project.json").read_text())
                self.assertEqual(manifest["dependencies"], {"M.Super.Coordination.Activities": "[2.0.0-probe.5]"})
                main = ET.parse(folder / manifest["main"])
                self.assertIn("Super.Coordination.Activities",
                              [item.text for item in main.findall(".//{*}AssemblyReference")])
                gate, = main.find("{*}Sequence")
                self.assertEqual(gate.get("Condition"), "False")
                self.assertIsNone(gate.find("{*}If.Else"))
                variables, *steps = gate.find("{*}If.Then/{*}Sequence")
                self.assertEqual({item.get("Name"): item.get(types) for item in variables},
                                 {"server": "sec:SecureString", "handle": "coord:LockHandle",
                                  "state": "coord:CircuitState",
                                  "outputs": "scg:Dictionary(x:String, x:Object)"})
                self.assertEqual([step.tag.removeprefix(coordination) for step in steps],
                                 ["LockScope", "SemaphoreScope", "EnsureSingleInstance", "AcquireLock", "ReleaseLock",
                                  "RunOnce", "MarkStepDone", "WasStepDone", "ClearIdempotencyKey",
                                  "RateLimitScope", "CircuitBreakerScope", "GetCircuitState", "ResetCircuit"])
                for step in (*steps[:3], steps[5], *steps[9:11]):
                    self.assertIsNotNone(step.find("{*}" + step.tag.removeprefix(coordination) +
                                                   ".Body/{*}ActivityAction/{*}WriteLine"))
                for step in (*steps[:4], *steps[5:9], *steps[10:]):
                    self.assertEqual(step.get("ConnectionString"), "[server]")
                self.assertEqual({step.get("Handle") for step in steps[3:5]}, {"[handle]"})
                # State of one job needs no server.
                self.assertEqual((steps[9].get("SharedBy"), steps[9].get("ConnectionString")), ("ThisJob", None))

    def test_every_package_has_a_project_with_its_own_dependencies(self):
        self.assertEqual(check.FEATURES["Json"], check.JSON_ACTIVITIES)
        self.assertEqual({check.ACTIVITIES, check.SINK, *check.FEATURES.values(), *check.PROVIDERS},
                         {package for package in check.DEPENDENCIES if package.endswith(".Activities")})
        self.assertEqual(check.closure(*check.installed_packages("Config")), {
            check.CONFIG: {check.EXTENSIONS, check.JSON_ACTIVITIES}, check.JSON_ACTIVITIES: set(),
            check.EXTENSIONS: {check.CORE, check.ABSTRACTIONS}, check.CORE: {check.ABSTRACTIONS}, check.ABSTRACTIONS: set()})
        self.assertEqual([check.installed_packages(kind) for kind in ("Control", "Poll", "Policy", "Probe")],
                         [(), (check.ACTIVITIES,), (check.EXTENSIONS,), (check.SINK,)])

    def test_no_workflow_uses_an_array_of_the_xaml_namespace(self):
        # That namespace has no arrays. A workflow with x:String[] instead of s:String[] does not load.
        for kind in check.FEATURES:
            folder = check.project(self.root, kind, "net8.0", "Windows", "2.0.0-probe.5")
            for path in folder.rglob("*.xaml"):
                with self.subTest(kind=kind, file=path.name):
                    self.assertNotRegex(path.read_text(encoding="utf-8"), r"\bx:\w+\[")

    def test_a_package_needs_a_workflow_with_its_activities(self):
        with patch.dict(check.FEATURES, {"New": "M.Super.New.Activities"}), \
                self.assertRaisesRegex(ValueError, "no workflow with the activities of M.Super.New.Activities"):
            check.project(self.root, "New", "net8.0", "Windows", "2.0.0-probe.6")

    def test_repeats_a_command_once_after_a_crash_of_the_cli(self):
        crash = {"Result": "Failure", "Message": "Analyze failed: Process exited with code 3221225477"}
        fatal = {"Result": "Failure", "Message": "Analyze failed: Fatal error.\r\nInternal CLR error. (0x80131506)"}
        memory = {"Result": "Failure", "Message": "Analyze failed: Fatal error.\r\n0xC0000005"}
        named = {"Result": "Failure", "Message": "Analyze failed: Fatal error.\r\nSystem.AccessViolationException: Attempted to read or write protected memory."}
        stopped = {"Result": "Failure", "Message": "Analyze failed: Process exited with code 2147483651"}
        failure = {"Result": "Failure", "Message": "Analyze failed: Process exited with code 1"}
        success = {"Result": "Success", "Data": {"Success": True}}
        for responses, calls, passes in (([crash, success], 2, True), ([fatal, success], 2, True), ([memory, success], 2, True),
                                         ([named, success], 2, True), ([stopped, success], 2, True), ([crash, fatal], 2, False),
                                         ([failure], 1, False)):
            with self.subTest(responses=responses), contextlib.redirect_stdout(io.StringIO()) as output, \
                    patch("subprocess.run", side_effect=[
                        subprocess.CompletedProcess([], 0, json.dumps(item)) for item in responses]) as run:
                if passes:
                    self.assertEqual(check.invoke("uip", "config", self.root / "Probe", "analyze"), success["Data"])
                else:
                    with self.assertRaisesRegex(RuntimeError, "analyze failed for Probe"):
                        check.invoke("uip", "config", self.root / "Probe", "analyze")
                self.assertEqual(run.call_count, calls)
                self.assertEqual(output.getvalue().count("::warning::"), calls - 1)

    def test_coordination_requires_the_locked_redis_client_on_every_target(self):
        version = "2.0.0-probe.5"
        folder = check.project(self.root, "Coordination", "net8.0", "Windows", version)
        (self.root / f"{check.COORDINATION}.{version}.nupkg").write_bytes(b"fixture")
        hashes = check.package_hashes(self.root, version, (check.COORDINATION,))
        path = restore_assets(folder, self.root, version)
        original = path.read_text()
        check.check_restore(folder, "Coordination", hashes)
        for target in ("net8.0", "net8.0/win-x64"):
            for failure in ("missing", "runtime", "hash", "framework"):
                with self.subTest(target=target, failure=failure):
                    assets = json.loads(original)
                    entries = assets["targets"][target]
                    key, = [name for name in entries if name.startswith("StackExchange.Redis/")]
                    expected = "StackExchange.Redis"
                    if failure == "missing":
                        del entries[key]
                    elif failure == "runtime":
                        del entries[key]["runtime"]
                    elif failure == "hash":
                        assets["libraries"][key]["sha512"] = "stale"
                    else:
                        # The package works without Super Extensions and must not start to require it.
                        entries[f"{check.COORDINATION}/{version}"]["dependencies"][check.EXTENSIONS] = version
                        expected = "Unexpected dependencies"
                    path.write_text(json.dumps(assets))
                    with self.assertRaisesRegex(ValueError, expected):
                        check.check_restore(folder, "Coordination", hashes)

    def test_data_protection_compiles_every_activity_and_needs_only_abstractions(self):
        data = "{clr-namespace:Super.DataProtection.Activities;assembly=Super.DataProtection.Activities}"
        package, version = check.FEATURES["DataProtection"], "2.0.0-probe.5"
        for platform in ("Windows", "Portable"):
            with self.subTest(platform=platform):
                folder = check.project(self.root, "DataProtection", "net8.0", platform, version)
                manifest = json.loads((folder / "project.json").read_text())
                self.assertEqual(manifest["dependencies"], {package: f"[{version}]"})
                gate, = ET.parse(folder / manifest["main"]).find("{*}Sequence")
                self.assertEqual(gate.get("Condition"), "False")
                _, *steps = gate.find("{*}If.Then/{*}Sequence")
                self.assertEqual([step.tag.removeprefix(data) for step in steps],
                                 ["RedactText", "MaskValue", "TokenizeValue", "DetokenizeValue", "HashForJoin"])
        folder = self.root / "SuperDataProtectionWindows8"
        packages = (package, check.ABSTRACTIONS, check.EXTENSIONS)
        for name in packages:
            (self.root / f"{name}.{version}.nupkg").write_bytes(name.encode())
        hashes = check.package_hashes(self.root, version, packages)
        path = restore_assets(folder, self.root, version)
        check.check_restore(folder, "DataProtection", hashes)
        # The package works without Super Extensions and must not start to require it.
        assets = json.loads(path.read_text())
        assets["targets"]["net8.0/win-x64"][f"{package}/{version}"]["dependencies"][check.EXTENSIONS] = version
        path.write_text(json.dumps(assets))
        with self.assertRaisesRegex(ValueError, "Unexpected dependencies"):
            check.check_restore(folder, "DataProtection", hashes)

    def test_banking_is_an_independent_package_that_compiles_every_activity(self):
        package, version = check.FEATURES["Banking"], "2.0.0-probe.5"
        folder = check.project(self.root, "Banking", "net8.0", "Portable", version)
        manifest = json.loads((folder / "project.json").read_text())
        self.assertEqual(manifest["dependencies"], {package: f"[{version}]"})
        main = ET.parse(folder / manifest["main"])
        catalog = json.loads((check.ROOT / "src/Super.Banking.Activities/Resources/ActivitiesMetadata.json").read_text())
        used = {step.tag.partition("}")[2] for step in main.iter() if "Super.Banking.Activities" in step.tag}
        self.assertEqual(used, {item["ShortName"] for item in catalog["Activities"]})
        (self.root / f"{package}.{version}.nupkg").write_bytes(b"fixture")
        hashes = check.package_hashes(self.root, version, (package,))
        restore_assets(folder, self.root, version)
        check.check_restore(folder, "Banking", hashes)

    def test_data_compiles_every_activity_with_the_reviewed_libraries(self):
        package, version = check.FEATURES["Data"], "2.0.0-probe.5"
        folder = check.project(self.root, "Data", "net8.0", "Portable", version)
        manifest = json.loads((folder / "project.json").read_text())
        self.assertEqual(manifest["dependencies"], {package: f"[{version}]"})
        main = ET.parse(folder / manifest["main"])
        catalog = json.loads((check.ROOT / "src/Super.Data.Activities/Resources/ActivitiesMetadata.json").read_text())
        used = {step.tag.partition("}")[2] for step in main.iter() if "Super.Data.Activities" in step.tag}
        self.assertEqual({name for name in used if "." not in name}, {item["ShortName"] for item in catalog["Activities"]})
        (self.root / f"{package}.{version}.nupkg").write_bytes(b"fixture")
        hashes = check.package_hashes(self.root, version, (package,))
        path = restore_assets(folder, self.root, version)
        check.check_restore(folder, "Data", hashes)
        original = path.read_text()
        for library in ("Snappier", "YamlDotNet", "ZstdSharp.Port", "Newtonsoft.Json"):
            with self.subTest(library=library):
                assets = json.loads(original)
                entries = assets["targets"]["net8.0"]
                key, = [name for name in entries if name.startswith(library + "/")]
                del entries[key]["runtime"]
                path.write_text(json.dumps(assets))
                with self.assertRaisesRegex(ValueError, library):
                    check.check_restore(folder, "Data", hashes)

    def test_edi_is_an_independent_package_that_compiles_every_activity(self):
        package, version = check.FEATURES["Edi"], "2.0.0-probe.5"
        folder = check.project(self.root, "Edi", "net8.0", "Windows", version)
        manifest = json.loads((folder / "project.json").read_text())
        self.assertEqual(manifest["dependencies"], {package: f"[{version}]"})
        main = ET.parse(folder / manifest["main"])
        self.assertIn("Super.Edi.Activities", [item.text for item in main.findall(".//{*}AssemblyReference")])
        catalog = json.loads((check.ROOT / "src/Super.Edi.Activities/Resources/ActivitiesMetadata.json").read_text())
        self.assertEqual({step.tag.partition("}")[2] for step in main.iter() if "Super.Edi" in step.tag},
                         {item["ShortName"] for item in catalog["Activities"]})
        (self.root / f"{package}.{version}.nupkg").write_bytes(b"fixture")
        hashes = check.package_hashes(self.root, version, (package,))
        path = restore_assets(folder, self.root, version)
        check.check_restore(folder, "Edi", hashes)
        assets = json.loads(path.read_text())
        assets["targets"]["net8.0"][f"{package}/{version}"]["dependencies"][check.EXTENSIONS] = version
        path.write_text(json.dumps(assets))
        with self.assertRaisesRegex(ValueError, "Unexpected dependencies"):
            check.check_restore(folder, "Edi", hashes)

    def test_secops_is_an_independent_package_that_compiles_every_activity(self):
        package, version = check.FEATURES["SecOps"], "2.0.0-probe.5"
        folder = check.project(self.root, "SecOps", "net8.0", "Windows", version)
        manifest = json.loads((folder / "project.json").read_text())
        self.assertEqual(manifest["dependencies"], {package: f"[{version}]"})
        main = ET.parse(folder / manifest["main"])
        self.assertIn("Super.SecOps.Activities", [item.text for item in main.findall(".//{*}AssemblyReference")])
        catalog = json.loads((check.ROOT / "src/Super.SecOps.Activities/Resources/ActivitiesMetadata.json").read_text())
        self.assertEqual({step.tag.partition("}")[2] for step in main.iter() if "Super.SecOps" in step.tag},
                         {item["ShortName"] for item in catalog["Activities"]})
        (self.root / f"{package}.{version}.nupkg").write_bytes(b"fixture")
        hashes = check.package_hashes(self.root, version, (package,))
        path = restore_assets(folder, self.root, version)
        check.check_restore(folder, "SecOps", hashes)
        assets = json.loads(path.read_text())
        assets["targets"]["net8.0"][f"{package}/{version}"]["dependencies"][check.EXTENSIONS] = version
        path.write_text(json.dumps(assets))
        with self.assertRaisesRegex(ValueError, "Unexpected dependencies"):
            check.check_restore(folder, "SecOps", hashes)

    def test_a_project_with_the_placement_rule_starts_with_super_initialize(self):
        # Every package that depends on Extensions brings SUPER-001 along, which is an Error.
        kinds = [kind for kind, package in check.FEATURES.items() if check.EXTENSIONS in check.closure(package)]
        self.assertIn("Testing", kinds)
        for kind in kinds:
            with self.subTest(kind):
                folder = check.project(self.root, kind, "net8.0", "Portable", "2.0.0-probe.5")
                steps = [step.tag.partition("}")[2] for step in ET.parse(folder / "Main.xaml").find("{*}Sequence")]
                self.assertEqual("SuperInitialize", [step for step in steps if "." not in step and step != "LoadConfiguration"][0])

    def test_testing_compiles_every_activity_without_the_recorder_package(self):
        package, version = check.FEATURES["Testing"], "2.0.0-probe.5"
        folder = check.project(self.root, "Testing", "net8.0", "Windows", version)
        manifest = json.loads((folder / "project.json").read_text())
        self.assertEqual(manifest["dependencies"], {package: f"[{version}]"})
        main = ET.parse(folder / manifest["main"])
        self.assertIn("Super.Testing.Activities", [item.text for item in main.findall(".//{*}AssemblyReference")])
        catalog = json.loads((check.ROOT / "src/Super.Testing.Activities/Resources/ActivitiesMetadata.json").read_text())
        self.assertEqual({step.tag.partition("}")[2] for step in main.iter() if "Super.Testing" in step.tag},
                         {item["ShortName"] for item in catalog["Activities"]})
        self.assertEqual(set(check.closure(package)),
                         {package, check.EXTENSIONS, check.CORE, check.ABSTRACTIONS, check.JSON_ACTIVITIES})

    def test_messaging_compiles_every_activity_in_every_connection_without_a_broker(self):
        core = "{clr-namespace:Super.Messaging.Activities;assembly=Super.Messaging.Activities}"
        types = "{http://schemas.microsoft.com/winfx/2006/xaml}TypeArguments"
        for platform in ("Windows", "Portable"):
            with self.subTest(platform=platform):
                folder = check.project(self.root, "Messaging", "net8.0", platform, "2.0.0-probe.5")
                manifest = json.loads((folder / "project.json").read_text())
                self.assertEqual(manifest["dependencies"], {provider: "[2.0.0-probe.5]" for provider in check.PROVIDERS})
                main = ET.parse(folder / manifest["main"])
                self.assertIn("Super.Messaging.Activities",
                              [item.text for item in main.findall(".//{*}AssemblyReference")])
                gate, = main.find("{*}Sequence")
                self.assertEqual(gate.get("Condition"), "False")
                self.assertIsNone(gate.find("{*}If.Else"))
                variables, *connections = gate.find("{*}If.Then/{*}Sequence")
                self.assertEqual({item.get("Name"): item.get(types) for item in variables},
                                 {"secret": "sec:SecureString", "messages": "msg:BrokerMessage[]"})
                self.assertEqual([connection.tag.split("}")[1] for connection in connections],
                                 ["KafkaConnection", "RabbitMqConnection", "ServiceBusConnection"])
                for provider, connection in zip(check.PROVIDERS, connections):
                    name = provider.removeprefix("M.")
                    self.assertTrue(connection.tag.startswith(f"{{clr-namespace:{name};assembly={name}}}"))
                    self.assertIn(connection.get("Password", connection.get("ConnectionString")), (None, "[secret]"))
                    self.assertEqual([step.tag.removeprefix(core) for step in connection[0][0][0]],
                                     ["PublishMessage", "ReceiveMessages", "PeekMessages", "AcknowledgeMessage",
                                      "AbandonMessage", "DeadLetterMessage"])

    def test_messaging_requires_every_client_and_the_native_kafka_library(self):
        version = "2.0.0-probe.5"
        folder = check.project(self.root, "Messaging", "net8.0", "Windows", version)
        packages = (check.MESSAGING, *check.PROVIDERS)
        for package in packages:
            (self.root / f"{package}.{version}.nupkg").write_bytes(package.encode())
        hashes = check.package_hashes(self.root, version, packages)
        path = restore_assets(folder, self.root, version)
        original = path.read_text()
        check.check_restore(folder, "Messaging", hashes)
        clients = [client for provider in check.PROVIDERS for client in check.LIBRARIES[provider]]
        self.assertEqual(len(clients), len(check.PROVIDERS))
        for package in (*clients, "librdkafka.redist", check.MESSAGING):
            with self.subTest(package=package):
                assets = json.loads(original)
                entries = assets["targets"]["net8.0/win-x64"]
                key, = [name for name in entries if name.startswith(package + "/")]
                del entries[key]
                path.write_text(json.dumps(assets))
                with self.assertRaisesRegex(ValueError, "native Kafka" if package == "librdkafka.redist" else package):
                    check.check_restore(folder, "Messaging", hashes)
        for change in ({"files": ["runtimes/linux-s390x/native/librdkafka.so"]}, {"files": []}, {"sha512": "another"}):
            with self.subTest(change=change):
                assets = json.loads(original)
                library, = [entry for name, entry in assets["libraries"].items() if name.startswith("librdkafka.redist/")]
                library.update(change)
                path.write_text(json.dumps(assets))
                with self.assertRaisesRegex(ValueError, "native Kafka"):
                    check.check_restore(folder, "Messaging", hashes)
        assets = json.loads(original)
        assets["targets"]["net8.0"][f"{check.PROVIDERS[0]}/{version}"]["dependencies"][check.EXTENSIONS] = version
        path.write_text(json.dumps(assets))
        with self.assertRaisesRegex(ValueError, "Unexpected dependencies"):
            check.check_restore(folder, "Messaging", hashes)

    def test_observer_feed_contains_only_the_test_library_and_its_exact_dependency(self):
        source = self.root / "probe.dll"
        source.write_bytes(b"fixture")
        with self.assertRaises(ValueError):
            check.observer_feed(self.root, "../wrong", source)
        feed = check.observer_feed(self.root, "2.0.0-probe.5", source)
        with ZipFile(feed / "Super.RobotProbe.2.0.0-probe.5.nupkg") as package:
            self.assertEqual(len(package.namelist()), 2)
            self.assertEqual(package.read("lib/net6.0/Super.RobotProbe.dll"), b"fixture")
            dep = ET.fromstring(package.read("Super.RobotProbe.nuspec")).find(".//dependency")
            self.assertEqual(dep.attrib, {"id": "M.Super.Extensions", "version": "[2.0.0-probe.5]"})

    def test_retry_uses_only_the_standalone_activities_package(self):
        for platform in ("Windows", "Portable"):
            with self.subTest(platform=platform):
                project = check.project(self.root, "Retry", "net8.0", platform, "2.0.0-probe.1")
                manifest = json.loads((project / "project.json").read_text())
                self.assertEqual(manifest["dependencies"], {"M.Super.Activities": "[2.0.0-probe.1]"})
                self.assertEqual(manifest["targetFramework"], platform)
                self.assertEqual(manifest["expressionLanguage"], "VisualBasic")
                path = project / manifest["main"]
                self.assertEqual(path.read_bytes(), check.BUILDING_BLOCKS["Retry"].read_bytes())
                main = ET.parse(path)
                recover, fail = main.findall(".//{*}RetryWithBackoff")
                self.assertEqual((recover.get("MaxAttempts"), recover.get("InitialDelay"), recover.get("MaxDelay")),
                                 ("6", "00:00:01", "00:00:10"))
                self.assertEqual((recover.get("Attempts"), recover.get("LastException")),
                                 ("[reportedAttempts]", "[lastError]"))
                self.assertIsNotNone(recover.find("{*}RetryWithBackoff.Condition"))
                self.assertIsNotNone(recover.find("{*}RetryWithBackoff.BeforeRetry"))
                self.assertIs(main.find(".//{*}TryCatch.Try/{*}RetryWithBackoff"), fail)
                self.assertEqual(fail.get("MaxAttempts"), "2")

    def test_poll_uses_only_the_standalone_activities_package(self):
        for platform in ("Windows", "Portable"):
            with self.subTest(platform=platform):
                project = check.project(self.root, "Poll", "net8.0", platform, "2.0.0-probe.1")
                manifest = json.loads((project / "project.json").read_text())
                self.assertEqual(manifest["dependencies"], {"M.Super.Activities": "[2.0.0-probe.1]"})
                self.assertEqual(manifest["targetFramework"], platform)
                path = project / manifest["main"]
                self.assertEqual(path.read_bytes(), check.BUILDING_BLOCKS["Poll"].read_bytes())
                main = ET.parse(path)
                ready, late = main.findall(".//{*}PollUntil")
                # Compile two closed types of the generic activity.
                types = "{http://schemas.microsoft.com/winfx/2006/xaml}TypeArguments"
                self.assertEqual((ready.get(types), late.get(types)), ("x:String", "x:Int32"))
                self.assertIs(main.find(".//{*}TryCatch.Try/{*}PollUntil"), late)

    def test_validate_uses_only_the_standalone_activities_package(self):
        for platform in ("Windows", "Portable"):
            with self.subTest(platform=platform):
                project = check.project(self.root, "Validate", "net8.0", platform, "2.0.0-probe.1")
                manifest = json.loads((project / "project.json").read_text())
                self.assertEqual(manifest["dependencies"], {"M.Super.Activities": "[2.0.0-probe.1]"})
                self.assertEqual(manifest["targetFramework"], platform)
                path = project / manifest["main"]
                self.assertEqual(path.read_bytes(), check.BUILDING_BLOCKS["Validate"].read_bytes())
                main = ET.parse(path)
                self.assertEqual(len(main.findall(".//{*}ValidateArguments")), 1)
                # The project has no type for a typed catch. The run reports which exception it caught.
                self.assertEqual({catch.get("{http://schemas.microsoft.com/winfx/2006/xaml}TypeArguments")
                                  for catch in main.findall(".//{*}Catch")}, {"s:Exception"})
                raised, separated = main.findall(".//{*}ValidateDataTable")
                self.assertEqual((raised.get("ThrowOnInvalid"), separated.get("ThrowOnInvalid")), (None, "False"))

    def test_template_uses_only_the_standalone_activities_package(self):
        for platform in ("Windows", "Portable"):
            with self.subTest(platform=platform):
                project = check.project(self.root, "Template", "net8.0", platform, "2.0.0-probe.1")
                manifest = json.loads((project / "project.json").read_text())
                self.assertEqual(manifest["dependencies"], {"M.Super.Activities": "[2.0.0-probe.1]"})
                path = project / manifest["main"]
                self.assertEqual(path.read_bytes(), check.BUILDING_BLOCKS["Template"].read_bytes())
                main = ET.parse(path)
                self.assertEqual([len(main.findall(f".//{{*}}{name}"))
                                  for name in ("RenderTemplate", "RenderTemplateFile", "ValidateTemplate")], [3, 1, 1])

    def test_only_standalone_pack_ignores_super_001(self):
        output = self.root / "output"
        for package in (*check.RUNTIME_PACKAGES, *check.FEATURES.values(), *check.PROVIDERS):
            (self.root / f"{package}.2.0.0.nupkg").touch()
        observer = self.root / "probe.dll"
        observer.touch()
        args = ["check.py", "--feed", str(self.root), "--version", "2.0.0", "--output", str(output),
                "--observer", str(observer)]
        standalone = {target: [] for target in check.TARGETS}
        others = {target: {kind: [] for kind in (*check.BUILDING_BLOCKS, "Scope", *check.FEATURES)} for target in check.TARGETS}
        for target in check.TARGETS:
            args.extend(["--target", target])

        def invoke(cli, config, folder, verb, *options):
            target = json.loads((folder / "project.json").read_text())["dotNetVersion"]
            if folder.name.startswith("SuperStandalone"):
                standalone[target].append((verb, options))
            else:
                self.assertNotIn("--ignored-rules", options)
                for kind, calls in others[target].items():
                    if folder.name.removeprefix(f"Super{kind}").startswith(("Windows", "Portable")):
                        calls.append((verb, options))
                main = ET.parse(folder / "Main.xaml") if (folder / "Main.xaml").exists() else None
                if folder.name.startswith("SuperDiagnostics"):
                    self.assertEqual(main.find(".//{*}SuperInitialize").get("AdditionalEvents"), "Lifecycle, Faults")
                    self.assertIsNotNone(main.find(".//{*}GetFlightRecorder"))
                    self.assertIsNotNone(main.find(".//{*}GetRunSummary"))
                    self.assertIsNotNone(main.find(".//{*}FlushFlightRecorder"))
                    self.assertIsNotNone(main.find(".//{*}SaveFailureSnapshot"))
                    level = main.find(".//{*}SetCaptureLevel")
                    self.assertEqual(level.get("Level"), "Errors")
                    self.assertIsNotNone(level.find(".//{*}ActivityAction/{*}WriteLine"))
                if folder.name.startswith("SuperHttp"):
                    self.assertEqual(main.find(".//{*}If").get("Condition"), "False")
                    token = main.find(".//{*}GetOAuthToken")
                    self.assertEqual(token.get("TokenEndpoint"), "https://example.invalid/oauth/token")
                    self.assertEqual(token.get("ClientSecret"), "[clientSecret]")
                    self.assertIsNotNone(main.find(".//{*}ClearTokenCache"))
                    graphql = main.find(".//{*}If/{*}If.Then/{*}Sequence/{*}SendGraphQLRequest")
                    self.assertEqual(graphql.get("Endpoint"), "https://example.invalid/graphql")
                    self.assertEqual(graphql.get("AccessToken"), "[accessToken]")
                    self.assertEqual(token.get("AccessToken"), graphql.get("AccessToken"))
                    self.assertEqual(graphql.get("DataJson"), "[data]")
                    for name in ("CreateJwt", "ValidateJwt", "SignAwsRequest", "VerifyWebhookSignature"):
                        self.assertIsNotNone(main.find(f".//{{*}}{name}"))
                if folder.name.startswith("SuperOpenTelemetry"):
                    self.assertEqual(main.find(".//{*}SuperInitialize").get("AdditionalEvents"), "Hierarchy, Faults")
                    span = main.find(".//{*}StartSpan")
                    self.assertEqual([step.tag.split("}")[1] for step in span], [
                        "StartSpan.Attributes", "WriteLine", "AddSpanAttributes", "AddSpanEvent", "RecordException",
                        "RecordMetric", "IncrementCounter"])
                    self.assertEqual(len(span.findall(".//{*}InArgument")), 3)
                if folder.name.startswith("SuperSiem"):
                    self.assertEqual(main.find(".//{*}SuperInitialize").get("AdditionalEvents"), "Lifecycle, Faults")
                    self.assertEqual(main.find(".//{*}SendSecurityEvent").get("EventName"), "AccessApproved")
                    self.assertIsNotNone(main.find(".//{*}TestSecuritySink"))
                    steps = main.find(".//{*}ForwardOrchestratorEvents/..")
                    self.assertEqual([step.tag.split("}")[1] for step in steps][-3:],
                                     ["ReadOrchestratorAuditEvents", "ReadJobEvents", "ForwardOrchestratorEvents"])
                if folder.name.startswith("SuperAudit"):
                    self.assertIsNotNone(main.find(".//{*}SuperInitialize"))
                    self.assertIsNotNone(main.find(".//{*}GetJobProvenance"))
                    self.assertEqual(main.find(".//{*}WriteAiAuditRecord").get("Outcome"), "Completed")
                    self.assertEqual(main.find(".//{*}SealEvidence.Outputs/{*}InArgument").text, "match")
                    self.assertEqual(main.find(".//{*}AttachEvidenceFile").get("Label"), "Report")
            if verb == "restore":
                restore_assets(folder, self.root, "2.0.0")
            if verb == "analyze":
                errors = check.PLACEMENT_ERRORS if folder.name.startswith("SuperPlacement") else ()
                if folder.name.startswith(("SuperMissing", "SuperStandalone")):
                    errors = ("Main.xaml",)
                return {"Findings": [{"Level": "Error", "ErrorCode": "SUPER-001", "FilePath": path} for path in errors]}
            if verb == "pack":
                self.assertFalse(folder.name.startswith(("SuperMissing", "SuperPlacement")))
                path = folder / "compiled.nupkg"
                with ZipFile(path, "w") as archive:
                    archive.write(folder / "project.json", "content/project.json")
                    archive.writestr(f"lib/{target}/{folder.name}.dll", b"fixture")
                return {"PackagePath": str(path), "MinimumRobotVersion": check.TARGETS[target]}

        with patch("sys.argv", args), patch("shutil.which", return_value="uip"):
            with patch.object(check, "invoke", side_effect=invoke), patch("builtins.print"):
                check.main()
        for target, calls in standalone.items():
            with self.subTest(target=target):
                for kind, normal in others[target].items():
                    self.assertEqual(normal, [("restore", ()), ("analyze", ()), ("pack", (output.resolve() / "packages",))], kind)
                self.assertEqual(calls, [("restore", ()), ("analyze", ()),
                                         ("pack", (output.resolve() / "packages", "--ignored-rules", "SUPER-001"))])

    def test_two_jobs_together_check_every_project(self):
        workflow = (check.ROOT / ".github/workflows/robot-compatibility.yml").read_text(encoding="utf-8")
        self.assertEqual(["core", "features"], [line.split()[-1] for line in workflow.splitlines()
                                                if line.strip().startswith("part: ")])
        for parts in ([], ["core"], ["features"]):
            with self.subTest(parts=parts):
                output = self.root / f"output-{len(parts)}-{'-'.join(parts)}"
                args = ["check.py", "--version", "2.0.0", "--feed", str(self.root), "--observer", __file__,
                        "--output", str(output), "--target", "net8.0", *(f"--part={part}" for part in parts)]
                kinds = []

                def project(_, kind, *__):
                    kinds.append(kind)
                    return output / kind

                with patch("sys.argv", args), patch("shutil.which", return_value="uip"), patch("builtins.print"), \
                     patch.multiple(check, project=project, invoke=MagicMock(return_value=MagicMock()),
                                    package_hashes=MagicMock(), observer_feed=MagicMock(), sources=MagicMock(),
                                    check_restore=MagicMock(), check_findings=MagicMock(), check_pack=MagicMock()):
                    check.main()
                core = ["Control", "Probe", "Missing", "Standalone", *check.BUILDING_BLOCKS, "Scope", "Evidence"]
                expected = {"": [*core, *check.FEATURES, "Placement"], "core": [*core, "Placement"],
                            "features": [*check.FEATURES]}["".join(parts)]
                self.assertEqual(expected, kinds)

    def test_restore_requires_local_portable_libraries_on_each_target(self):
        version = "2.0.0-probe.5"
        folder = check.project(self.root, "Probe", "net8.0", "Windows", version)
        for package in (check.SINK, check.EXTENSIONS, check.ACTIVITIES):
            (self.root / f"{package}.{version}.nupkg").write_bytes(b"fixture")
        for package in (check.CORE, check.ABSTRACTIONS):
            with self.assertRaises(FileNotFoundError) as missing:
                check.package_hashes(self.root, version)
            self.assertIn(package, missing.exception.filename)
            (self.root / f"{package}.{version}.nupkg").write_bytes(package.encode())
        hashes = check.package_hashes(self.root, version)
        with self.assertRaises(ValueError):
            check.check_restore(folder, "Probe", hashes)
        path = restore_assets(folder, self.root, version)
        check.check_restore(folder, "Probe", hashes)
        for kind in ("Control", *check.BUILDING_BLOCKS, "Inject", "Scope", *check.FEATURES):
            with self.assertRaises(ValueError):
                check.check_restore(folder, kind, hashes)
        original = path.read_text()
        for targets in (["net6.0", "net6.0/win-x64"], ["net8.0"], ["net8.0/win-x64"],
                        ["net8.0", "net6.0/win-x64"], ["net8.0", "net8.0/linux-x64"]):
            with self.subTest(targets=targets):
                assets = json.loads(original)
                assets["targets"] = {name: assets["targets"]["net8.0"] for name in targets}
                if "net8.0/linux-x64" in targets:
                    assets["project"]["runtimes"] = {"linux-x64": {}}
                if "net6.0" in targets:
                    assets["project"]["frameworks"] = {"net6.0": {}}
                path.write_text(json.dumps(assets))
                with self.assertRaisesRegex(ValueError, "target"):
                    check.check_restore(folder, "Probe", hashes)
        for package in (check.ABSTRACTIONS, check.CORE):
            for failure in ("missing", "stale", "runtime", "edge", "host"):
                with self.subTest(package=package, failure=failure):
                    assets = json.loads(original)
                    key = f"{package}/{version}"
                    target = assets["targets"]["net8.0/win-x64"]
                    if failure == "missing":
                        del assets["libraries"][key]
                    elif failure == "stale":
                        assets["libraries"][key]["sha512"] = "different"
                    elif failure == "runtime":
                        del target[key]["runtime"]
                    elif failure == "edge":
                        del target[f"{check.EXTENSIONS}/{version}"]["dependencies"][package]
                    else:
                        target[key]["dependencies"]["UiPath.Workflow"] = "1.0.0"
                    path.write_text(json.dumps(assets))
                    with self.assertRaises(ValueError):
                        check.check_restore(folder, "Probe", hashes)
        for dependencies in ({}, {check.ABSTRACTIONS: "1.0.0"}, {check.EXTENSIONS: version}):
            with self.subTest(dependencies=dependencies):
                assets = json.loads(original)
                assets["targets"]["net8.0"][f"{check.CORE}/{version}"]["dependencies"] = dependencies
                path.write_text(json.dumps(assets))
                with self.assertRaisesRegex(ValueError, "dependencies"):
                    check.check_restore(folder, "Probe", hashes)

    def test_placement_project_declares_fixtures_and_excludes_same_named_child(self):
        project = check.project(self.root, "Placement", "net8.0", "Portable", "2.0.0")
        manifest = json.loads((project / "project.json").read_text())
        entries = manifest["entryPoints"]
        self.assertEqual(manifest["main"], "First.xaml")
        self.assertEqual(manifest["dependencies"], {check.SINK: "[2.0.0]"})
        self.assertCountEqual([entry["filePath"] for entry in entries],
                              ["First.xaml", "Late.xaml", "Branch.xaml", "FlowStart.xaml",
                               "FlowDisconnected.xaml", "MachineEntry.xaml", "MachineLate.xaml"])
        self.assertEqual(len({entry["uniqueId"] for entry in entries}), len(entries))
        for entry in entries:
            path = entry["filePath"]
            self.assertEqual((project / path).read_bytes(), (check.FIXTURES / path).read_bytes())
        child = ET.parse(project / "Sub/Late.xaml")
        self.assertEqual(child.getroot().get("{http://schemas.microsoft.com/winfx/2006/xaml}Class"), "Sub_Late")
        case, = manifest["designOptions"]["fileInfoCollection"]
        self.assertEqual(case["fileName"], "Tests/Late.xaml")
        self.assertTrue((project / case["fileName"]).is_file())

    def test_analyzer_success_flag_is_insufficient(self):
        data = {"Success": True, "Findings": [{"Level": "Error", "ErrorCode": "SUPER-001", "FilePath": "Main.xaml"}]}
        check.check_findings(data, self.root, ["Main.xaml"])
        with self.assertRaises(RuntimeError):
            check.check_findings(data, self.root, [])
        data["Findings"].append({"Level": "Critical", "ErrorCode": "OTHER"})
        with self.assertRaises(RuntimeError):
            check.check_findings(data, self.root, ["Main.xaml"])
        with self.assertRaises(RuntimeError):
            check.check_findings({"Findings": []}, self.root, ["Main.xaml"])

    def test_placement_findings_require_exact_paths_levels_and_counts(self):
        for folder in ("/tmp/Project", r"C:\work\Project"):
            with self.subTest(folder=folder):
                errors = [{"Level": "Error", "ErrorCode": "SUPER-001", "FilePath": path}
                          for path in (f"{folder}/Branch.xaml", "MachineLate.xaml", "Tests/Late.xaml",
                                       "FlowDisconnected.xaml", f"{folder}\\Late.xaml")]
                warning = {"Level": "Warning", "ErrorCode": "ST-MRD-002"}
                check.check_findings({"Findings": [warning, *errors]}, folder, check.PLACEMENT_ERRORS)
                for bad in (errors[:-1], errors + [errors[-1]], errors + [dict(errors[-1], Level="Warning")],
                            errors[:-1] + [dict(errors[-1], FilePath=f"{folder}/Sub/Late.xaml")],
                            errors[:-1] + [dict(errors[-1], FilePath="First.xaml")],
                            errors[:-1] + [dict(errors[-1], Level="Critical")],
                            errors[:-1] + [dict(errors[-1], ErrorCode="OTHER")]):
                    with self.subTest(findings=bad), self.assertRaises(RuntimeError):
                        check.check_findings({"Findings": bad}, folder, check.PLACEMENT_ERRORS)

    def test_pack_checks_target_manifest_and_workflow(self):
        folder = check.project(self.root, "Probe", "net8.0", "Windows", "2.0.0")
        path = self.root / "fixture.nupkg"
        data = {"PackagePath": str(path), "MinimumRobotVersion": "24.10"}
        for deps, tfm in (({}, "net8.0"), ({check.SINK: "[2.0.0]"}, "net10.0")):
            with ZipFile(path, "w") as archive:
                archive.writestr("content/project.json", json.dumps({"dependencies": deps}))
                archive.writestr(f"lib/{tfm}/{folder.name}.dll", b"fixture")
            with self.assertRaises(RuntimeError):
                check.check_pack(data, folder, "net8.0")
        with ZipFile(path, "w") as archive:
            archive.write(folder / "project.json", "content/project.json")
            archive.writestr(f"lib/net8.0-windows/{folder.name}.dll", b"fixture")
        check.check_pack(data, folder, "net8.0")
        with self.assertRaises(RuntimeError):
            check.check_pack(data, folder, "net10.0")
