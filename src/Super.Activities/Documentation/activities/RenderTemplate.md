## Placement

Use this step to build the text of an email, a ticket or a file from the values of a
workflow. It needs no server and no Super Initialize. Without **Culture**, the same template
and data give the same text on every machine.

1. Set **Template** to the text. Put a name in double braces where a value belongs, such
   as `Dear {{Customer}}`.
2. Set **Data** to a dictionary with these names, such as
   `New Dictionary(Of String, Object) From {{"Customer", name}, {"Orders", orders}}`.
   A JSON object, a data row, a data table or a list works too.
3. Keep **Encode HTML** on for HTML. Turn it off only for plain text.
4. Use **Result** as the body of the email or write it to a file.

Keep a longer template in a file of the project and use
[Render Template File](RenderTemplateFile.md). To write JSON, use the activities of
`M.Super.Json.Activities`, because a template does not escape values for JSON.

## Tags

| Tag | Writes |
| --- | --- |
| `{{Name}}` | The value, encoded for HTML |
| `{{{Name}}}` | The value without encoding |
| `{{Amount:N2}}`, `{{Due:yyyy-MM-dd}}` | The value in a .NET format for numbers, dates and times |
| `{{Customer.City}}` | A value inside of another one |
| `{{[Due Date]}}` | A name with spaces or other characters. It cannot contain `]`. |
| `{{Orders.0.Id}}` | A value of the first item in a list |
| `{{#each Orders}}...{{else}}...{{/each}}` | The first part for each item, or the second part if there is none |
| `{{#if Paid}}...{{else if Late}}...{{else}}...{{/if}}` | The first part whose value counts as true |
| `{{#unless Paid}}...{{/unless}}` | The part if the value does not count as true |
| `{{! note }}`, `{{!-- note with }} --}}` | Nothing |
| `{{"{{"}}` | The text in quotation marks, here two braces |

Do not use `{{` or `}}` in a name, a format or a path, not even in brackets.

A line that contains only a block tag, `{{else}}`, a comment or an include is removed. Other line
breaks stay. The lines of the template end with a line feed in **Result**, also if the
template uses Windows line ends. A value keeps its own line ends.

There are no comparisons, calculations or functions. Prepare such a value in the workflow
and add it to **Data**.

## Lists

Inside of `{{#each}}` a name belongs to the current item.

| Name | Value |
| --- | --- |
| `this` | The current item itself, also `{{#each this}}` if **Data** is a table or a list |
| `../Currency` | A name one level further out. Each `{{#each}}` adds a level, `{{#if}}` does not. |
| `@index`, `@number` | Position of the item, counted from 0 or from 1 |
| `@first`, `@last` | Whether this is the first or the last item |
| `@key` | Name of the entry, if the list is a dictionary, a JSON object or a data row |

A data row is also a list of its columns. This writes a table with any columns:

```html
<table>
  <tr>{{#each Orders.0}}<th>{{@key}}</th>{{/each}}</tr>
  {{#each Orders}}
  <tr>{{#each this}}<td>{{this}}</td>{{/each}}</tr>
  {{/each}}
</table>
```

The first row gives the names of the columns, so put this inside of `{{#if Orders}}` if the table can be empty.

Entries keep the order of the table, list, JSON object or `Dictionary`. Hashtables and
concurrent, immutable or frozen dictionaries are sorted by name, as text, because most of them have
no stable order. If two names have the same text, such as the number 1 and the text `1`, their type
decides. The names in such a dictionary must be simple values, such as text, numbers or dates.

An immutable or frozen set can have another order in each run. Sort its values in the workflow and
use the sorted list as data.

## Values

- A missing value, `False`, 0, an empty text and an empty list count as not true.
- `Nothing`, a database null and a JSON null write no text.
- Without **Culture**, numbers use a decimal point and dates look like
  `2026-12-31 08:30:00`. With a culture such as `de-DE`, both follow it. The names, the patterns
  and even the calendar of a culture can change with the version of Windows, Linux or .NET. If every
  character matters, leave **Culture** empty and use a format such as `{{Due:dd.MM.yyyy}}`.
- The calendar of a culture decides which year `{{Due:yyyy}}` writes. Such a format raises an error
  for a date that the calendar does not have.
- The clock time of a `DateTime` is written as it is. To write a time zone, use a
  `DateTimeOffset`. Formats that show a time zone, such as `zzz`, `u` or `R`, raise an error for a
  `DateTime` that is not in UTC.
- JSON objects of Newtonsoft.Json and of System.Text.Json work. Keep a JSON number with more than 15
  digits as text, because some of them lose digits or raise an error.
- Newtonsoft.Json turns a date with an offset into the time of the Robot when it reads a JSON
  text. If Robots in several time zones render the same JSON, keep such a date as text.
- Text and Booleans cannot have a format. Values from CSV or Excel are often text, so
  convert them first.

## Names that do not exist

**Strict** is on by default. An unknown name raises an error with its line and column, also in
`{{#if}}` and `{{#each}}`. A name with an empty value is fine. Turn **Strict** off to treat
unknown names as empty.

Names are case-sensitive. A dictionary with its own comparer decides that itself.

## HTML

`<`, `>`, `&`, `"` and `'` in a value are encoded, so a name such as `<script>` appears as text.
This protects text between tags and attributes in quotation marks. It is not enough in these
places, so do not put values from outside there:

- inside of `<script>` and `<style>`, and in attributes such as `onclick`
- at the start of a link, where `javascript:` runs code. Check that the address begins with `https://`.
- in attributes without quotation marks

Use three braces only for HTML that you trust.

## Security and limits

A template reads only text, numbers, dates, Booleans, GUIDs, enums, lists, dictionaries, JSON
objects, data rows and data tables. Any other object raises an error, so a template cannot reach
its properties or methods or the types of .NET. Convert such an object to a dictionary or
JSON object first. A value is never read as a template.

A template can have 1,000,000 characters, counted with all files that it includes. Each file can
have 32 nested blocks. The result can have 20,000,000 characters and take 10,000,000 steps. A step
is one tag, one piece of text or one item of a list. The items before the one that
`{{Orders.100.Id}}` reads count too. These limits do not depend on the speed of the machine. The
step cannot be canceled while it runs.

## Errors

A `Super.Activities.TemplateException` lists all mistakes in the syntax, up to about 50. While it reads the
data, the step stops at the first problem. The message has the line, the column and names from the
template, but no values. **Errors** of the exception has the same problems as a list. If the
template is a fixed text, Studio shows its mistakes in the workflow.

## Minimal XAML

In XAML, a text that begins with a brace needs `{}` in front of it.

```xml
<super:RenderTemplate
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.Activities;assembly=Super.Activities"
    Template="{}{{#each this}}{{@number}}. {{Customer}} {{/each}}"
    Data="[New System.Data.DataTable()]" />
```
