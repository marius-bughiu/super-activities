using System.Activities;
using System.Data;

namespace Super.Edi.Activities.Tests;

/// <summary>Own examples. They contain no text, code list or example from the standards.</summary>
internal static class Make
{
    internal const string IsaStart = "ISA*00*          *00*          *ZZ*NORTHWIND      *ZZ*TESTCO         *261201*0930*^*00501*";

    internal const string X12 = IsaStart + "000000042*0*T*:~\r\n"
        + "GS*PO*NORTHWIND*TESTCO*20261201*0930*42*X*005010~\r\n"
        + "ST*850*0001~\r\n"
        + "BEG*00*NE*PO-1001**20261201~\r\n"
        + "N1*ST*Test Warehouse~\r\n"
        + "N1*BY*Test Office~\r\n"
        + "PO1*1*5*EA*12.50**VN*A-1~\r\n"
        + "PID*F****Blue cup~\r\n"
        + "PID*F****Fragile~\r\n"
        + "PO1*2*1*EA*3**VN*B-2~\r\n"
        + "SE*9*0001~\r\n"
        + "ST*850*0002~\r\n"
        + "BEG*00*NE*PO-1002**20261201~\r\n"
        + "PO1*1*7*EA*1**VN*C-3~\r\n"
        + "SE*4*0002~\r\n"
        + "GE*2*42~\r\n"
        + "IEA*1*000000042~\r\n";

    internal const string Edifact = "UNA:+.? '\n"
        + "UNB+UNOC:3+NORTHWIND:14+TESTCO:14+261201:0930+77'\n"
        + "UNH+1+ORDERS:D:96A:UN'\n"
        + "BGM+220+PO-2001+9'\n"
        + "DTM+137:20261201:102'\n"
        + "FTX+AAI+++Don?'t bend?? 5?+5?: ok'\n"
        + "LIN+1++A-1:SA'\n"
        + "QTY+21:5'\n"
        + "LIN+2++B-2:SA'\n"
        + "QTY+21:1'\n"
        + "UNT+9+1'\n"
        + "UNZ+1+77'\n";

    internal const string X12Map = """
        {
          "transaction": "850", "name": "Orders",
          "segments": [
            { "id": "BEG", "required": true, "fixed": { "1": "00", "2": "NE" }, "fields": { "OrderNumber": 3, "OrderDate": 5 } },
            { "id": "N1", "fixed": { "1": "BY" }, "fields": { "Buyer": 2 } },
            { "id": "N1", "fixed": { "1": "ST" }, "fields": { "ShipTo": 2 } },
            { "loop": "Lines", "required": true, "segments": [
              { "id": "PO1", "fixed": { "3": "EA", "6": "VN" }, "fields": { "Line": 1, "Quantity": 2, "Price": 4, "Sku": 7 } },
              { "loop": "Descriptions", "segments": [ { "id": "PID", "fixed": { "1": "F" }, "fields": { "Text": "5" } } ] }
            ] }
          ]
        }
        """;

    internal const string EdifactMap = """
        {
          "transaction": "ORDERS:D:96A:UN",
          "segments": [
            { "id": "BGM", "required": true, "fixed": { "1": "220", "3": "9" }, "fields": { "OrderNumber": 2 } },
            { "id": "DTM", "fixed": { "1.1": "137", "1.3": "102" }, "fields": { "OrderDate": "1.2" } },
            { "id": "FTX", "fixed": { "1": "AAI" }, "fields": { "Note": "4" } },
            { "loop": "Lines", "segments": [
              { "id": "LIN", "fixed": { "3.2": "SA" }, "fields": { "Line": 1, "Sku": "3.1" } },
              { "id": "QTY", "fixed": { "1.1": "21" }, "fields": { "Quantity": "1.2" } }
            ] }
          ]
        }
        """;

    internal static EdiDocument Read(string text, Issues? issues = null)
    {
        var found = issues ?? new Issues();
        using var source = new CharSource(text);
        var document = DocumentBuilder.Read(new SegmentReader(source), found);
        if (issues is null) found.ThrowIfAny();
        return document;
    }

    internal static OutArgument<T> Output<T>() => new(new Variable<T>("output"));

    /// <summary>Runs an activity and returns one output that the activity creates only if the workflow uses it.</summary>
    internal static T Run<T>(Activity activity, Action<OutArgument<T>> bind)
    {
        var variable = new Variable<T>("value");
        var result = new DynamicActivity<T>();
        bind(new OutArgument<T>(variable));
        result.Implementation = () => new System.Activities.Statements.Sequence
        {
            Variables = { variable },
            Activities = { activity, new System.Activities.Statements.Assign<T> { To = new System.Activities.Expressions.ArgumentReference<T>("Result"), Value = variable } }
        };
        return WorkflowInvoker.Invoke(result);
    }

    internal static IDictionary<string, object> Run(Activity activity) => WorkflowInvoker.Invoke(activity);

    internal static string Column(DataTable table, string name) => string.Join("|", table.Rows.Cast<DataRow>().Select(row => row[name]));
}
