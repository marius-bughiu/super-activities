"""Check notice generation and release verification with a miniature restored graph."""

from contextlib import redirect_stdout
from io import StringIO
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from zipfile import ZipFile

from notices import APPINSIGHTS_TOOLS, BUNDLED, CORVUS_VERSION, NOTICES, SIEM_TOOLS, check, dependencies, license_row, verify_archive


class NoticeTests(unittest.TestCase):
    def setUp(self):
        folder = TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.cache = self.root / "NuGet packages"
        self.src = self.root / "src/Super.Example"
        self.notice = self.src / NOTICES
        self.manifest("Api", '<license type="expression">MIT OR Apache-2.0</license>')
        self.manifest("Shared", '<licenseUrl>https://example.test/terms</licenseUrl>')
        public = {"target": "Package"}
        private = {"target": "Package", "suppressParent": "All"}
        self.refs = {"Api": public, "Host": private, "Tool": private}
        self.graph = {
            "Api/1.0.0": self.node("shared", "BuildOnly"),
            "BuildOnly/1.0.0": {"type": "package", "build": {"tool.props": {}}},
            "Host/1.0.0": self.node("HostOnly", "Shared"),
            "HostOnly/1.0.0": self.node(),
            "Tool/1.0.0": self.node(),
            "Shared/1.0.0": self.node(),
            "M.Super.Other/1.0.0": {"type": "project", "dependencies": {"OtherOnly": "1.0.0"}},
            "OtherOnly/1.0.0": self.node(),
        }
        self.assets = {
            "packageFolders": {str(self.cache): {}},
            "project": {
                "restore": {"projectName": "M.Super.Example"},
                "frameworks": {"net6.0": {"dependencies": self.refs}},
            },
            "targets": {"net6.0": self.graph},
        }
        self.save(self.src, self.assets)

    @staticmethod
    def node(*children):
        return {"type": "package", "runtime": {"lib/library.dll": {}},
                "dependencies": {child: "1.0.0" for child in children}}

    @staticmethod
    def save(project, assets):
        (project / "obj").mkdir(parents=True, exist_ok=True)
        (project / (project.name + ".csproj")).touch()
        (project / "obj/project.assets.json").write_text(json.dumps(assets))

    def manifest(self, name, license_xml):
        folder = self.cache / name.lower() / "1.0.0"
        folder.mkdir(parents=True, exist_ok=True)
        (folder / (name.lower() + ".nuspec")).write_text(
            f'<package xmlns="urn:nuget"><metadata><id>{name}</id><version>1.0.0</version>'
            f'<authors>Example</authors>{license_xml}</metadata></package>')

    def verify(self, **args):
        with redirect_stdout(StringIO()):
            check(self.root, **args)

    def test_only_public_runtime_closure_with_shared_transitive(self):
        self.verify(write=True)
        original = self.notice.read_bytes()
        rows = [row for row in original.decode().splitlines() if " | 1.0.0 | " in row]
        self.assertEqual(["Api | 1.0.0 | MIT OR Apache-2.0 | Example",
                          "Shared | 1.0.0 | https://example.test/terms | Example"], rows)
        self.assets["targets"]["net6.0"] = dict(reversed(self.graph.items()))
        self.save(self.src, self.assets)
        self.verify(write=True)
        self.assertEqual(original, self.notice.read_bytes())

    def test_assets_and_private_edges_are_filtered_per_reference(self):
        self.refs["Api"]["include"] = "Build, Compile"
        self.assertEqual((set(), []), dependencies(self.assets))
        self.refs["Api"]["include"] = "Compile, Runtime"
        self.refs["Api"]["suppressParent"] = "Runtime, Build"
        self.assertEqual((set(), []), dependencies(self.assets))
        self.save(self.src, self.assets)
        self.verify(write=True)
        self.assertIn("No third-party", self.notice.read_text())

    def test_missing_and_stale_notices_fail_until_regenerated(self):
        with self.assertRaisesRegex(ValueError, "--write"):
            self.verify()
        self.verify(write=True)
        self.manifest("Api", '<license type="file">COPYING</license>')
        with self.assertRaisesRegex(ValueError, "--write"):
            self.verify()
        self.verify(write=True)
        self.assertIn("COPYING in the dependency package", self.notice.read_text())
        self.verify()

    def test_notices_of_embedded_data_follow_the_packages(self):
        self.verify(write=True)
        packages = self.notice.read_text()
        self.src.joinpath(BUNDLED).write_text("Example data\nLicense: MPL-2.0\n")
        with self.assertRaisesRegex(ValueError, "--write"):
            self.verify()
        self.verify(write=True)
        self.assertEqual(packages + "\nExample data\nLicense: MPL-2.0\n", self.notice.read_text())

    def test_bundled_project_outputs_are_first_party_and_need_no_third_party_license_rows(self):
        cli = self.src.with_name("Super.Cli")
        self.save(cli, {
            "project": {"restore": {"projectName": "M.Super.Cli"}, "frameworks": {"net10.0": {}}},
            "targets": {"net10.0": {
                "M.Super.Extensions.Core/1.0.0": {"type": "project",
                    "dependencies": {"M.Super.Extensions.Abstractions": "1.0.0"}},
                "M.Super.Extensions.Abstractions/1.0.0": {"type": "project"}}}})
        self.verify(write=True)
        notice = (cli / NOTICES).read_bytes()
        self.assertIn(b"No third-party NuGet runtime dependencies were resolved for net10.0", notice)
        with ZipFile(self.root / "Tool.nupkg", "w") as archive:
            archive.writestr("Tool.nuspec", '<package><metadata><id>M.Super.Cli</id></metadata></package>')
            archive.writestr(NOTICES, notice)
            for name in ("Super.Cli", "Super.Extensions.Core", "Super.Extensions.Abstractions"):
                archive.writestr(f"tools/net10.0/any/{name}.dll", "test")
        self.verify(packages=self.root)
        with ZipFile(self.root / "Tool.nupkg", "a") as archive:
            archive.writestr("tools/net10.0/any/Some.Library.dll", "test")
        with self.assertRaisesRegex(ValueError, "some.library"):
            self.verify(packages=self.root)

    def test_a_tool_carries_the_licenses_and_notices_of_its_libraries(self):
        (self.src / "Super.Example.csproj").write_text("<Project><PackAsTool>true</PackAsTool></Project>")
        self.manifest("Api", '<license type="expression">MIT</license>')
        api, shared = (self.cache / name / "1.0.0" for name in ("api", "shared"))
        shared.joinpath("LICENSE.TXT").write_bytes("\ufeffTerms of Shared  \r\nUse it.\r\n".encode())
        for folder in (api, shared):
            folder.joinpath("THIRD-PARTY-NOTICES.TXT").write_text("Notice for both\n")
        shared.joinpath("README.md").write_text("Not a license")
        permission = "The above notice shall be included in all copies or\nsubstantial portions of the Software.\n"
        for text in ("", "Api\n", permission, "Api.Other\n" + permission):
            with self.subTest(text=text), self.assertRaisesRegex(ValueError, "Api/1.0.0 has no license file.*MIT"):
                self.src.joinpath(BUNDLED).write_text(text)
                self.verify(write=True)
        self.src.joinpath(BUNDLED).write_text("Api\nCopyright Example\n" + permission)
        self.verify(write=True)
        text = self.notice.read_text()
        self.assertIn("Copyright Example", text)
        self.assertIn("LICENSE.TXT of Shared 1.0.0\n" + "=" * 80 + "\n\nTerms of Shared\nUse it.\n", text)
        self.assertIn("THIRD-PARTY-NOTICES.TXT of Api 1.0.0\nTHIRD-PARTY-NOTICES.TXT of Shared 1.0.0\n", text)
        self.assertEqual(1, text.count("Notice for both"))
        self.assertNotIn("Not a license", text)
        self.assertNotIn("consumer", text)
        self.verify()

        shared.joinpath("LICENSE.TXT").write_text("New terms")
        with self.assertRaisesRegex(ValueError, "--write"):
            self.verify()

    def test_wrong_identity_and_missing_license_fail(self):
        self.manifest("Api", "")
        with self.assertRaisesRegex(ValueError, "Missing license"):
            self.verify(write=True)
        self.manifest("Api", '<license type="bad">terms</license>')
        with self.assertRaisesRegex(ValueError, "Invalid license"):
            self.verify(write=True)
        path = self.cache / "api/1.0.0/api.nuspec"
        path.write_text(path.read_text().replace("1.0.0", "2.0.0"))
        with self.assertRaisesRegex(ValueError, "identity"):
            self.verify(write=True)
        with self.assertRaises(FileNotFoundError):
            license_row("Missing/1.0.0", [self.cache])

    def verify_activity_dependencies(self, feature, runtime, declared, extra=None, *, exclude_runtime=None, missing=None):
        project = f"M.Super.{feature}.Activities"
        path = self.root / f"{feature}.nupkg"
        projects = {"m.super.extensions": (set(), b"extensions"), "m.super.extensions.abstractions": (set(), b""),
                    "m.super.json.activities": (set(), b"json"), "m.super.messaging.activities": (set(), b"messaging"),
                    project.lower(): ({name.lower() for name in runtime}, b"notices")}
        deps = "".join(f'<dependency id="{name}" exclude="Runtime"/>' if name == exclude_runtime
                       else f'<dependency id="{name}"/>' for name in sorted(declared))
        with ZipFile(path, "w") as archive:
            archive.writestr(f"{feature}.nuspec", f'<package xmlns="urn:test"><metadata><id>{project}</id>'
                             f'<dependencies><group>{deps}</group></dependencies></metadata></package>')
            archive.writestr(NOTICES, "notices")
            archive.writestr(f"lib/net6.0/Super.{feature}.Activities.dll", b"test")
            for tool in {"Siem": SIEM_TOOLS, "AppInsights": APPINSIGHTS_TOOLS}.get(feature, ()):
                if tool != missing:
                    archive.writestr(tool, b"test")
            if extra:
                archive.writestr(f"lib/net6.0/{extra}.dll", b"test")
        verify_archive(path, projects)

    def test_audit_ships_only_its_assembly_and_declares_pkcs_as_a_dependency(self):
        runtime = {"System.Activities.ViewModels", "System.Security.Cryptography.Pkcs", "System.Text.Json"}

        def verify(dependencies, extra=None):
            self.verify_activity_dependencies("Audit", runtime, dependencies | {"M.Super.Extensions"}, extra)

        verify(runtime)
        with self.assertRaisesRegex(ValueError, "dependency mismatch"):
            verify(runtime - {"System.Security.Cryptography.Pkcs"})
        for extra in ("System.Security.Cryptography.Pkcs", "Super.Extensions"):
            with self.subTest(extra=extra), self.assertRaisesRegex(ValueError, "only its activity assembly"):
                verify(runtime, extra)

    def test_calendar_has_two_libraries_and_no_other_super_package(self):
        runtime = {"System.Activities.ViewModels", "Cronos", "TimeZoneConverter"}

        def verify(dependencies, extra=None):
            self.verify_activity_dependencies("Calendar", runtime, dependencies, extra)

        verify(runtime)
        for missing in runtime:
            with self.subTest(missing=missing), self.assertRaisesRegex(ValueError, "Calendar dependency"):
                verify(runtime - {missing})
        for extra in ("M.Super.Extensions", "Nager.Date", "UiPath.Workflow.Runtime"):
            with self.subTest(extra=extra), self.assertRaisesRegex(ValueError, "Calendar dependency"):
                verify(runtime | {extra})
        for dll in ("Cronos", "TimeZoneConverter"):
            with self.subTest(dll=dll), self.assertRaisesRegex(ValueError, "only its activity assembly"):
                verify(runtime, dll)

    def test_guardrails_references_extensions_and_parsers_without_a_schema_library(self):
        runtime = {"System.Activities.ViewModels", "System.Text.Json", "Markdig", "AngleSharp"}
        approved = runtime | {"M.Super.Extensions"}

        def verify(dependencies, extra=None):
            self.verify_activity_dependencies("Guardrails", runtime, dependencies, extra)

        verify(approved)
        for missing in ("M.Super.Extensions", "AngleSharp", "Markdig"):
            with self.subTest(missing=missing), self.assertRaisesRegex(ValueError, "Guardrails dependency"):
                verify(approved - {missing})
        for extra in ("M.Super.Json.Activities", "JsonSchema.Net", "Corvus.Text.Json", "Newtonsoft.Json.Schema"):
            with self.subTest(extra=extra), self.assertRaisesRegex(ValueError, "Guardrails dependency"):
                verify(approved | {extra})
        for dll in ("AngleSharp", "Corvus.Text.Json"):
            with self.subTest(dll=dll), self.assertRaisesRegex(ValueError, "only its activity assembly"):
                verify(approved, dll)

    def test_config_uses_both_siblings_and_yaml_without_bundling_a_schema_evaluator(self):
        runtime = {"System.Activities.ViewModels", "System.Text.Json", "YamlDotNet"}
        approved = runtime | {"M.Super.Extensions", "M.Super.Json.Activities"}

        def verify(dependencies, extra=None):
            self.verify_activity_dependencies("Config", runtime, dependencies, extra)

        verify(approved)
        for missing in approved:
            with self.subTest(missing=missing), self.assertRaisesRegex(ValueError, "Config dependency"):
                verify(approved - {missing})
        with self.assertRaisesRegex(ValueError, "Config dependency"):
            self.verify_activity_dependencies("Config", runtime, approved, exclude_runtime="M.Super.Json.Activities")
        for extra in ("Corvus.Text.Json", "JsonSchema.Net", "UiPath.Workflow.Runtime"):
            with self.subTest(extra=extra), self.assertRaisesRegex(ValueError, "Config dependency"):
                verify(approved | {extra})
        for dll in ("YamlDotNet", "Super.Json.Activities", "Corvus.Text.Json"):
            with self.subTest(dll=dll), self.assertRaisesRegex(ValueError, "only its activity assembly"):
                verify(approved, dll)

    def test_testing_uses_both_siblings_without_the_recorder_or_a_schema_evaluator(self):
        runtime = {"System.Activities.ViewModels", "System.Text.Json"}
        approved = runtime | {"M.Super.Extensions", "M.Super.Json.Activities"}
        self.verify_activity_dependencies("Testing", runtime, approved)
        for extra in ("M.Super.Diagnostics.Activities", "UiPath.Testing.Activities", "Corvus.Text.Json"):
            with self.subTest(extra=extra), self.assertRaisesRegex(ValueError, "Testing dependency"):
                self.verify_activity_dependencies("Testing", runtime, approved | {extra})

    def test_diagnostics_depends_on_extensions_without_bundling_other_exporters(self):
        self.verify_observer("Diagnostics")

    def test_siem_depends_on_extensions_without_bundling_other_exporters(self):
        self.verify_observer("Siem")

    def test_siem_ships_the_tools_of_its_destinations(self):
        runtime = {"System.Activities.ViewModels", "System.Text.Json"}
        folder = Path(__file__).parents[2] / "src/Super.Siem.Activities"
        self.assertEqual({path.relative_to(folder).as_posix() for path in folder.glob("tools/**/*") if path.is_file()}, set(SIEM_TOOLS))
        for tool in SIEM_TOOLS:
            with self.subTest(tool=tool), self.assertRaisesRegex(ValueError, f"must contain {tool}"):
                self.verify_activity_dependencies("Siem", runtime, runtime | {"M.Super.Extensions"}, missing=tool)

    def test_app_insights_ships_the_azure_template_and_its_queries(self):
        runtime = {"Azure.Identity"}
        self.assertTrue({f"tools/azure-monitor/{name}" for name in ("main.bicep", "workbook.json", "functions/SuperRuns.kql", "alerts/FailedJobs.kql")}
                        <= set(APPINSIGHTS_TOOLS))
        self.verify_activity_dependencies("AppInsights", runtime, runtime | {"M.Super.Extensions"})
        for tool in APPINSIGHTS_TOOLS:
            with self.subTest(tool=tool), self.assertRaisesRegex(ValueError, f"must contain {tool}"):
                self.verify_activity_dependencies("AppInsights", runtime, runtime | {"M.Super.Extensions"}, missing=tool)

    def verify_observer(self, feature):
        runtime = {"System.Activities.ViewModels", "System.Text.Json"}
        approved = runtime | {"M.Super.Extensions"}

        def verify(dependencies, extra=None):
            self.verify_activity_dependencies(feature, runtime, dependencies, extra)

        verify(approved)
        for missing in approved:
            with self.subTest(missing=missing), self.assertRaisesRegex(ValueError, f"{feature} dependency"):
                verify(approved - {missing})
        with self.assertRaisesRegex(ValueError, f"{feature} dependency"):
            self.verify_activity_dependencies(feature, runtime, approved, exclude_runtime="M.Super.Extensions")
        for extra in ("M.Super.AppInsights.Activities", "UiPath.Workflow.Runtime"):
            with self.subTest(extra=extra), self.assertRaisesRegex(ValueError, f"{feature} dependency"):
                verify(approved | {extra})
        with self.assertRaisesRegex(ValueError, "only its activity assembly"):
            verify(approved, "Super.Extensions")

    def test_governance_depends_on_extensions_without_bundling_other_exporters(self):
        self.verify_observer("Governance")

    def test_coding_agents_depends_on_extensions_without_bundling_other_exporters(self):
        self.verify_observer("CodingAgents")

    def test_http_references_extensions_and_protected_data_without_bundling_webapi(self):
        protected_data = "System.Security.Cryptography.ProtectedData"
        runtime = {"System.Activities.ViewModels", "System.Text.Json", protected_data}
        approved = runtime | {"M.Super.Extensions"}

        def verify(dependencies, extra=None, **options):
            self.verify_activity_dependencies("Http", runtime, dependencies, extra, **options)

        verify(approved)
        for missing in approved:
            with self.subTest(missing=missing), self.assertRaisesRegex(ValueError, "Http dependency"):
                verify(approved - {missing})
            with self.subTest(excluded=missing), self.assertRaisesRegex(ValueError, "Http dependency"):
                verify(approved, exclude_runtime=missing)
        for extra in ("UiPath.WebAPI.Activities", "UiPath.Workflow.Runtime", "M.Super.Extensions.Core"):
            with self.subTest(extra=extra), self.assertRaisesRegex(ValueError, "Http dependency"):
                verify(approved | {extra})
        for dll in ("Super.Extensions", protected_data):
            with self.subTest(dll=dll), self.assertRaisesRegex(ValueError, "only its activity assembly"):
                verify(approved, dll)

    def test_data_protection_works_without_the_extensions_package(self):
        runtime = {"System.Activities.ViewModels"}
        approved = runtime | {"M.Super.Extensions.Abstractions"}

        def verify(dependencies, extra=None):
            self.verify_activity_dependencies("DataProtection", runtime, dependencies, extra)

        verify(approved)
        for changed in (approved - runtime, runtime, approved | {"M.Super.Extensions"},
                        approved | {"BouncyCastle.Cryptography"}, approved | {"UiPath.Workflow.Runtime"}):
            with self.subTest(changed=changed), self.assertRaisesRegex(ValueError, "DataProtection dependency"):
                verify(changed)
        with self.assertRaisesRegex(ValueError, "only its activity assembly"):
            verify(approved, "Super.Extensions.Abstractions")

    def test_coordination_adds_only_the_redis_client(self):
        approved = {"System.Activities.ViewModels", "StackExchange.Redis"}

        def verify(dependencies, extra=None, **options):
            self.verify_activity_dependencies("Coordination", approved, dependencies, extra, **options)

        verify(approved)
        for missing in approved:
            with self.subTest(missing=missing), self.assertRaisesRegex(ValueError, "Coordination dependency"):
                verify(approved - {missing})
            with self.subTest(excluded=missing), self.assertRaisesRegex(ValueError, "Coordination dependency"):
                verify(approved, exclude_runtime=missing)
        for extra in ("Microsoft.Data.SqlClient", "Npgsql", "Azure.Storage.Blobs", "DistributedLock.Core", "M.Super.Extensions"):
            with self.subTest(extra=extra), self.assertRaisesRegex(ValueError, "Coordination dependency"):
                verify(approved | {extra})
        with self.assertRaisesRegex(ValueError, "only its activity assembly"):
            verify(approved, "StackExchange.Redis")

    def test_data_uses_managed_libraries_only(self):
        approved = {"System.Activities.ViewModels", "Newtonsoft.Json", "Snappier", "YamlDotNet", "ZstdSharp.Port"}
        self.verify_activity_dependencies("Data", approved, approved)
        for extra in ("M.Super.Json.Activities", "ParquetSharp", "Parquet.Net", "IronCompress", "Apache.Avro"):
            with self.subTest(extra=extra), self.assertRaisesRegex(ValueError, "Data dependency"):
                self.verify_activity_dependencies("Data", approved, approved | {extra})
        with self.assertRaisesRegex(ValueError, "Data dependency"):
            self.verify_activity_dependencies("Data", approved, approved - {"Snappier"})

    def test_secops_depends_on_the_designer_library_only(self):
        approved = {"System.Activities.ViewModels"}
        self.verify_activity_dependencies("SecOps", approved, approved)
        for extra in ("M.Super.Extensions", "M.Super.Json.Activities", "System.Text.Json", "Nager.PublicSuffix"):
            with self.subTest(extra=extra), self.assertRaisesRegex(ValueError, "SecOps dependency"):
                self.verify_activity_dependencies("SecOps", approved, approved | {extra})
        with self.assertRaisesRegex(ValueError, "only its activity assembly"):
            self.verify_activity_dependencies("SecOps", approved, approved, "Super.Json.Activities")

    def test_opentelemetry_depends_on_extensions_and_the_designer_library_only(self):
        designer = {"System.Activities.ViewModels"}
        approved = {"M.Super.Extensions"} | designer

        def verify(dependencies, extra=None):
            self.verify_activity_dependencies("OpenTelemetry", designer, dependencies, extra)

        verify(approved)
        with self.assertRaisesRegex(ValueError, "OpenTelemetry dependency"):
            verify(designer)
        for extra in ("OpenTelemetry", "OpenTelemetry.Exporter.OpenTelemetryProtocol", "Google.Protobuf",
                      "System.Diagnostics.DiagnosticSource"):
            with self.subTest(extra=extra), self.assertRaisesRegex(ValueError, "OpenTelemetry dependency"):
                verify(approved | {extra})
        with self.assertRaisesRegex(ValueError, "only its activity assembly"):
            verify(approved, "System.Diagnostics.DiagnosticSource")

    def test_messaging_providers_reference_the_core_and_one_client_only(self):
        for provider, client, *support in (("Kafka", "Confluent.Kafka"), ("RabbitMQ", "RabbitMQ.Client"),
                                           ("ServiceBus", "Azure.Messaging.ServiceBus", "Azure.Core")):
            feature = "Messaging." + provider
            runtime = {"System.Activities.ViewModels", client, *support}
            approved = runtime | {"M.Super.Messaging.Activities"}
            with self.subTest(provider=provider):
                self.verify_activity_dependencies(feature, runtime, approved)
                for missing in approved:
                    with self.assertRaisesRegex(ValueError, f"{feature} dependency"):
                        self.verify_activity_dependencies(feature, runtime, approved - {missing})
                for extra in ("M.Super.Extensions", "librdkafka.redist", "UiPath.Workflow.Runtime"):
                    with self.assertRaisesRegex(ValueError, f"{feature} dependency"):
                        self.verify_activity_dependencies(feature, runtime, approved | {extra})
                for dll in ("Super.Messaging.Activities", client):
                    with self.assertRaisesRegex(ValueError, "only its activity assembly"):
                        self.verify_activity_dependencies(feature, runtime, approved, dll)

        core = {"System.Activities.ViewModels", "Newtonsoft.Json"}
        self.verify_activity_dependencies("Messaging", core, core)
        for extra in ("M.Super.Extensions", "Confluent.Kafka"):
            with self.subTest(extra=extra), self.assertRaisesRegex(ValueError, "Messaging dependency"):
                self.verify_activity_dependencies("Messaging", core, core | {extra})

    def test_native_libraries_that_a_package_does_not_credit_are_listed(self):
        self.manifest("librdkafka.redist", "<licenseUrl>https://example.test/kafka</licenseUrl>")
        self.graph["Shared/1.0.0"]["dependencies"]["librdkafka.redist"] = "1.0.0"
        self.graph["librdkafka.redist/1.0.0"] = {"type": "package", "runtimeTargets": {"runtimes/win-x64/native/a.dll": {}}}
        self.save(self.src, self.assets)
        self.verify(write=True)
        text = self.notice.read_text()
        self.assertIn("librdkafka.redist | 1.0.0 | https://example.test/kafka | Example", text)
        for library in ("OpenSSL | Apache-2.0", "curl | curl", "zlib | Zlib", "Zstandard | BSD-3-Clause",
                        "Visual C++ runtime (Windows files only)"):
            self.assertIn("\n" + library, text)

    def test_schema_package_pins_the_evaluator_and_uses_newtonsoft_for_tokens(self):
        project = "M.Super.Json.Activities"
        path = self.root / "Json.nupkg"

        def verify(pins, extra_dll=None):
            projects = {project.lower(): ({name.lower() for name in pins}, b"notices")}
            deps = "".join(f'<dependency id="{name}" version="{version}"/>' for name, version in pins.items())
            with ZipFile(path, "w") as archive:
                archive.writestr("Json.nuspec", f'<package xmlns="urn:test"><metadata><id>{project}</id>'
                                 f'<dependencies><group>{deps}</group></dependencies></metadata></package>')
                archive.writestr(NOTICES, "notices")
                archive.writestr("lib/net6.0/Super.Json.Activities.dll", b"test")
                if extra_dll:
                    archive.writestr(f"lib/net6.0/{extra_dll}", b"test")
            verify_archive(path, projects)

        exact = {"Corvus.Text.Json": f"[{CORVUS_VERSION}]", "Newtonsoft.Json": "13.0.3"}
        verify(exact)
        with self.assertRaisesRegex(ValueError, "only its activity assembly"):
            verify(exact, "JsonSchema.Net.dll")
        verify({**exact, "Corvus.Text.Json": f"[{CORVUS_VERSION}, {CORVUS_VERSION}]"})
        with self.assertRaisesRegex(ValueError, "must pin"):
            verify({"Newtonsoft.Json": "13.0.3"})
        for bad in (CORVUS_VERSION, f"[{CORVUS_VERSION}, )", f"[{CORVUS_VERSION}, 6.0.0)", "[6.0.0]"):
            with self.subTest(bad=bad), self.assertRaisesRegex(ValueError, "must pin"):
                verify({**exact, "Corvus.Text.Json": bad})
        with self.assertRaisesRegex(ValueError, "must ship Newtonsoft.Json"):
            verify({"Corvus.Text.Json": exact["Corvus.Text.Json"]})
        for package in ("JsonSchema.Net", "Newtonsoft.Json.Schema", "Corvus.Json.Validator"):
            with self.subTest(package=package), self.assertRaisesRegex(ValueError, "only the Corvus"):
                verify({**exact, package: "1.0.0"})

    def test_release_can_check_one_package_but_rejects_missing_or_changed_notice_and_edges(self):
        self.save(self.src.with_name("Super.Other"), {
            "project": {"restore": {"projectName": "M.Super.Other"}, "frameworks": {"net6.0": {}}},
            "targets": {"net6.0": {}}})
        self.verify(write=True)
        with self.assertRaisesRegex(ValueError, "No packages"):
            self.verify(packages=self.root)
        for notice, name in [(None, "Api"), (b"stale", "Api"), (self.notice.read_bytes(), "Wrong"),
                             (self.notice.read_bytes(), "Api")]:
            with ZipFile(self.root / "Example.nupkg", "w") as archive:
                archive.writestr("Example.nuspec", '<package xmlns="urn:test"><metadata><id>M.Super.Example</id>'
                                 f'<dependencies><group><dependency id="{name}" exclude="Build,Analyzers" />'
                                 '<dependency id="M.Super.Other"/></group></dependencies></metadata></package>')
                if notice is not None:
                    archive.writestr(NOTICES, notice)
            if name != "Api":
                with self.assertRaisesRegex(ValueError, "dependency mismatch"):
                    self.verify(packages=self.root)
            elif notice != self.notice.read_bytes():
                with self.assertRaisesRegex(ValueError, NOTICES):
                    self.verify(packages=self.root)
            else:
                self.verify(packages=self.root)


if __name__ == "__main__":
    unittest.main()
