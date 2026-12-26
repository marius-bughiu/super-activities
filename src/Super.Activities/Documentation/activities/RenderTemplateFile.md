## Placement

Use this step for a template that is longer than a few lines or that several workflows share.
It works like [Render Template](RenderTemplate.md), which explains the tags, the data and the
errors.

1. Create a file such as `Templates/invoice.html` in the project folder. Save it as UTF-8.
2. Set **Template file** to `Templates/invoice.html` and **Data** to the values.
3. Use **Result** as the body of an email or write it to a file.

Studio publishes the file with the project. The [sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/html-report)
writes an HTML table from a data table.

## Include other files

`{{> parts/footer.html}}` inserts another template. The path starts at the folder of the file
that contains the tag. The included file uses the data of that place, so inside of
`{{#each Orders}}` it reads the current order. Write a path with or without quotation marks. It
cannot be a value from the data.

Files can be included ten levels deep. A file cannot include itself, also not through another file.
The template and all its files can have 1,000,000 characters together.
All files are read again in each run.

## Files that it reads

The template and every included file must be in the project folder. `..` can lead to another folder of
the project but not out of it. Symbolic links and junctions below the project folder are
refused, because they can lead elsewhere. A full path is accepted for **Template file** if it is inside
the project folder.

The Robot names the project folder. If it does not, the current folder of the process is used.

Use the same case for a path as the file has. Windows ignores the case, but Linux does not.
For a template from another place, read its text in the workflow and use Render Template.

## Errors

An error names the file, such as `Templates/invoice.html, line 3, column 5`. A missing file is
reported at the tag that includes it. A file that the Robot cannot open raises the error of the
operating system.

## Minimal XAML

```xml
<super:RenderTemplateFile
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.Activities;assembly=Super.Activities"
    TemplateFile="Templates/invoice.html"
    Data="[New System.Data.DataTable()]" />
```
