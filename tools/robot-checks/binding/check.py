"""Compare telemetry library binding in standalone and preloaded workflow hosts."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
SUPER = HERE.parents[2] / "src/Super.OpenTelemetry.Activities"
TARGETS = {"net6.0": 6, "net8.0": 8, "net10.0": 10}
# Each tuple pins a candidate package, its version and the DiagnosticSource
# assembly major observed in this experiment. Keep these out of the solution.
CANDIDATES = {
    "client": ("Microsoft.ApplicationInsights", "3.2.0", 10),
    "logs": ("Azure.Monitor.OpenTelemetry.Exporter", "1.10.0", 10),
    "otlp": ("OpenTelemetry.Exporter.OpenTelemetryProtocol", "1.22.0", 11),
    # The official MCP client. See docs/mcp-client.md.
    "mcp": ("ModelContextProtocol.Core", "2.5.0", 11),
    # Super's exporter from this checkout needs only the host API. Each runtime supplies its own DiagnosticSource.
    "super": ("UiPath.Activities.Api", "24.10.1", None),
}


def build(root, name, targets):
    folder = root / name
    folder.mkdir()
    shutil.copyfile(HERE / ("Host.cs" if name == "host" else "Probe.cs"), folder / "Program.cs")
    packages = {"UiPath.Workflow": "6.0.0-20240401-07"}
    if name != "host":
        package, version, _ = CANDIDATES[name]
        packages[package] = version
        if name not in ("mcp", "super"):
            packages["System.Text.Json"] = "10.0.16"
        if name in ("client", "logs"):
            packages["Azure.Identity"] = "1.21.0"
    references = "\n".join(f'    <PackageReference Include="{p}" Version="{v}" />' for p, v in packages.items())
    if name == "super":
        subprocess.run(["dotnet", "build", str(SUPER), "-c", "Release", "--nologo", "-clp:ErrorsOnly"], check=True, timeout=300)
        references += f'\n    <Reference Include="{SUPER}/bin/Release/net6.0/Super.*.dll" />'
    (folder / f"{name}.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <TargetFrameworks>{';'.join(targets)}</TargetFrameworks>
    <DefineConstants>$(DefineConstants);{name.upper()}</DefineConstants>
  </PropertyGroup>
  <ItemGroup>
{references}
  </ItemGroup>
</Project>
""", encoding="utf-8")
    print(f"Building {name} for {', '.join(targets)}", flush=True)
    subprocess.run(["dotnet", "build", "-c", "Release", "--nologo", "-clp:ErrorsOnly",
                    f"-p:RestoreConfigFile={root / 'nuget.config'}"], cwd=folder, check=True, timeout=300)


def compare(root, target, name):
    probe = root / name / "bin/Release" / target / f"{name}.dll"
    host = root / "host/bin/Release" / target / "host.dll"
    required = CANDIDATES[name][2] or TARGETS[target]
    # Keep workstation telemetry destinations and headers out of the exporters.
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(
        ("APPINSIGHTS_", "APPLICATIONINSIGHTS_", "OTEL_", "SUPER_", "AZURE_"))}
    env.update(DOTNET_ROLL_FORWARD="LatestPatch", APPLICATIONINSIGHTS_STATSBEAT_DISABLED="true",
               APPLICATIONINSIGHTS_SDKSTATS_DISABLED="true", APPLICATIONINSIGHTS_SDKSTATS_DISABLED_ALL="true")
    # Check the exception's assembly identity as well as the process exit status.
    conflict = TARGETS[target] < required
    preloaded = f"DiagnosticSource={TARGETS[target]}.0.0.0 "
    if conflict:
        preloaded += f"FileLoadException requested System.Diagnostics.DiagnosticSource, Version={required}.0.0.0,"
    runs = [
        ("standalone", [probe], 0, f"System.Diagnostics.DiagnosticSource={required}.0.0.0"),
        ("preloaded", [host, probe], 2 if conflict else 0, preloaded),
    ]
    passed = True
    for mode, args, expected, evidence in runs:
        result = subprocess.run(["dotnet", *args], cwd=root, env=env, capture_output=True, text=True, timeout=60)
        if result.returncode != expected or evidence not in result.stdout:
            status = f"UNEXPECTED (exit {result.returncode}, expected {expected} and {evidence!r})"
            passed = False
        else:
            status = "EXPECTED BINDING FAILURE" if expected else "OK"
        print(target, name, mode, status, (result.stdout + result.stderr).strip(), flush=True)
    return passed


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--target", choices=TARGETS, action="append", help="Repeat to select runtimes. Default is all.")
    targets = list(dict.fromkeys(parser.parse_args().target or TARGETS))
    os.environ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    with tempfile.TemporaryDirectory(prefix="super-binding-") as temp:
        root = Path(temp).resolve()
        # Keep the config's relative package cache next to the generated projects.
        shutil.copyfile(HERE.parents[2] / "nuget.config", root / "nuget.config")
        build(root, "host", targets)
        failed = False
        for name in CANDIDATES:
            build(root, name, targets)
            for target in targets:
                if not compare(root, target, name):
                    failed = True
        return int(failed)


if __name__ == "__main__":
    raise SystemExit(main())
