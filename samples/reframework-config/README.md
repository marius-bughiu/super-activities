# Move REFramework settings into a typed workflow

[InitializeSettings.xaml](InitializeSettings.xaml) is a Visual Basic entry workflow
for Windows or cross-platform projects. It reads two REFramework settings and
returns an `Int32` retry limit, a queue name and a dictionary of setting origins.
It makes no Orchestrator requests. The [test](../../tests/Super.Config.Activities.Tests/MigrationTests.cs)
compiles the expressions and reuses the same workflow definition across deployments.

1. Add `M.Super.Config.Activities` and the sample files to the project. Open the
   workflow in Studio. In a REFramework project, put its activities at the
   start of the entry Sequence, before the state machine, or at the start of
   the initial state's Entry Sequence. Keep one **Super Initialize** after the
   loader. Remove the old workbook read when the migration is complete.
2. Start with **in_Workbook** set to `Data/Config.xlsx`. Use your own workbook
   or the [original UiPath example](https://github.com/UiPath/ReFrameWork/blob/9778e76f06899eb9b5def1570fadd0fe6b8bddf2/Data/Config.xlsx).
   Give `OrchestratorQueueName` a nonempty value. Leave **in_SettingsFile**
   and **in_Environment** blank for a workbook-only run.
3. Move settings gradually. Set **in_SettingsFile** to the included `config.json`
   path. Keys in the file replace workbook defaults. Remove **in_Workbook**
   once the last workbook key has migrated. The importer runs without Excel.
4. In place of `CInt(Config("MaxRetryNumber"))` use **out_MaxRetries**.
   In place of `Config("OrchestratorQueueName").ToString` use **out_Queue**.
   Pass the typed values to invoked workflows, including isolated jobs.
5. For a test deployment set **in_Environment** to `Test`. Pass the non-secret
   **in_Assets** dictionary below, or bind it to a process input. The prefix
   `Orders_` is removed from each matching asset name.

```vb
New Dictionary(Of String, String) From {
    {"Orders_OrchestratorQueueName", "Orders-Test"}
}
```

With the supplied files and no higher priority settings, expect these results.

| Deployment | Retry limit | Source | Queue | Source |
| --- | ---: | --- | --- | --- |
| Base file only | 1 | BaseFile | Orders-Development | BaseFile |
| Test and asset dictionary | 2 | Overlay | Orders-Test | Asset |

Try `Orders_MaxRetryNumber` with value `6` to see the startup failure. The
range is zero through five. The sample checks for a nonempty name. To verify
that the queue exists, pass the expected queue in **Required queues** and
supply a folder snapshot or enable [Robot reads](../../docs/configuration-activities.md#verify-folder-resources).
Keep real credentials out of these files and process input dictionaries.
