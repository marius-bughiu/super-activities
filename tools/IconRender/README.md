# IconRender

IconRender resizes a square PNG and optionally rounds the corners. Run it from the repository root with the .NET 10 SDK.

```sh
dotnet run --project tools/IconRender -- assets/icon-og.png out/icon-64.png 64 12.5
```

The arguments are the input path, output path, square size in pixels and optional corner radius in pixels. Use a decimal point for fractional radii in every locale. Omit the radius for square corners.

The tool creates the output directory if needed and replaces the entire destination file. Use a separate output path to keep the original icon.

The solution builds IconRender alongside the activity projects. To build just the tool without UiPath dependencies, run `dotnet build tools/IconRender`.
