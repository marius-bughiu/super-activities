using System.Xml;
using System.Xml.Linq;
using UiPath.Studio.Analyzer.Models;
using static Super.Extensions.Tests.AnalyzerProxy;

namespace Super.Governance.Activities.Tests;

// Turns XAML into the analyzer model that Studio and the CLI pass to a rule. Labels and types of
// the known members come from the metadata of the UiPath packages in docs/security-rules.md.
// tools/robot-checks runs the main cases through the UiPath CLI, because its model can differ. For a cross-platform
// project on Linux that model has no annotations.
internal sealed class XamlModel(IProjectModel project, bool nested = false, bool annotations = true)
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace View = "http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation";
    private static readonly XName IdRef = View + "WorkflowViewState.IdRef";
    private const string Statements = "http://schemas.microsoft.com/netfx/2009/xaml/activities";

    // The shared UiPath namespace spans several assemblies. Other types count as System activities.
    private static readonly Dictionary<string, string> Namespaces = new()
    {
        ["ExecuteQuery"] = "UiPath.Database.Activities", ["ExecuteNonQuery"] = "UiPath.Database.Activities",
        ["HttpClient"] = "UiPath.Web.Activities", ["NetHttpRequest"] = "UiPath.Web.Activities.Http",
        ["WithFtpSession"] = "UiPath.FTP.Activities", ["GetUsernamePasswordX"] = "UiPath.Activities.System",
        ["GetCredential"] = "UiPath.Credentials.Activities", ["GetSecureCredential"] = "UiPath.Credentials.Activities",
        ["RequestCredential"] = "UiPath.Credentials.Activities", ["AddCredential"] = "UiPath.Credentials.Activities",
        ["RunScript"] = "UiPath.Python.Activities", ["LoadScript"] = "UiPath.Python.Activities",
    };

    // Studio shows a label. For any other member the label equals the CLR name, an attribute with
    // literal text is a property, and an attribute in brackets is an argument of an unknown type.
    private sealed record Member(string? Label = null, string Type = "System.String", ArgumentDirection Direction = ArgumentDirection.In);
    private const string Secure = "System.Security.SecureString", Flag = "System.Boolean";
    private static readonly Dictionary<string, Member> Members = new()
    {
        ["LogMessage.Message"] = new(Type: "System.Object"),
        ["WriteLine.Text"] = new(),
        // Assign without a type argument declares both as plain arguments.
        ["Assign.To"] = new(Type: "System.Activities.OutArgument", Direction: ArgumentDirection.Out),
        ["Assign.Value"] = new(Type: "System.Activities.InArgument"),
        ["HttpClient.EndPoint"] = new("Request URL"),
        ["HttpClient.Body"] = new(),
        ["HttpClient.Password"] = new(),
        ["HttpClient.SecurePassword"] = new("Secure password", Secure),
        ["HttpClient.OAuth2Token"] = new(),
        ["HttpClient.EnableSSLVerification"] = new("Enable SSL certificate verification", Flag),
        ["NetHttpRequest.RequestUrl"] = new("Request URL"),
        ["NetHttpRequest.OAuthToken"] = new("Bearer token"),
        ["NetHttpRequest.BasicAuthPassword"] = new("Password"),
        ["NetHttpRequest.DisableSslVerification"] = new("Disable SSL verification", Flag),
        ["WithFtpSession.AcceptAllCertificates"] = new("Accept all certificates", Flag, ArgumentDirection.Property),
        ["ExecuteQuery.Sql"] = new("SQL query"),
        ["ExecuteQuery.CommandType"] = new("Command type", "System.Data.CommandType", ArgumentDirection.Property),
        ["ExecuteQuery.ConnectionString"] = new("Connection string"),
        ["ExecuteQuery.ExistingDbConnection"] = new("Existing connection", "UiPath.Database.DatabaseConnection"),
        ["ExecuteQuery.ProviderName"] = new("Provider name"),
        ["ExecuteQuery.TimeoutMS"] = new("Timeout", "System.Int32"),
        ["ExecuteQuery.ContinueOnError"] = new("Continue on error", Flag),
        ["ExecuteQuery.DataTable"] = new("Data table", "System.Data.DataTable", ArgumentDirection.Out),
        ["ExecuteQuery.DataSet"] = new("Data set", "System.Data.DataSet", ArgumentDirection.Out),
        ["ExecuteQuery.SecureConnectionString"] = new("Secure connection string", Secure),
        ["ExecuteNonQuery.Sql"] = new("SQL command"),
        ["ExecuteNonQuery.CommandType"] = new("Command type", "System.Data.CommandType", ArgumentDirection.Property),
        ["ExecuteNonQuery.ConnectionString"] = new("Connection string"),
        ["ExecuteNonQuery.ExistingDbConnection"] = new("Existing connection", "UiPath.Database.DatabaseConnection"),
        ["ExecuteNonQuery.ProviderName"] = new("Provider name"),
        ["ExecuteNonQuery.TimeoutMS"] = new("Timeout", "System.Int32"),
        ["ExecuteNonQuery.ContinueOnError"] = new("Continue on error", Flag),
        ["ExecuteNonQuery.AffectedRecords"] = new("Affected rows count", "System.Int32", ArgumentDirection.Out),
        ["ExecuteNonQuery.SecureConnectionString"] = new("Secure connection string", Secure),
        ["InvokePowerShell.CommandText"] = new("Command text"),
        ["InvokePowerShell.IsScript"] = new("Is script", Flag, ArgumentDirection.Property),
        ["StartProcess.FileName"] = new(),
        ["StartProcess.Arguments"] = new(),
        ["OpenApplication.FileName"] = new(),
        ["OpenApplication.Arguments"] = new(),
        ["RunScript.Code"] = new(),
        ["RunScript.ScriptFile"] = new("File"),
        ["LoadScript.Code"] = new(),
        ["LoadScript.ScriptFile"] = new("File"),
        ["GetRobotCredential.AssetName"] = new(),
        ["GetRobotCredential.Username"] = new(Direction: ArgumentDirection.Out),
        ["GetRobotCredential.Password"] = new(null, Secure, ArgumentDirection.Out),
        ["GetSecret.AssetName"] = new(),
        ["GetSecret.Secret"] = new("Password", Secure, ArgumentDirection.Out),
        ["GetSecureCredential.Username"] = new(Direction: ArgumentDirection.Out),
        ["GetSecureCredential.Password"] = new(null, Secure, ArgumentDirection.Out),
        ["RequestCredential.Username"] = new(Direction: ArgumentDirection.Out),
        ["RequestCredential.Password"] = new(Direction: ArgumentDirection.Out),
        ["GetCredential.Username"] = new(Direction: ArgumentDirection.Out),
        ["GetCredential.Password"] = new(Direction: ArgumentDirection.Out),
        ["GetUsernamePasswordX.Credential"] = new(null, "UiPath.Core.Activities.PasswordCredentials", ArgumentDirection.Out),
        ["AddCredential.Password"] = new(),
        ["McpClientScope.Command"] = new(),
        ["McpClientScope.Arguments"] = new(Type: "System.String[]"),
        ["McpClientScope.Url"] = new("URL"),
        ["McpClientScope.AllowUnpinnedPackage"] = new("Allow unpinned package", Flag, ArgumentDirection.Property),
        ["ReadPDFText.FileName"] = new(),
        ["ReadPDFText.Text"] = new(Direction: ArgumentDirection.Out),
        ["InterruptibleWhile.MaxIterations"] = new("Max iterations", "System.Int32"),
        ["InterruptibleDoWhile.MaxIterations"] = new("Max iterations", "System.Int32"),
    };

    // These hold activities instead of data.
    private static readonly HashSet<string> Wrappers =
        ["ActivityAction", "ActivityFunc", "Catch", "FlowStep", "FlowDecision", "FlowSwitch", "State", "Transition", "PickBranch"];
    private static readonly HashSet<string> Slots =
    [
        "Body", "Then", "Else", "Try", "Catches", "Finally", "Default", "Action", "Trigger", "Entry", "Exit", "To", "StartNode",
        "InitialState", "Transitions", "True", "False", "Next", "Branches", "Handler", "Triggers", "Activities", "Nodes", "States",
        "AssignOperations",
    ];

    internal static XElement Load(string file)
    {
        // Samples come from other people.
        using var reader = XmlReader.Create(file, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XElement.Load(reader);
    }

    // Studio saves each activity with an ID, and the model has the same one.
    internal static void Save(XElement document, string folder, string path)
    {
        int number = 0;
        foreach (var element in document.DescendantsAndSelf().Where(element => element.Attribute("DisplayName") is not null && element.Attribute(IdRef) is null))
            element.SetAttributeValue(IdRef, $"{element.Name.LocalName}_{++number}");
        document.Save(Path.Combine(folder, path));
    }

    internal IWorkflowModel Workflow(XElement document, string path)
    {
        var body = document.Elements().LastOrDefault(e => !e.Name.LocalName.Contains('.') && e.Name.Namespace != X);
        var root = body is null ? null : Activity(body);
        var arguments = document.Elements(X + "Members").Elements(X + "Property").Select(property =>
        {
            string name = property.Attribute("Name")!.Value, type = property.Attribute("Type")!.Value;
            int open = type.IndexOf('(');
            string? text = document.Attributes().FirstOrDefault(a => a.Name.LocalName.EndsWith("." + name, StringComparison.Ordinal))?.Value;
            var element = document.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith("." + name, StringComparison.Ordinal))?.Elements().FirstOrDefault();
            var (expression, literal) = element is null ? Text(text, "System.String") : Content(element);
            return Argument(name, open < 0 ? type : Clr(type[(open + 1)..^1], document), type.Split('A')[0] switch
            {
                "In" => ArgumentDirection.In, "Out" => ArgumentDirection.Out, "InOut" => ArgumentDirection.InOut, _ => ArgumentDirection.Property,
            }, null, literal, expression);
        }).ToArray();
        return For<IWorkflowModel>((member, _) => member switch
        {
            "get_RelativePath" => path,
            "get_DisplayName" => Path.GetFileNameWithoutExtension(path),
            "get_Root" => root,
            "get_Arguments" => arguments,
            "get_Project" => project,
            _ => throw new NotSupportedException(member)
        });
    }

    private IActivityModel Activity(XElement element)
    {
        var parts = new Parts();
        foreach (var attribute in element.Attributes().Where(a => a.Name.NamespaceName.Length == 0 && !a.IsNamespaceDeclaration))
            if (attribute.Name.LocalName is not "DisplayName" && !attribute.Name.LocalName.Contains('.'))
                Attribute(element, attribute, parts);
        foreach (var child in element.Elements())
            if (child.Name.LocalName.Split('.') is [_, var slot])
                Slot(element, slot, child, parts);
            else
                Child(child, parts);
        // The CLI also lists members that the workflow does not set.
        foreach (var (key, member) in Members.Where(pair => pair.Key.StartsWith(element.Name.LocalName + ".", StringComparison.Ordinal)))
        {
            string label = member.Label ?? key[(element.Name.LocalName.Length + 1)..];
            if (parts.Arguments.Concat<IMemberModel>(parts.Properties).Any(set => set.DisplayName == label)) continue;
            if (member.Direction == ArgumentDirection.Property) parts.Properties.Add(Property(label, null));
            else parts.Arguments.Add(Argument(label, member.Type, member.Direction, null, null));
        }

        string type = Clr(element.Name.LocalName, element.Name.NamespaceName, element);
        string name = (string?)element.Attribute("DisplayName") ?? element.Name.LocalName;
        string? note = annotations ? (string?)element.Attribute(View + "Annotation.AnnotationText") : null, id = (string?)element.Attribute(IdRef);
        object? Get(string member) => member switch
        {
            "get_Type" => type,
            "get_Id" => id ?? name,
            "get_DisplayName" => name,
            "get_AnnotationText" => note,
            "get_Children" => parts.Children,
            "get_Properties" => parts.Properties,
            "get_Arguments" => parts.Arguments,
            "get_Variables" => parts.Variables,
            "get_DelegateArguments" => parts.Delegates,
            "get_States" => parts.States,
            "get_InternalArguments" => Array.Empty<IArgumentModel>(),
            "get_InternalProperties" => Array.Empty<IPropertyModel>(),
            _ => throw new NotSupportedException(member)
        };
        return element.Name.LocalName == "StateMachine"
            ? For<IStateMachineModel>((member, _) => Get(member)) : For<IActivityModel>((member, _) => Get(member));
    }

    private sealed class Parts
    {
        internal readonly List<IActivityModel> Children = [];
        internal readonly List<IPropertyModel> Properties = [];
        internal readonly List<IArgumentModel> Arguments = [];
        internal readonly List<IVariableModel> Variables = [];
        internal readonly List<IVariableModel> Delegates = [];
        internal readonly List<IStateModel> States = [];
    }

    private static void Attribute(XElement element, XAttribute attribute, Parts parts)
    {
        string value = attribute.Value;
        if (IsLoopCondition(element, attribute.Name.LocalName))
        {
            parts.Properties.Add(LoopCondition(IsExpression(value) ? "VisualBasicValue" : "Literal"));
            return;
        }
        Members.TryGetValue($"{element.Name.LocalName}.{attribute.Name.LocalName}", out var known);
        string label = known?.Label ?? attribute.Name.LocalName, type = known?.Type ?? "System.Object";
        if (known is { Direction: not ArgumentDirection.Property } || known is null && IsExpression(value))
        {
            var (expression, literal) = Text(value, type);
            parts.Arguments.Add(Argument(label, type, known?.Direction ?? ArgumentDirection.In, expression, literal));
        }
        else
            parts.Properties.Add(Property(label, value == "{x:Null}" ? null : value));
    }

    private void Slot(XElement owner, string slot, XElement content, Parts parts)
    {
        string label = Members.GetValueOrDefault($"{owner.Name.LocalName}.{slot}")?.Label ?? slot;
        var items = content.Elements().ToArray();
        // <Dictionary> can surround the entries, and <List> the rows of Multiple Assign.
        if (items is [{ } only] && (only.Name.LocalName == "Dictionary" || slot == "AssignOperations" && only.Name.LocalName == "List"))
            items = only.Elements().ToArray();
        if (slot == "Variables")
            parts.Variables.AddRange(items.Select(Variable));
        else if (IsLoopCondition(owner, slot) && items is [{ } condition])
            parts.Properties.Add(LoopCondition(condition.Name.LocalName));
        // We do not know which form Studio uses for a row. An activity is the other one.
        else if (slot == "AssignOperations" && nested)
            parts.Properties.Add(Property(label, null, items.Select(row => Property(row.Name.LocalName, null, arguments: row.Elements()
                .Select(member => Argument(member.Elements().Single(), member.Name.LocalName.Split('.')[1])).ToArray())).ToArray()));
        else if (items.Length > 0 && items.All(item => item.Attribute(X + "Key") is not null && item.Name.LocalName.EndsWith("Argument", StringComparison.Ordinal)))
        {
            var entries = items.Select(item => Argument(item, item.Attribute(X + "Key")!.Value)).ToArray();
            if (nested)
                parts.Properties.Add(Property(label, null, arguments: entries));
            else
                parts.Arguments.AddRange(entries);
        }
        else if (items is [{ Name.LocalName: "InArgument" or "OutArgument" or "InOutArgument" } argument])
            parts.Arguments.Add(Argument(argument, label, owner.Name.LocalName == "Assign" && owner.Attribute(X + "TypeArguments") is null
                ? Members.GetValueOrDefault($"Assign.{slot}")?.Type : null));
        else if (Slots.Contains(slot) || items.Any(item => Wrappers.Contains(item.Name.LocalName)))
            foreach (var item in items)
                Child(item, parts);
        else if (items is [{ Name.LocalName: "CSharpValue" or "VisualBasicValue" } value])
        {
            var (expression, literal) = Content(value);
            parts.Arguments.Add(Argument(label, "System.Object", ArgumentDirection.In, expression, literal));
        }
        else if (items.Length == 0)
            parts.Properties.Add(Property(label, content.Value));
        else
            parts.Properties.Add(Property(label, null, items.Take(50).Select(item => Nested(item, 1)).ToArray()));
    }

    // The property is an activity, and the model has only its name. An If has an argument with the expression instead.
    private static bool IsLoopCondition(XElement owner, string member) => member == "Condition"
        && owner.Name.LocalName is "While" or "DoWhile" or "InterruptibleWhile" or "InterruptibleDoWhile";

    private static IPropertyModel LoopCondition(string activity) =>
        Property("Condition", $": {activity}<Boolean>", type: "System.Activities.Activity`1[[System.Boolean, System.Private.CoreLib]], System.Activities");

    // Data of an activity, such as the target of a click.
    private static IPropertyModel Nested(XElement item, int depth) => Property(item.Name.LocalName, item.HasElements ? null : item.Value,
        item.Attributes().Where(a => a.Name.NamespaceName.Length == 0 && !a.IsNamespaceDeclaration).Select(a => Property(a.Name.LocalName, a.Value))
            .Concat(depth > 3 ? [] : item.Elements().Take(50).Select(child => Nested(child, depth + 1))).ToArray());

    private void Child(XElement item, Parts parts)
    {
        if (item.Name.Namespace == X || item.Name.LocalName is "WorkflowViewStateService.ViewState")
            return;
        if (item.Name.LocalName is "DelegateInArgument" or "DelegateOutArgument")
            parts.Delegates.Add(Variable(item));
        else if (!Wrappers.Contains(item.Name.LocalName))
            parts.Children.Add(Activity(item));
        else
        {
            var variables = item.Elements().Where(e => e.Name.LocalName.EndsWith(".Variables", StringComparison.Ordinal)).Elements().Select(Variable).ToArray();
            if (item.Name.LocalName is "State")
                parts.States.Add(For<IStateModel>((member, _) => member switch
                {
                    "get_Variables" => variables,
                    "get_Transitions" => Array.Empty<ITransition>(),
                    _ => throw new NotSupportedException(member)
                }));
            foreach (var child in item.Elements())
                if (child.Name.LocalName.EndsWith(".Variables", StringComparison.Ordinal))
                    continue;
                else if (child.Name.LocalName.Contains('.'))
                    foreach (var grandchild in child.Elements().Where(e => e.Name.LocalName is not ("CSharpValue" or "VisualBasicValue" or "Literal")))
                        Child(grandchild, parts);
                else
                    Child(child, parts);
        }
    }

    private static IVariableModel Variable(XElement item)
    {
        string name = (string?)item.Attribute("Name") ?? "", type = Clr((string?)item.Attribute(X + "TypeArguments") ?? "x:Object", item);
        var content = item.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith(".Default", StringComparison.Ordinal))?.Elements().FirstOrDefault();
        var (value, literal) = content is null ? Text((string?)item.Attribute("Default"), type) : Content(content);
        return For<IVariableModel>((member, _) => member switch
        {
            "get_DisplayName" => name,
            "get_Type" => type + ", System.Private.CoreLib",
            "get_DefaultValue" => value,
            "get_HasLiteralExpression" => literal,
            _ => throw new NotSupportedException(member)
        });
    }

    private static IArgumentModel Argument(XElement item, string label, string? type = null)
    {
        var (expression, literal) = Content(item);
        return Argument(label, type ?? Clr((string?)item.Attribute(X + "TypeArguments") ?? "x:Object", item), item.Name.LocalName switch
        {
            "OutArgument" => ArgumentDirection.Out, "InOutArgument" => ArgumentDirection.InOut, _ => ArgumentDirection.In,
        }, expression, literal);
    }

    private static IArgumentModel Argument(string label, string type, ArgumentDirection direction, string? expression, bool? literal,
        string? defaultValue = null) => For<IArgumentModel>((member, _) => member switch
        {
            "get_DisplayName" => label,
            "get_Type" => type + ", System.Private.CoreLib",
            "get_Direction" => direction,
            "get_DefinedExpression" => expression,
            "get_HasLiteralExpression" => literal,
            "get_DefaultValue" => defaultValue,
            _ => throw new NotSupportedException(member)
        });

    private static IPropertyModel Property(string label, string? value, IPropertyModel[]? properties = null, IArgumentModel[]? arguments = null,
        string type = "System.String, System.Private.CoreLib") =>
        For<IPropertyModel>((member, _) => member switch
        {
            "get_DisplayName" => label,
            "get_Type" => type,
            "get_DefinedExpression" => value,
            "get_HasLiteralExpression" => null,
            "get_Properties" => properties ?? [],
            "get_Arguments" => arguments ?? [],
            "get_InternalArguments" => Array.Empty<IArgumentModel>(),
            _ => throw new NotSupportedException(member)
        });

    private static bool IsExpression(string value) => value.Length > 1 && value[0] == '[' && value[^1] == ']';

    // The model puts a Literal<string> between quotes and marks nothing else as a literal.
    private static (string? Expression, bool? Literal) Text(string? value, string type) =>
        value is null or "{x:Null}" ? (null, null)
        : IsExpression(value) ? (value[1..^1], false)
        : type is "System.String" or "System.Object" ? ($"\"{value}\"", true) : (value, false);

    private static (string? Expression, bool? Literal) Content(XElement item) => item.Name.LocalName switch
    {
        "CSharpValue" or "CSharpReference" => (item.Value, false),
        "VisualBasicValue" or "VisualBasicReference" => ((string?)item.Attribute("ExpressionText"), false),
        "Literal" => Text((string?)item.Attribute("Value") ?? item.Value, Clr((string?)item.Attribute(X + "TypeArguments") ?? "x:String", item)),
        _ when item.Elements().FirstOrDefault(e => !e.Name.LocalName.Contains('.')) is { } value => Content(value),
        _ => Text(item.Value.Length == 0 ? null : item.Value, Clr((string?)item.Attribute(X + "TypeArguments") ?? "x:String", item)),
    };

    private static string Clr(string name, XElement scope)
    {
        // s:Nullable(x:Int32) is Nullable`1[[System.Int32, ...]].
        string[] names = name.TrimEnd(')').Split('(', 2), parts = names[0].Split(':', 2);
        string suffix = names is [_, var argument] && !argument.Contains(',') ? $"`1[[{Clr(argument, scope)}, System.Private.CoreLib]]" : "";
        return parts is [var prefix, var local] && scope.GetNamespaceOfPrefix(prefix) is { } space
            ? Clr(local, space.NamespaceName, null) + suffix : "System.Object";
    }

    private static string Clr(string name, string space, XElement? generic)
    {
        string suffix = generic?.Attribute(X + "TypeArguments") is { } arguments
            ? $"`1[[{Clr(arguments.Value.Split(',')[0], generic)}, System.Private.CoreLib]]" : "";
        string prefix = space.StartsWith("clr-namespace:", StringComparison.Ordinal) ? space[14..].Split(';')[0]
            : space == X.NamespaceName ? "System"
            : space == Statements ? "System.Activities.Statements"
            : Namespaces.GetValueOrDefault(name, "UiPath.Core.Activities");
        return $"{prefix}.{name}{suffix}";
    }
}
