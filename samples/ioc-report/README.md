# Check a threat report

[CheckReport.xaml](CheckReport.xaml) shows the [IOC activities](../../docs/ioc-toolkit.md) in Visual Basic.
It needs no network and no credentials.

| Step | Result |
| --- | --- |
| **Extract IOCs** | Six indicators in [report.txt](report.txt). The attachment name and the Outlook version are not among them. |
| **Match Indicators** | Those that your block list already covers, also by range or `*.example.com`. |
| **Defang Indicators** | A summary in `out_Summary` that nobody can click by mistake. |
| **Build STIX Bundle** | The new indicators in `out_Bundle` as JSON with TLP:AMBER, valid for 30 days. |

## Run it

1. Create a Visual Basic project for Windows or cross-platform. Install `M.Super.SecOps.Activities`
   and `UiPath.System.Activities`. Copy both files into it.
2. In Main, read `report.txt` with **Read Text File** into a String variable.
3. Add **Build Data Table** with a String column `Value` and the rows `203.0.113.0/24` and
   `*.example.net`.
4. Call `CheckReport.xaml` with **Invoke Workflow File**. Pass the text as `in_Report` and the table
   as `in_Blocklist`. Bind both outputs to String variables.
5. Write `out_Summary` with **Log Message**. It says that the block list covers two of six.

The bundle stays in the variable. Write it to a file or send it to your platform with
**HTTP Request**. The [test](../../tests/Super.SecOps.Activities.Tests/SampleTests.cs) runs the file with the
same report and block list.
