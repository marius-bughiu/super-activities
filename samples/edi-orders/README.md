# Answer an order

[AnswerOrder.xaml](AnswerOrder.xaml) shows the [EDI activities](../../docs/edi.md) in Visual Basic.
It needs no network and no credentials.

| Step | Result |
| --- | --- |
| **Parse X12** | The two orders in [order.x12](order.x12) as the tables `Orders` and `Lines`. The names come from [order-map.json](order-map.json). |
| **Create X12 Acknowledgment** | A 997 for the sender in `out_Acknowledgment`. |
| **Build X12** | An answer to each order in `out_Answer`. [answer-map.json](answer-map.json) uses the same names, so the tables need no changes. |

The files are our own short examples. They are not copies of the X12 standard, and your partner will need other segments
and codes. Write your maps from the guide of your partner.

## Run it

1. Create a Visual Basic project for Windows or cross-platform. Install `M.Super.Edi.Activities`
   and `UiPath.System.Activities`. Copy the workflow, the order and both maps into it.
2. In Main, read both maps with **Read Text File** into String variables.
3. Call `AnswerOrder.xaml` with **Invoke Workflow File**. Pass `order.x12` as `in_OrderFile`, the maps, and 100 as
   `in_ControlNumber`. The workflow uses this number and the next one. Bind the three outputs to String variables.
4. Write `out_Summary` with **Log Message**. It says that the file has 2 orders with 3 lines.

In a real process, keep the last control number in one place for all robots, for example in an Orchestrator queue or a
database. Send the two results with the connection to your partner. The
[test](../../tests/Super.Edi.Activities.Tests/SampleTests.cs) runs the workflow with these files.
