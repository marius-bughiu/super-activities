# Compare workflows

`super diff` shows what changed in UiPath workflows, `project.json` and the Object Repository. It leaves out
everything that only moves boxes in Studio, so a review shows the one expression that changed instead of hundreds
of lines of XAML.

The command is part of the unreleased [Super CLI](cli.md). It runs offline on Windows, Linux and macOS without
Studio. It reads files as text and never loads an assembly, evaluates an expression or runs a workflow. Comparing commits needs Git.
A [GitHub Action](../.github/actions/super-diff/README.md) puts the report into a pull request.

## Run it

```sh
super diff main HEAD
super diff origin/main ./Orders
super diff v1.0.0:Orders main:Orders --format markdown --output report.md
super diff old/Main.xaml new/Main.xaml --format json
```

A version is a file, a folder or a name that Git knows, such as a branch, a tag or a commit.

- An existing file or folder is read from the disk. If Git also knows its name, the command stops with exit code 2. Write
  `./orders` for the folder, or use `--commits`.
- **Use `--commits` in scripts and for a checkout of somebody else's branch.** Both versions then always come from Git. Without it,
  a file or folder in that branch could have the name of a commit.
- `main:Orders` is the folder `Orders` in `main`. The path starts at the root of the repository.
- A commit next to a folder or a file means the same place in that commit.
- Commits come from the repository of the folder, or of the current folder. `--repository` names another one. The
  path then has to be written out, as in `main:Orders`.

| Option | Meaning |
| --- | --- |
| `--format` | `text` for a terminal (default), `markdown` for GitHub or `json`. |
| `--max-size` | The most UTF-8 bytes of a text or Markdown report, at least 4000. Markdown has a limit of 60,000 without this option. A shorter report says how many changes are missing. Lines end with a line feed on every system. |
| `--commits` | Read both versions from Git, whatever files and folders exist. |
| `--repository` | The Git repository to read commits from. |
| `--output` | A new file for the report. An existing file is never replaced. |

| Exit code | Meaning |
| --- | --- |
| 0 | No change. Files that differ only in layout are counted at the end of the report. |
| 1 | At least one change. This wins over 3, as in [`super deps audit`](dependency-audit.md). |
| 2 | Invalid input, or the comparison failed or was cancelled. |
| 3 | No change was found, but at least one file could not be compared. |

With code 1 files can be missing too. The report lists them under **Not compared**, and `complete` is `false` in the JSON.

The [sample](../samples/workflow-review/README.md) has two versions of a project and the report.

## What counts as a change

| No change | Always a change |
| --- | --- |
| Positions, sizes and expanded boxes: [view state](https://learn.microsoft.com/en-us/dotnet/api/system.activities.presentation.viewstate.workflowviewstate) and `HintSize` | Expressions and other property values |
| New `IdRef` values and new `x:Name` labels with the same targets | Arguments with their direction, type, default value and attributes |
| Order and prefixes of XML namespaces, order of attributes | Variables with their type and default value |
| A property as an attribute or as an element | Types, also with the same name in another namespace |
| [White space that XAML ignores](https://learn.microsoft.com/en-us/dotnet/desktop/xaml-services/white-space-processing), comments, line endings, a byte order mark and the encoding | Display names and annotations |
| Order of arguments, variables, imports, dictionary entries and of the steps of a flowchart or a state machine in the file | Order of activities, and the connections of a flowchart or a state machine |
| Reserved list capacity and the symbol table of the debugger | Imported namespaces and assembly references |

A few details:

- White space inside an attribute counts, because XAML keeps it.
- In the name of a type a prefix stands for its namespace, so another prefix is no change. In a string, such as the
  message of a Write Line, it is part of the text. The report cannot tell the two apart for the property of a custom
  activity, unless the file also has the type, as in an `InArgument` for strings. If such a text has a prefix that now
  stands for another namespace, both namespaces are listed.
- An attribute can hold [markup](https://learn.microsoft.com/en-us/dotnet/desktop/xaml-services/markup-extensions-overview)
  such as `{ui:Text Key=Title}`. Its spaces, quotes and the order of its named arguments are no change. The report names the
  argument that is another one, as in `Label.Key`. Braces that no reader accepts are compared as they are.
- The entries of a dictionary have keys and no order. The tool knows this of `Dictionary` and `SortedDictionary`, of the cases
  of a **Switch** and of the arguments of **Invoke Workflow File** and **Invoke Code**. For any other property it reports a new
  order of the keys, as in `Headers order`. The property can be a list, and a list ignores keys.
- An empty property element counts like a missing one. An explicit null of a new or removed activity is not listed.
- A merge can leave a file that no longer loads, although each value in it is an old one. **Set twice** names a property that
  comes from both sides, **x:Name of another object** a label that two objects have, and **Not in mc:Ignorable** a
  namespace of the designer that the file uses without [listing its prefix](https://learn.microsoft.com/en-us/dotnet/desktop/xaml-services/mc-ignorable-attribute).
- Studio writes imports and references as two lists. An older file can have the attribute `VisualBasic.Settings` instead, which
  takes them from the XML namespaces of the file. The report then lists every namespace that was added or removed. **Empty
  list** names one of the two lists that is in the file without any entry.
- In `project.json` the kind of a value counts too. `["Private:*"]` is a list and not the same as `"Private:*"`.
  Dependencies, entry points and test cases have names, so their order has no effect. The order of any other list counts.
- A type of .NET can have several assembly names, because .NET leads from an old name to the current one. `mscorlib` and
  `System.Private.CoreLib` both lead to `String`, and `System.Data` and `System.Data.Common` to `DataTable`. Migrating a
  project from Windows - Legacy therefore reports the changed references, but not each type. The .NET that runs the tool decides
  which names lead to a type.
- A reader cannot see from an attribute which type the property has. The element form states it. Such a pair is
  equal, because the property has only one type. A number such as `<x:Int32>5</x:Int32>` is the exception. Studio writes it for a
  property that takes any object, where the attribute `5` is a text.
- A new value can have a new type too. The report then lists both, such as `Value` and `Value type`.
- A reference, such as the next step of a flowchart or the variable of a **Variable Value**, changes if it leads to another
  object or if something in its object changed. Two objects with the same content are told apart by their place in the file.
  Studio writes an object at its first use and refers to it later. Which of the two places has the object itself is no change.
- A UI Automation target also stores pictures and coordinates for the designer. `DesignTimeRectangle`,
  `DesignTimeScaleFactor`, `InformativeScreenshot`, `IconBase64` and `ContentHash` are left out. UiPath does not
  document them. The selectors count.

An activity that moved is one entry with its old and new place. A moved container takes its activities along without
an entry for each. If a container has several places, the entry names the right one. `Try Catch (Finally)` is the
**Finally** part, and `Custom (Handlers[1])` is the second handler in `Handlers`. The cases of a **Switch** have a
key, so their order has no effect. Between activities everything has a place, also an expression that computes a
value, a link to another activity (**Reference**) and a text (**Value**). An argument or variable with a new name is
**renamed** if its type and values stayed the same and either it is the only candidate or it kept its place in the
list. Otherwise the report has one removed and one added item.

For a removed file the report only counts the activities. A workflow with a new path is **renamed** if exactly one new
workflow has the same activities, or the same name. A new order of branches, cases or steps does not count here either. A
project in a new folder is renamed if its workflows moved there, or if exactly one new project has the same `name` in
`project.json`. Its `project.json`, its Object Repository and the files with the same path below the folder are then
compared with the old ones.

Text and Markdown show at most 200 characters of a value, starting shortly before the first difference. Dots mark each cut. If the two
versions also differ behind this part, the entry says **more differences behind this part**. Use `--format json` to see
up to 20,000 characters.

## How activities are matched

1. The `IdRef` together with type, display name, container and content. A copied activity can keep the `IdRef` of its
   original. The one that kept its place is the original, and the copy is an addition.
2. A type and display name with the same content that occurs once in each version. This finds activities after a
   tool wrote new IDs.
3. The `IdRef` and the type alone, for an activity with a new name.
4. Type, display name and position inside a matched container. The position of a case is its value.

A tool can also give an activity the ID that another one had. If an unchanged activity stands in its old place with such an ID,
the IDs of its type do not count, and only steps 2 and 4 match the activities of this type.

A branch of an **Else If** has neither an ID nor a name. It is an entry of its own and is matched by its condition first, so an
activity that changes its branch has moved.

Matching looks each activity up in a dictionary and takes O(n) for n activities. Finding the moved ones in a list
takes O(n log n) with a longest increasing subsequence, so only the activity that left its place is reported. A
[test](../tests/Super.Cli.Tests/Review/WorkflowDiffTests.cs) compares two files with 20,000 activities and fails after 20 seconds.

The tests also rewrite every workflow in this repository at random in the ways of the left column and expect
no change. They then change, remove, copy, rename and move single parts, thousands of times with and without IDs, and expect a
report for each, also after such a rewrite. A merge can leave a file that no longer loads, so this includes damaged files.
The tests of `project.json` and of the Object Repository do the same.

## Untrusted content and secrets

A workflow in a pull request can come from anybody. Its text appears only in code spans, or in quotes on a terminal.
There GitHub shows HTML, links, images, `@mentions` and `#1` as plain text. Control characters, line breaks and
characters that change the reading direction appear as a code such as `\u{202E}`.

**A value that looks like a secret is replaced in every format**, for example with `(hidden: password)`. The check
uses the formats and names of the [security rules](security-rules.md). The name of a value is its property, argument
or variable. For an **Assign** it is also the target, and for an activity of .NET such as **Invoke Method** also the
place of its result, whether the file has them as an expression or as an object. The name counts for everything inside
the value: for each text in an expression such as `"..." & suffix`, and for short parts that are a password only
together. An expression that only names a password, such as `Config("DbPassword")`, stays visible. A key with another
name, such as `row("Login")`, is hidden too.

If a property such as `Password` reads a variable or an argument, or refers to an object with `x:Reference`, the values
there are hidden too, whatever their own name is. This also works over several steps, as in `Password="[code]"` behind
an **Assign** of `[text]` to `[code]`, but only within one file, and neither through the items of a **For Each** nor
through the source in **Invoke Code**. Variables with the same name count as one. An expression can say the same about a
variable or a text, as in `Connect(password:=code)` or `"Password=" & code`. A call can return each value that it gets,
so in `"Password=" & Decode(first, second)` both count. The text in `Decode("...")` counts too, and so does the key in
`Config("Login")`, because Visual Basic writes both in the same way. The other values of `Config` or `rows` stay visible
if only one entry is read, as in `Config("DbPassword")` or `rows(0)("Password")`.

The check also looks at names, annotations, paths and the source in **Invoke Code**. No check finds every secret. Treat
a report like the workflow itself and keep it out of public logs if the workflow is private.

Git runs with `rev-parse`, `ls-tree` and [`cat-file`](https://git-scm.com/docs/git-cat-file) only. They check nothing out and start no hook,
filter, text conversion or external diff program of the repository. A version that starts with a hyphen is
refused. A partial or shallow clone without the content ends with exit code 2 instead of a download. A file that cannot be read,
for example because Studio has it open, is listed under **Not compared**, and the other files are compared. Links and
submodules are left out. A path that is a link itself, or that leads through one inside its project or below the current
folder, ends the command with code 2. The project starts at the outermost folder with `.git` or `project.json`. So does a
name of a workflow file in a commit that is not valid UTF-8, because two such names can look the same and hide a change.

XAML is read without DTDs and external entities. A file can have 32 MiB, 16 million characters,
512 nested elements, 100,000 elements and namespaces of 2,000 characters. A larger one is listed under **Not compared**. A folder can have 20,000 files. `.git`, `.local`,
`.settings`, `.nuget`, `node_modules`, `bin` and `obj` are skipped.

## Object Repository

Studio stores each application, version, screen and element as a folder in `.objects`. The report lists added, removed,
renamed and moved objects by their ID, and new values of their descriptors. Dates, users, hashes and pictures are
left out. A copied folder repeats the IDs of its objects. Each copy is then compared with one old object at most: the one in the
same folder, or else one with the same content. A folder without a `.metadata` file appears as an `object` with the name of its path.

UiPath does not document these files. The reader follows projects from Studio 23.10 and 26.x that are public. UiPath
says that Studio [creates `.hash` and `.attributes`](https://forum.uipath.com/t/uipath-studio-git-pull-rebase-creates-untracked-objects-hash-attributes-files-and-causes-repository-issues/5761460)
by itself. A folder that Studio wrote is [not verified](robot-compatibility.md#verify-the-workflow-comparison).

## JSON

[diff.schema.json](diff.schema.json) describes `--format json`. `schemaVersion` is 1. It changes if a property is
removed or gets another meaning. New optional properties can come without a new version, so ignore unknown ones.
A text has at most 20,000 characters. A longer one starts near the first difference, and `length` has the full length.
`moreDifferences` is `true` if the two versions also differ behind the shown part. For a type, `canonical` has the name with its
namespace, because `System.Version` and `Contoso.Version` have the same `text`. In `{clr-namespace:System;core}Version` the word
`core` stands for any assembly of .NET that leads to the type. For a `reference`, such as the next step of a flowchart, `line` and `idRef` say what it leads to.

```json
{
  "change": "changed",
  "item": "activity",
  "name": "Calculate total",
  "type": "Assign",
  "idRef": "Assign_1",
  "line": 29,
  "oldLine": 29,
  "container": ["Post an invoice"],
  "properties": [
    {
      "name": "Value",
      "before": { "kind": "visualBasic", "text": "in_Amount * 1.19D" },
      "after": { "kind": "visualBasic", "text": "in_NetAmount * (1D + in_TaxRate)" }
    }
  ]
}
```

## Limits

- The order of activities in a **Parallel** counts, although it rarely matters.
- An `IdRef` can be missing in files that no Studio wrote. Then two activities with the same type and name in one
  container are told apart by position only.
- Coded workflows (`.cs`) are text. Use `git diff` for them.
- There is no merge driver. See the [design note](xaml-merge-driver.md).
