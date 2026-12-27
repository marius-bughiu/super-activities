# SampleCompany.Activities

**Format Case Reference** takes a case number from 1 to 999999. For example, 42 produces
`CASE-000042`. Invalid numbers raise `ArgumentOutOfRangeException`.

Use the .NET 10 SDK and the .NET 8 runtime in this directory.

```sh
dotnet restore --locked-mode --configfile nuget.config
dotnet build -c Release --no-restore
dotnet test -c Release --no-build
dotnet pack src -c Release --no-build -o artifacts
```

Add the `artifacts` directory as a local Studio feed. Install **SampleCompany.Activities**
with prerelease versions visible and check the **Case Management** category.
Set **Case number** to `42` and bind **Case reference** to a string variable.
This activity has no workflow placement restrictions or custom analyzer rules.

The package uses version `0.1.0-local` until this directory becomes a Git repository.
Then MinVer reads the `SampleCompany.Activities-v` tag prefix. Choose your own package
name, licensing, authors and version policy before sharing the library.
