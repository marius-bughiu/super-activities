using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Super.Cli.Xaml;

namespace Super.Cli.Tests.Review;

/// <summary>
/// Writes the same workflow in another way. Each method changes one thing that has no effect on a run, so a
/// comparison with the original must stay empty.
/// </summary>
internal sealed class XamlRewriter(Random random)
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Wf = "http://schemas.microsoft.com/netfx/2009/xaml/activities";
    private static readonly XNamespace Sap = "http://schemas.microsoft.com/netfx/2009/xaml/activities/presentation";
    private static readonly XNamespace Sap2010 = "http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation";
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace Debug = "clr-namespace:System.Activities.Debugger.Symbol;assembly=System.Activities";
    private static readonly XNamespace Generic = "clr-namespace:System.Collections.Generic;assembly=System.Private.CoreLib";

    internal static readonly string[] Names =
    [
        nameof(ViewState), nameof(Prefixes), nameof(NamespaceOrder), nameof(AttributeOrder), nameof(ElementSyntax), nameof(AttributeSyntax),
        nameof(ExplicitContent), nameof(WhiteSpace), nameof(Comments), nameof(References), nameof(Definitions), nameof(MemberOrder), nameof(EntryOrder), nameof(Ids), nameof(Quotes), nameof(Markup)
    ];

    internal string Rewrite(string text, params string[] names)
    {
        var root = XDocument.Parse(text, LoadOptions.PreserveWhitespace).Root!;
        bool quotes = false;
        foreach (string name in names)
            switch (name)
            {
                case nameof(ViewState): ViewState(root); break;
                case nameof(Prefixes): Prefixes(root); break;
                case nameof(NamespaceOrder): NamespaceOrder(root); break;
                case nameof(AttributeOrder): AttributeOrder(root); break;
                case nameof(ElementSyntax): ElementSyntax(root); break;
                case nameof(AttributeSyntax): AttributeSyntax(root); break;
                case nameof(ExplicitContent): ExplicitContent(root); break;
                case nameof(WhiteSpace): WhiteSpace(root); break;
                case nameof(Comments): Comments(root); break;
                case nameof(References): References(root); break;
                case nameof(Definitions): Definitions(root); break;
                case nameof(MemberOrder): MemberOrder(root); break;
                case nameof(EntryOrder): EntryOrder(root); break;
                case nameof(Ids): Ids(root); break;
                case nameof(Quotes): quotes = true; break;
                case nameof(Markup): Markup(root); break;
                default: throw new ArgumentException(name);
            }
        return quotes ? Quotes(root) : root.ToString(SaveOptions.DisableFormatting);
    }

    private bool Chance(double probability = 0.5) => random.NextDouble() < probability;

    // What a text in an element is for XAML.
    private static string Trimmed(string text) => string.Join(' ', text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

    private void ViewState(XElement root)
    {
        root.Descendants().Where(element => element.Name.Namespace == Sap && element.Name.LocalName == "WorkflowViewStateService.ViewState"
            || element.Name == Sap2010 + "WorkflowViewState.ViewStateManager").ToList().ForEach(element => element.Remove());
        foreach (var element in root.DescendantsAndSelf().Where(element => element.Attribute(Sap2010 + "WorkflowViewState.IdRef") != null).ToArray())
        {
            element.SetAttributeValue(Sap + "VirtualizedContainerService.HintSize", Chance(0.8) ? $"{random.Next(2000)},{random.Next(2000)}" : null);
            if (Chance(0.3))
                element.AddFirst(new XElement(Sap + "WorkflowViewStateService.ViewState",
                    new XElement(Generic + "Dictionary", new XAttribute(X + "TypeArguments", "x:String, x:Object"),
                        new XElement(X + "Boolean", new XAttribute(X + "Key", "IsExpanded"), Chance() ? "True" : "False"))));
        }
        if (Chance()) root.SetAttributeValue(Debug + "DebugSymbol.Symbol", "d2ZfZGVidWc=" + random.Next());
        // As Studio does. A robot has no designer and does not load the file without it.
        if (!root.DescendantsAndSelf().Any(element => element.Name.Namespace == Sap || element.Attributes().Any(attribute => attribute.Name.Namespace == Sap))) return;
        if (root.GetPrefixOfNamespace(Mc) == null) root.SetAttributeValue(XNamespace.Xmlns + "mc", Mc.NamespaceName);
        if (root.GetPrefixOfNamespace(Sap) == null) root.SetAttributeValue(XNamespace.Xmlns + "sap", Sap.NamespaceName);
        string[] ignorable = (root.Attribute(Mc + "Ignorable")?.Value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        root.SetAttributeValue(Mc + "Ignorable", string.Join(' ', ignorable.Union([root.GetPrefixOfNamespace(Sap)!])));
    }

    // A prefix also occurs inside type names, markup extensions and the list of ignorable namespaces.
    private void Prefixes(XElement root)
    {
        var names = new Dictionary<string, string>();
        // Only the activity itself knows that its property holds a type, as in Kind="local:Order".
        var kept = root.Descendants().Attributes("Kind").Select(kind => kind.Value).Concat(root.Descendants().Where(element => element.Name.LocalName.EndsWith(".Kind", StringComparison.Ordinal))
            .Select(element => element.Value)).Select(kind => kind.Trim().Split(':')[0]).ToHashSet();
        foreach (var element in root.DescendantsAndSelf().ToArray())
            foreach (var declaration in element.Attributes().Where(attribute => attribute.IsNamespaceDeclaration && attribute.Name.Namespace == XNamespace.Xmlns).ToArray())
            {
                string old = declaration.Name.LocalName;
                if (kept.Contains(old)) continue;
                if (!names.TryGetValue(old, out string? now)) names[old] = now = $"n{names.Count}{(char)('a' + random.Next(26))}";
                declaration.Remove();
                element.Add(new XAttribute(XNamespace.Xmlns + now, declaration.Value));
            }
        foreach (var attribute in root.DescendantsAndSelf().Attributes().Where(attribute => !attribute.IsNamespaceDeclaration).ToArray())
            if (attribute.Name == Mc + "Ignorable") attribute.Value = string.Join(' ', attribute.Value.Split(' ').Select(prefix => names.GetValueOrDefault(prefix, prefix)));
            else if (attribute.Name == X + "TypeArguments" || attribute.Name == "Type" && attribute.Parent!.Name == X + "Property" || IsMarkup(attribute)
                || attribute.Parent!.Name.Namespace == X && attribute.Parent.Name.LocalName is "Type" or "Static" or "Array")
                attribute.Value = Regex.Replace(attribute.Value, @"\b(\w+):(?=\w)", match => names.GetValueOrDefault(match.Groups[1].Value, match.Groups[1].Value) + ":");
    }

    private void NamespaceOrder(XElement root)
    {
        foreach (var element in root.DescendantsAndSelf())
        {
            var declarations = element.Attributes().Where(attribute => attribute.IsNamespaceDeclaration).ToArray();
            var others = element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration).ToArray();
            random.Shuffle(declarations);
            element.ReplaceAttributes(Chance() ? [.. declarations, .. others] : (object[])[.. others, .. declarations]);
        }
        // The same declaration further inside changes nothing. No reader of XAML accepts it on a property.
        var repeated = root.Attributes().Where(attribute => attribute.Name.Namespace == XNamespace.Xmlns).ToArray();
        foreach (var element in root.Descendants().Where(element => !element.Name.LocalName.Contains('.') && element.Name.Namespace != X && Chance(0.1)))
            foreach (var declaration in repeated.Where(declaration => element.Attribute(declaration.Name) == null && Chance())) element.Add(new XAttribute(declaration));
    }

    private void AttributeOrder(XElement root)
    {
        foreach (var element in root.DescendantsAndSelf())
        {
            var attributes = element.Attributes().ToArray();
            random.Shuffle(attributes);
            element.ReplaceAttributes(attributes);
        }
    }

    private void ElementSyntax(XElement root)
    {
        foreach (var element in root.DescendantsAndSelf().Where(element => !element.Name.LocalName.Contains('.') && element.Name.Namespace != X).ToArray())
            foreach (var attribute in element.Attributes().Where(attribute => attribute.Name.Namespace == XNamespace.None && !attribute.IsNamespaceDeclaration).ToArray())
            {
                string value = attribute.Value;
                // An element cannot hold markup in braces, and it loses some white space unless xml:space keeps it. A property cannot have xml:space.
                if (value.StartsWith('{') || value.Length == 0 || !Chance()) continue;
                bool exact = value == Trimmed(value);
                bool argument = attribute.Name.LocalName is "Message" && value.StartsWith('[');
                if (!exact && !argument) continue;
                var property = new XElement(element.Name.Namespace + $"{element.Name.LocalName}.{attribute.Name.LocalName}");
                XElement target = property;
                if (argument) property.Add(target = new XElement(Wf + "InArgument", new XAttribute(X + "TypeArguments", $"{root.GetPrefixOfNamespace(X)}:Object")));
                target.Add(Chance() ? new XCData(value) : new XText(value));
                if (argument && (!exact || Chance(0.2))) target.SetAttributeValue(XNamespace.Xml + "space", "preserve");
                attribute.Remove();
                element.AddFirst(property);
            }
    }

    private void AttributeSyntax(XElement root)
    {
        foreach (var argument in root.Descendants().Where(element => element.Name.Namespace == Wf && element.Name.LocalName is "InArgument" or "OutArgument" or "InOutArgument").ToArray())
        {
            var property = argument.Parent!;
            var owner = property.Parent;
            string text = argument.Value.Trim();
            // An attribute keeps the white space that an element loses, and braces mean markup there.
            if (text.StartsWith('{') || text.Split([' ', '\t', '\r', '\n']).Any(word => word.Length == 0) || text.Any(c => c is '\n' or '\t')) continue;
            if (argument.HasElements || argument.Value.Length == 0 || owner == null || property.Elements().Count() != 1 || !Chance()
                || property.Name.Namespace != owner.Name.Namespace || !property.Name.LocalName.StartsWith(owner.Name.LocalName + ".", StringComparison.Ordinal)
                || argument.Attributes().Any(attribute => attribute.Name != X + "TypeArguments")) continue;
            owner.SetAttributeValue(property.Name.LocalName[(owner.Name.LocalName.Length + 1)..], text);
            property.Remove();
        }
    }

    private void ExplicitContent(XElement root)
    {
        foreach (var (type, member) in new[] { ("Sequence", "Activities"), ("Flowchart", "Nodes"), ("StateMachine", "States"), ("ActivityAction", "Handler"), ("Catch", "Action"), ("FlowStep", "Action") })
            foreach (var element in root.DescendantsAndSelf(Wf + type).ToArray())
            {
                var items = element.Elements().Where(child => !child.Name.LocalName.Contains('.')).ToArray();
                if (items.Length == 0 || !Chance()) continue;
                foreach (var item in items) item.Remove();
                element.Add(new XElement(Wf + $"{type}.{member}", items));
            }
    }

    private void WhiteSpace(XElement root)
    {
        foreach (var element in root.DescendantsAndSelf().Where(element => element.HasElements).ToArray())
        {
            if (element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value))) continue;
            element.Nodes().OfType<XText>().ToList().ForEach(text => text.Remove());
            foreach (var child in element.Elements().ToArray())
                if (Chance()) child.AddBeforeSelf(new XText(new string('\n', random.Next(1, 3)) + new string(Chance() ? ' ' : '\t', random.Next(9))));
        }
        foreach (var element in root.Descendants().Where(element => !element.HasElements && element.Value.Length > 0 && element.Attribute(XNamespace.Xml + "space") == null))
            if (Chance()) element.Value = $"\n   {element.Value.Replace(" ", Chance() ? "  " : "\n\t")}  \n";
    }

    private void Comments(XElement root)
    {
        foreach (var element in root.DescendantsAndSelf().Where(_ => Chance(0.2)).ToArray()) element.AddFirst(new XComment(" note " + random.Next()));
    }

    private void References(XElement root)
    {
        var named = root.Descendants().Where(element => element.Attribute(X + "Name") != null).ToArray();
        // A test can have copied one of them.
        string[] old = [.. named.Select(element => element.Attribute(X + "Name")!.Value).Distinct()];
        int[] numbers = Enumerable.Range(100, old.Length).ToArray();
        random.Shuffle(numbers);
        var names = old.Zip(numbers).ToDictionary(pair => pair.First, pair => $"__ReferenceID{pair.Second}");
        foreach (var element in named) element.SetAttributeValue(X + "Name", names[element.Attribute(X + "Name")!.Value]);
        foreach (var text in root.Descendants(X + "Reference").Nodes().OfType<XText>())
            if (names.TryGetValue(text.Value.Trim(), out string? name)) text.Value = name;
        foreach (var attribute in root.DescendantsAndSelf().Attributes().Where(IsMarkup))
            attribute.Value = Regex.Replace(attribute.Value, @"(?<=:Reference\s+(?:Name\s*=\s*)?[\\'""]*)\w+(?!\s*=|\w)", match => names.GetValueOrDefault(match.Value, match.Value));
    }

    private static bool IsMarkup(XAttribute attribute) => !attribute.IsNamespaceDeclaration && attribute.Value.StartsWith('{') && !attribute.Value.StartsWith("{}", StringComparison.Ordinal);

    // The spaces, quotes and escapes of markup, the order of its named arguments, and an element instead.
    private void Markup(XElement root)
    {
        foreach (var attribute in root.DescendantsAndSelf().Attributes().Where(IsMarkup).ToArray())
        {
            var markup = MarkupExtension.Parse(attribute.Value, 1000)!;
            var owner = attribute.Parent!;
            string[] name = markup.Type.Split(':');
            // The only argument of the constructor sets a property of these types.
            string? only = owner.GetNamespaceOfPrefix(name[0]) != X ? null : name[^1] switch { "Null" => "", "Type" => "TypeName", "Static" => "Member", "Array" => "Type", _ => null };
            if (only != null && attribute.Name.Namespace == XNamespace.None && markup.Arguments.All(argument => argument.Value is string) && Chance(0.3))
            {
                attribute.Remove();
                owner.AddFirst(new XElement(owner.Name.Namespace + $"{owner.Name.LocalName}.{attribute.Name.LocalName}",
                    new XElement(X + name[^1], markup.Arguments.Select(argument => new XAttribute(argument.Name ?? only, argument.Value)))));
            }
            else attribute.Value = Write(markup);
        }

        string Write(MarkupExtension markup)
        {
            var named = markup.Arguments.Where(argument => argument.Name != null).ToArray();
            random.Shuffle(named);
            var arguments = markup.Arguments.Where(argument => argument.Name == null).Concat(named)
                .Select(argument => (argument.Name == null ? "" : $"{argument.Name}{Space()}={Space()}") + Value(argument.Value));
            return $"{{{Space()}{markup.Type}{(markup.Arguments.Count == 0 ? "" : " ")}{Space()}{string.Join($"{Space()},{Space()}", arguments)}{Space()}}}";
        }

        string Value(object value)
        {
            string text = value as string ?? Write((MarkupExtension)value);
            bool plain = value is string;
            if (!plain && Chance()) return text;
            if (plain && text.Length > 0 && text == text.Trim() && Chance()) return Regex.Replace(text, @"[\\,={}'""]", @"\$0");
            string quote = Chance() ? "'" : "\"";
            return quote + (plain && text.StartsWith('{') ? "{}" : "") + text.Replace(@"\", @"\\").Replace(quote, @"\" + quote) + quote;
        }

        string Space() => new(' ', Chance(0.7) ? 0 : random.Next(1, 3));
    }

    // A serializer defines an object where it meets it first. A new activity in front of it can move the definition.
    private void Definitions(XElement root)
    {
        foreach (var attribute in root.Descendants().Attributes().Where(attribute => Regex.IsMatch(attribute.Value, @"^\{\w+:Reference \w+\}$")).ToArray())
        {
            if (!Chance()) continue;
            attribute.Parent!.AddFirst(new XElement(attribute.Parent.Name.Namespace + $"{attribute.Parent.Name.LocalName}.{attribute.Name.LocalName}", new XElement(X + "Reference", attribute.Value.Split(' ')[1].TrimEnd('}'))));
            attribute.Remove();
        }
        foreach (var reference in root.Descendants(X + "Reference").ToArray())
        {
            string name = reference.Nodes().OfType<XText>().First().Value.Trim();
            if (!reference.Ancestors().Contains(root) || root.Descendants().FirstOrDefault(element => (string?)element.Attribute(X + "Name") == name) is not { } target || !Chance()) continue;
            // Only a reference without anything else can trade its place with the object.
            if (reference.DescendantsAndSelf().Attributes().Any(attribute => !attribute.IsNamespaceDeclaration && attribute.Name != X + "Key" && attribute.Name != XNamespace.Xml + "space")) continue;
            // A step can lead back to one that it is a part of. And only their places tell two equal objects apart.
            if (reference.Ancestors().Contains(target) || root.Descendants(target.Name).Count(other => Content(other) == Content(target)) > 1) continue;
            // An attribute keeps the white space that an element loses.
            string? first = reference.Element(X + "Key") is { } key ? Trimmed(key.Value) : null, second = (string?)target.Attribute(X + "Key");
            if (second != null && second != Trimmed(second)) continue;
            var definition = new XElement(target);
            definition.SetAttributeValue(X + "Key", first);
            target.ReplaceWith(new XElement(X + "Reference", name, second == null ? null : new XElement(X + "Key", second)));
            reference.ReplaceWith(definition);
        }

        // Another rewrite can have changed how the file spells one of them.
        static string Content(XElement element) => string.Join('\n', element.DescendantsAndSelf().Attributes()
            .Where(attribute => !attribute.IsNamespaceDeclaration && attribute.Name != X + "Name" && attribute.Name != X + "Key" && attribute.Name != XNamespace.Xml + "space").Select(attribute => attribute.Value)
            .Concat(element.DescendantNodes().OfType<XText>().Select(text => text.Value.Trim())).Where(value => value.Length > 0).Order(StringComparer.Ordinal));
    }

    // The order of properties, arguments and variables has no meaning. The order of activities has one.
    private void MemberOrder(XElement root)
    {
        foreach (var element in root.DescendantsAndSelf().ToArray())
        {
            bool free = element.Name.LocalName.EndsWith(".Variables", StringComparison.Ordinal) || element.Name == X + "Members";
            var members = element.Elements().Where(child => free || child.Name.LocalName.Contains('.')).ToArray();
            if (members.Length < 2) continue;
            foreach (var member in members) member.Remove();
            random.Shuffle(members);
            element.AddFirst(members);
        }
    }

    // The entries of a dictionary have no order, such as the cases of a Switch.
    // Only where the property certainly is a dictionary. A list ignores the keys of its entries and keeps their order.
    private void EntryOrder(XElement root)
    {
        foreach (var element in root.DescendantsAndSelf().Where(element => element.Name.LocalName is "Dictionary" or "Switch" or "FlowSwitch" or
                     "InvokeWorkflowFile.Arguments" or "InvokeCode.Arguments").ToArray())
        {
            var entries = element.Elements().Where(child => child.Attribute(X + "Key") != null || child.Element(X + "Key") != null).ToArray();
            var places = entries.Select(_ => new XElement("Place")).ToArray();
            foreach (var (entry, place) in entries.Zip(places)) entry.ReplaceWith(place);
            random.Shuffle(entries);
            foreach (var (entry, place) in entries.Zip(places)) place.ReplaceWith(entry);
        }
    }

    // A tool can number the activities again. Each one can then have the ID of another one with the same type.
    private void Ids(XElement root)
    {
        foreach (var type in root.Descendants().Attributes(Sap2010 + "WorkflowViewState.IdRef").GroupBy(id => id.Parent!.Name).ToArray())
        {
            string[] ids = [.. type.Select(id => id.Value)];
            random.Shuffle(ids);
            foreach (var (attribute, id) in type.Zip(ids)) attribute.Value = id;
        }
    }

    // Writes the file without a serializer, with other quotes, entities and empty elements.
    private string Quotes(XElement root)
    {
        // Reading the text again declares the namespaces of the elements that this class added.
        root = XElement.Parse(root.ToString(SaveOptions.DisableFormatting), LoadOptions.PreserveWhitespace);
        var result = new StringBuilder(Chance() ? "<?xml version='1.0'?>\n" : "");
        Write(root);
        return result.ToString();

        void Write(XElement element)
        {
            string name = Name(element.Name, element, attribute: false);
            result.Append('<').Append(name);
            foreach (var attribute in element.Attributes())
            {
                char quote = Chance() ? '\'' : '"';
                string label = attribute.IsNamespaceDeclaration ? attribute.Name == "xmlns" ? "xmlns" : "xmlns:" + attribute.Name.LocalName : Name(attribute.Name, element, attribute: true);
                result.Append(Chance(0.1) ? "\n  " : " ").Append(label).Append(Chance(0.1) ? " = " : "=").Append(quote).Append(Escape(attribute.Value, quote)).Append(quote);
            }
            if (!element.Nodes().Any() && Chance())
            {
                result.Append(Chance() ? "/>" : " />");
                return;
            }
            result.Append('>');
            foreach (var node in element.Nodes())
                if (node is XElement child) Write(child);
                else if (node is XText text) result.Append(Escape(text.Value, '\0'));
                else result.Append(node);
            result.Append("</").Append(name).Append(Chance(0.1) ? " >" : ">");
        }

        static string Name(XName name, XElement scope, bool attribute)
        {
            if (name.Namespace == XNamespace.None) return name.LocalName;
            if (name.Namespace == XNamespace.Xml) return "xml:" + name.LocalName;
            if (!attribute && scope.GetDefaultNamespace() == name.Namespace) return name.LocalName;
            return scope.GetPrefixOfNamespace(name.Namespace) + ":" + name.LocalName;
        }

        string Escape(string text, char quote)
        {
            var escaped = new StringBuilder();
            foreach (char c in text)
                escaped.Append(c == '<' ? "&lt;" : c == '&' ? Chance() ? "&amp;" : "&#38;" : c == quote ? $"&#{(int)c};" : c == '>' ? Chance() ? "&gt;" : ">"
                    : quote != '\0' && c is '\n' or '\r' or '\t' ? $"&#x{(int)c:X};" : char.IsAsciiLetter(c) && Chance(0.01) ? $"&#x{(int)c:X};" : c.ToString());
            return escaped.ToString().Replace("]]>", "]]&gt;");
        }
    }
}
