"""Exercise the packed Studio documentation checks with deliberately broken packages."""

import json
from pathlib import Path
import runpy
import subprocess
import tempfile
import unittest
from xml.etree import ElementTree
from zipfile import ZipFile

import manifest


check = runpy.run_path(str(Path(__file__).with_name("check-docs.py")))["check"]
ROOT = Path(__file__).resolve().parents[2]


class GeneratorTests(unittest.TestCase):
    def test_activity_pages_use_literal_argument_defaults(self):
        project = ROOT / "src/Super.Activities"
        tool = ROOT / "tools/PackageDocs/bin/Release/net10.0/PackageDocs.dll"
        assembly = project / "bin/Release/net6.0/Super.Activities.dll"
        with tempfile.TemporaryDirectory() as temp:
            result = subprocess.run(["dotnet", tool, assembly, "M.Super.Activities",
                                     project / "Documentation", temp], text=True, capture_output=True)
            self.assertEqual(0, result.returncode, result.stderr)
            for name, lines in {
                "RetryWithBackoff": [
                    "`Body` | `ActivityAction` | Yes | `unset` |",
                    "`MaxAttempts` | `InArgument<Int32>` | No | `3` |",
                    "`InitialDelay` | `InArgument<TimeSpan>` | No | `00:00:01` |",
                    "`MaxDelay` | `InArgument<TimeSpan>` | No | `00:00:30` |",
                    "`Deadline` | `InArgument<TimeSpan>` | No | `00:00:00` |",
                    "`StopOnBusinessException` | `InArgument<Boolean>` | No | `True` |",
                    "`ContinueOnError` | `InArgument<Boolean>` | No | `False` |",
                ],
                # The page of a generic activity shows T instead of the registered default type.
                "PollUntil": [
                    "`Super.Activities.PollUntil<T>`",
                    "`Value` | `Activity<T>` | Yes | `unset` |",
                    "`Condition` | `Activity<Boolean>` | Yes | `unset` |",
                    "`Timeout` | `InArgument<TimeSpan>` | No | `00:01:00` |",
                    "`MaxDelay` | `InArgument<TimeSpan>` | No | `00:00:10` |",
                    "`ThrowOnTimeout` | `InArgument<Boolean>` | No | `True` |",
                    "`IncludeLastValue` | `InArgument<Boolean>` | No | `False` |",
                    "`Result` | `OutArgument<T>` | No | `unset` |",
                ],
                "ValidateArguments": [
                    "`Rules` | `Dictionary<string, InArgument<string>>` | Yes | `empty` |",
                    "`Culture` | `InArgument<string>` | No | `unset` |",
                    "`ThrowOnInvalid` | `InArgument<Boolean>` | No | `True` |",
                    "`IncludeRejectedValues` | `InArgument<Boolean>` | No | `False` |",
                    "`Errors` | `OutArgument<DataValidationError[]>` | No | `unset` |",
                ],
                "ValidateDataTable": [
                    "`DataTable` | `InArgument<DataTable>` | Yes | `unset` |",
                    "`AllowExtraColumns` | `InArgument<Boolean>` | No | `False` |",
                    "`ThrowOnInvalid` | `InArgument<Boolean>` | No | `True` |",
                    "`IncludeRejectedValues` | `InArgument<Boolean>` | No | `False` |",
                    "`ErrorRows` | `OutArgument<DataTable>` | No | `unset` |",
                ],
                "RenderTemplate": [
                    "`Template` | `InArgument<string>` | Yes | `unset` |",
                    "`Data` | `InArgument<Object>` | Yes | `unset` |",
                    "`EncodeHtml` | `InArgument<Boolean>` | No | `True` |",
                    "`Strict` | `InArgument<Boolean>` | No | `True` |",
                    "`Result` | `OutArgument<string>` | No | `unset` |",
                ],
                "RenderTemplateFile": [
                    "`TemplateFile` | `InArgument<string>` | Yes | `unset` |",
                ],
                "ValidateTemplate": [
                    "`Errors` | `OutArgument<TemplateError[]>` | No | `unset` |",
                ],
            }.items():
                page = (Path(temp) / f"activities/{name}.md").read_text(encoding="utf-8")
                for line in lines:
                    with self.subTest(page=name, line=line):
                        self.assertIn(line, page)

    def generate(self, example):
        project = ROOT / "src/Super.AppInsights.Activities"
        tool = ROOT / "tools/PackageDocs/bin/Release/net10.0/PackageDocs.dll"
        assembly = project / "bin/Release/net6.0/Super.AppInsights.Activities.dll"
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            (folder / "overview.md").write_text("Example")
            (folder / "activities").mkdir()
            (folder / "activities/TrackEvent.md").write_text(f"```xml\n{example}\n```")
            # The real package ID would also need the two telemetry pages.
            return subprocess.run(["dotnet", tool, assembly, "Example", folder, folder / "out"],
                                  text=True, capture_output=True)

    def test_examples_are_validated_as_steps_with_required_inputs(self):
        result = self.generate('<TrackEvent xmlns="clr-namespace:Super.AppInsights.Activities;'
                               'assembly=Super.AppInsights.Activities" />')
        self.assertNotEqual(0, result.returncode)
        self.assertIn("EventName", result.stderr)

    def test_example_can_declare_the_variables_of_its_step(self):
        def example(steps):
            return ('<Sequence xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"'
                    ' xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"'
                    ' xmlns:app="clr-namespace:Super.AppInsights.Activities;assembly=Super.AppInsights.Activities">'
                    '<Sequence.Variables><Variable x:TypeArguments="x:String" Name="order" /></Sequence.Variables>'
                    f'{steps}</Sequence>')

        step = '<app:TrackEvent EventName="[order]" />'
        result = self.generate(example(step))
        self.assertEqual(0, result.returncode, result.stderr)
        for steps, error in [("<app:TrackEvent />", "EventName"),
                             ('<app:TrackEvent EventName="[missing]" />', "missing"),
                             (step + step, "Expected Super.AppInsights.Activities.TrackEvent"),
                             ("<WriteLine />", "Expected Super.AppInsights.Activities.TrackEvent"),
                             ("", "Expected Super.AppInsights.Activities.TrackEvent")]:
            with self.subTest(steps=steps):
                result = self.generate(example(steps))
                self.assertNotEqual(0, result.returncode)
                self.assertIn(error, result.stderr)


class PackageDocsTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.src = Path(temp.name)
        self.package = self.src / "test.nupkg"
        self.activity = "Demo.Probe"
        self.assembly = "Super.AppInsights.Activities"
        self.pages = {
            "overview.md": "# Overview",
            "settings.md": "Enabled | `Super.Demo.Enabled`",
            "activities/Probe.md": f'```xml\n<Probe xmlns="clr-namespace:Demo;assembly={self.assembly}" />\n```',
            "telemetry-schema.md": "```kusto\ncustomEvents | count\n```",
            "troubleshooting.md": "# Troubleshooting",
        }

    def verify(self, *, extra_file=None, dependency=""):
        project = self.src / self.assembly
        (project / "Resources").mkdir(parents=True, exist_ok=True)
        empty = self.assembly == "Super.Empty"
        activities = [] if empty else [{"FullName": self.activity}]
        (project / "Resources/ActivitiesMetadata.json").write_text(json.dumps({"Activities": activities}))
        if not empty:
            (project / "Settings.cs").write_text("""
                public static class DemoSettingKeys {
                    public const string Category = "Super.Demo";
                    public const string Enabled = "Super.Demo.Enabled";
                }
                public static class Other { public const string Label = "Super.Demo.Unrelated"; }
            """)
        with ZipFile(self.package, "w") as archive:
            archive.writestr("test.nuspec", f'<package xmlns="urn:test"><metadata><id>M.{self.assembly}</id>'
                             f'<dependencies>{dependency}</dependencies></metadata></package>')
            for name, text in self.pages.items():
                archive.writestr("content/docs/" + name, text)
            if extra_file:
                archive.writestr(extra_file, "extra")
        check(self.package, self.src)

    def test_sink_with_all_pages(self):
        self.verify()

    def test_generic_activity_uses_its_plain_name_for_the_page_and_example(self):
        self.activity = "Demo.Probe`1"
        self.verify()
        self.pages["activities/Probe`1.md"] = self.pages.pop("activities/Probe.md")
        with self.assertRaisesRegex(ValueError, "Probe.md"):
            self.verify()

    def test_contract_library_is_standalone_without_studio_pages(self):
        assembly = "Super.Extensions.Abstractions"
        dll = f"lib/net6.0/{assembly}.dll"

        def verify(files, dependency=""):
            with ZipFile(self.package, "w") as archive:
                archive.writestr("test.nuspec", f'<package xmlns="urn:test"><metadata><id>M.{assembly}</id>'
                                 f'<dependencies><group>{dependency}</group></dependencies></metadata></package>')
                for name in files:
                    archive.writestr(name, "test")
            check(self.package, self.src)

        verify([dll])
        for files in [[], [dll, "lib/net6.0/UiPath.dll"], [dll, "content/docs/settings.md"],
                      [dll, "Resources/ActivitiesMetadata.json"]]:
            with self.subTest(files=files), self.assertRaises(ValueError):
                verify(files)
        with self.assertRaisesRegex(ValueError, "no dependencies"):
            verify([dll], '<dependency id="SomeRuntime" version="1.0.0" />')
        (self.src / assembly / "Resources").mkdir(parents=True)
        (self.src / assembly / "Resources/ActivitiesMetadata.json").write_text('{"Activities":[]}')
        with self.assertRaisesRegex(ValueError, "catalog"):
            verify([dll])

    def test_core_ships_one_portable_library_and_only_depends_on_abstractions(self):
        def verify(dependencies, extra=None):
            with ZipFile(self.package, "w") as archive:
                deps = "".join(f'<dependency id="{name}" version="1.0.0"/>' for name in dependencies)
                archive.writestr("test.nuspec", '<package xmlns="urn:test"><metadata><id>M.Super.Extensions.Core</id>'
                                 f'<dependencies><group>{deps}</group></dependencies></metadata></package>')
                archive.writestr("lib/net6.0/Super.Extensions.Core.dll", "test")
                if extra:
                    archive.writestr(extra, "test")
            check(self.package, self.src)

        contracts = "M.Super.Extensions.Abstractions"
        verify([contracts])
        for deps in [[], ["UiPath.Workflow"], [contracts, "UiPath.Workflow"], [contracts, contracts]]:
            with self.subTest(deps=deps), self.assertRaisesRegex(ValueError, "must depend"):
                verify(deps)
        for extra in ["lib/net6.0/UiPath.dll", "content/docs/overview.md", "Resources/ActivitiesMetadata.json"]:
            with self.subTest(extra=extra), self.assertRaises(ValueError):
                verify([contracts], extra)

    def test_cli_bundles_the_portable_libraries_without_studio_pages_or_nuget_dependencies(self):
        folder = "tools/net10.0/any/"

        def verify(*, kind="DotnetTool", command="super", entry="Super.Cli.dll", runner="dotnet",
                   extra=None, dependency="", missing=None):
            with ZipFile(self.package, "w") as archive:
                archive.writestr("test.nuspec", '<package xmlns="urn:test"><metadata><id>M.Super.Cli</id>'
                                 f'<packageTypes><packageType name="{kind}"/></packageTypes>'
                                 f'<dependencies>{dependency}</dependencies></metadata></package>')
                for name in ("Super.Cli.dll", "Super.Cli.deps.json", "Super.Cli.runtimeconfig.json",
                             "Super.Extensions.Core.dll", "Super.Extensions.Abstractions.dll",
                             *manifest.CLI_LIBRARIES):
                    if name != missing:
                        archive.writestr(folder + name, "test")
                archive.writestr(folder + "DotnetToolSettings.xml",
                                 f'<DotNetCliTool><Commands><Command Name="{command}" EntryPoint="{entry}" '
                                 f'Runner="{runner}" /></Commands></DotNetCliTool>')
                if extra:
                    archive.writestr(extra, "test")
            check(self.package, self.src)

        verify()
        for invalid in [{"kind": "Dependency"}, {"command": "other"}, {"entry": "Other.dll"},
                        {"runner": "other"}, {"extra": "content/docs/overview.md"},
                        {"extra": folder + "Host.dll"}, {"dependency": '<dependency id="SomeRuntime"/>'},
                        {"missing": "Super.Extensions.Core.dll"}, {"missing": "Super.Extensions.Abstractions.dll"},
                        {"missing": "NuGet.Packaging.dll"}, {"extra": folder + "NuGet.Protocol.dll"},
                        {"missing": "Super.Cli.dll"}, {"missing": "Super.Cli.deps.json"},
                        {"missing": "Super.Cli.runtimeconfig.json"}]:
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                verify(**invalid)

    def test_empty_package_still_needs_overview_and_settings(self):
        self.assembly = "Super.Empty"
        self.pages = {"overview.md": "# Standalone", "settings.md": "No settings."}
        self.verify()
        with self.assertRaisesRegex(ValueError, "OldSample"):
            self.verify(extra_file="content/docs/activities/OldSample.md")

    def test_missing_and_empty_pages(self):
        for path, body in list(self.pages.items()):
            with self.subTest(path=path):
                del self.pages[path]
                with self.assertRaisesRegex(ValueError, path):
                    self.verify()
                self.pages[path] = "  \n"
                with self.assertRaisesRegex(ValueError, "Empty"):
                    self.verify()
                self.pages[path] = body

    def test_missing_and_unknown_setting(self):
        for text in ["Enabled", "`Super.Demo.Enabled` and `Super.Demo.Gone`"]:
            self.pages["settings.md"] = text
            with self.subTest(text=text), self.assertRaisesRegex(ValueError, "settings.md"):
                self.verify()

    def test_missing_malformed_or_wrong_xaml(self):
        for xml in ["No example", "```xml\n<Probe>\n```", "```xml\n<Other />\n```"]:
            self.pages["activities/Probe.md"] = xml
            with self.subTest(xml=xml), self.assertRaises((ValueError, ElementTree.ParseError)):
                self.verify()

    def test_example_can_declare_the_variables_of_its_step(self):
        def example(steps):
            return ('```xml\n<Sequence xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"'
                    f' xmlns:demo="clr-namespace:Demo;assembly={self.assembly}">\n'
                    f'<Sequence.Variables />{steps}\n</Sequence>\n```')

        self.pages["activities/Probe.md"] = example("<demo:Probe />")
        self.verify()
        for steps in ["", "<demo:Other />", "<demo:Probe /><demo:Probe />", "<Sequence><demo:Probe /></Sequence>"]:
            self.pages["activities/Probe.md"] = example(steps)
            with self.subTest(steps=steps), self.assertRaisesRegex(ValueError, "Expected XAML"):
                self.verify()

    def test_generator_cannot_ship_as_a_file_or_dependency(self):
        with self.assertRaisesRegex(ValueError, "PackageDocs"):
            self.verify(extra_file="lib/net6.0/PackageDocs.dll")
        with self.assertRaisesRegex(ValueError, "PackageDocs"):
            self.verify(dependency='<group><dependency id="PackageDocs" version="1.0.0" /></group>')


if __name__ == "__main__":
    unittest.main()
