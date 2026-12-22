#!/usr/bin/env bash
set -euo pipefail

# Fail closed on missing advisory data as well as high and critical advisories.
dotnet restore --locked-mode --configfile nuget.config \
  -p:NuGetAudit=true -p:NuGetAuditMode=all \
  -warnaserror:NU1603,NU1900,NU1903,NU1904,NU1905
