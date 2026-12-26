# Templates on a test Robot

Follow the [project generation steps](../../../docs/robot-compatibility.md#reproduce-the-cli-checks)
on Windows with `--platform Windows` and on Linux or macOS with `--platform Portable`.
Use separate output folders. For a .NET 8 target, open `SuperTemplateWindows8` and
`SuperTemplatePortable8` in Studio with the local feed enabled. Each uses the same
[VB workflow](Main.xaml) and only one direct dependency, `M.Super.Activities`.
CI restores, analyzes and packs the projects. Run the following checks separately
on licensed test Robots with access to that package version.

## Normal run

Run the generated project on each platform. Both write the same lines.

```text
Orders: 1. Miller &amp; Sons 1,250.50 EUR, 2. &lt;b&gt;Ada&lt;/b&gt; 99.00 EUR
1.250,50 99,00 
Line 1, column 1: {{#each}} is never closed. Add {{/each}}.
Line 1, column 1: "Curency" is not in the data. Names are case-sensitive.
Line 1, column 1: "../secret.txt" leads out of the project folder.
Template checks passed
```

Then run the [HTML report](../../../samples/html-report/README.md) as a published process and compare its text.
It reads two files from the project folder.

## Studio designer

Run these steps in each Studio version that you support.

1. Drag **Render Template** from **Building Blocks** into a workflow. Enter `{{Name}}` in **Template** as text.
   Record whether Studio needs quotation marks.
2. Enter a template with several lines. Save, reopen and compare the text.
3. Change the template to `{{#if Name}}` and expect a validation error with line 1 and column 1. If Studio stores the
   template as an expression, the error appears only when the workflow runs.
4. Bind **Data** to a `Dictionary(Of String, Object)`, a `DataTable` and a `JObject` variable. Run the workflow each time.
5. Bind **Errors** of **Validate Template** to a `Super.Activities.TemplateError[]` variable. Save and reopen it.

Record the project target, OS, Studio and Robot builds, package versions and outcomes for
[#101](https://github.com/marius-bughiu/super-activities/issues/101).
