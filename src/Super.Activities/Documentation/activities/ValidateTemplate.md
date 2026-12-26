## Placement

Use this step in a test case, or for a template that somebody edits outside of Studio. It
finds the mistakes in the tags without any data. Render Template and Render Template File do the
same check before they write anything, so a workflow does not need both.

1. Set **Template** to a text, or **Template file** to a file in the project folder. Set only one
   of them.
2. Check **Is valid**. **Errors** has every problem with **File**, **Line**, **Column** and **Message**.

A template file is checked with [all files that it includes](RenderTemplateFile.md#include-other-files).
**File** names the one with the problem. It is empty for a text.

The step does not raise an error for a template with mistakes. It cannot know whether a name exists in the data or
whether a format fits the value. Render the template with test data to check that.

[Render Template](RenderTemplate.md#tags) lists the tags.

## Minimal XAML

```xml
<super:ValidateTemplate
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:super="clr-namespace:Super.Activities;assembly=Super.Activities"
    TemplateFile="Templates/invoice.html" />
```
