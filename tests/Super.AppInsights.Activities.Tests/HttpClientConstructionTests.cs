using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Super.Extensions;
using Xunit;

#if SUPER_CLI
namespace Super.Cli.Tests;
#else
namespace Super.AppInsights.Activities.Tests;
#endif

public sealed class HttpClientConstructionTests
{
    [Theory]
    [InlineData("Super.Extensions.Core")]
#if SUPER_CLI
    [InlineData("Super.Cli")]
#else
    [InlineData("Super.Activities")]
    [InlineData("Super.Extensions.Abstractions")]
    [InlineData("Super.Extensions")]
    [InlineData("Super.AppInsights.Activities")]
    [InlineData("Super.Http.Activities")]
    [InlineData("Super.Coordination.Activities")]
    [InlineData("Super.Banking.Activities")]
    [InlineData("Super.Data.Activities")]
    [InlineData("Super.Edi.Activities")]
    [InlineData("Super.DataProtection.Activities")]
    [InlineData("Super.Mcp.Activities")]
    [InlineData("Super.Messaging.Activities")]
    [InlineData("Super.Messaging.Kafka.Activities")]
    [InlineData("Super.Messaging.RabbitMQ.Activities")]
    [InlineData("Super.Messaging.ServiceBus.Activities")]
    [InlineData("Super.OpenTelemetry.Activities")]
    [InlineData("Super.SecOps.Activities")]
    [InlineData("Super.Testing.Activities")]
#endif
    public void ShippingCodeCreatesClientsOnlyInTheSharedFactory(string assembly)
    {
        var product = Assembly.Load(assembly);
        var calls = ConstructorCalls(product, typeof(HttpClient));
        if (product == typeof(HttpProfile).Assembly)
            Assert.Equal(typeof(HttpProfile).FullName + ".Create", Assert.Single(calls));
        // This package does not depend on the shared factory. See docs/outbound-http.md.
        else if (assembly == "Super.Coordination.Activities")
            Assert.Equal("Super.Coordination.Activities.BlobStore..ctor", Assert.Single(calls));
        else
            Assert.Empty(calls);
    }

#if !SUPER_CLI
    [Fact]
    public void GuardDetectsAnAsyncTestReceiver()
    {
        // TestIngestion constructs the response after an await, in a generated state machine.
        Assert.Contains(ConstructorCalls(typeof(TestIngestion).Assembly, typeof(HttpResponseMessage)),
            site => site.Contains("ReceiveAsync", StringComparison.Ordinal));
    }
#endif

    // Aliases and target-typed new compile to the same constructor reference.
    // Read every method body, including nonpublic and compiler-generated types.
    private static IEnumerable<string> ConstructorCalls(Assembly assembly, Type target)
    {
        using var stream = File.OpenRead(assembly.Location);
        using var image = new PEReader(stream);
        var metadata = image.GetMetadataReader();
        var constructors = new HashSet<int>();
        foreach (var handle in metadata.MemberReferences)
        {
            var member = metadata.GetMemberReference(handle);
            if (member.Parent.Kind != HandleKind.TypeReference || !metadata.StringComparer.Equals(member.Name, ".ctor"))
                continue;
            var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
            if (metadata.StringComparer.Equals(type.Namespace, target.Namespace!) &&
                metadata.StringComparer.Equals(type.Name, target.Name))
                constructors.Add(MetadataTokens.GetToken((EntityHandle)handle));
        }
        if (constructors.Count == 0) yield break;

        foreach (var handle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(handle);
            var name = metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name);
            foreach (var methodHandle in type.GetMethods())
            {
                var method = metadata.GetMethodDefinition(methodHandle);
                if (method.RelativeVirtualAddress == 0) continue;
                var body = image.GetMethodBody(method.RelativeVirtualAddress);
                if (CallsConstructor(body.GetILReader(), constructors))
                    yield return name + "." + metadata.GetString(method.Name);
            }
        }
    }

    private static readonly Dictionary<int, OperandType> Operands = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(op => op.Value & 0xffff, op => op.OperandType);

    private static bool CallsConstructor(BlobReader il, HashSet<int> constructors)
    {
        while (il.RemainingBytes > 0)
        {
            int opcode = il.ReadByte();
            if (opcode == 0xfe) opcode = 0xfe00 | il.ReadByte();
            // A derived type calls the base constructor with call instead of newobj.
            if (opcode == OpCodes.Newobj.Value || opcode == OpCodes.Call.Value)
            {
                if (constructors.Contains(il.ReadInt32())) return true;
                continue;
            }

            // Skip complete operands. A token or a switch target can contain opcode bytes.
            int size = Operands[opcode] switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI or
                OperandType.InlineMethod or OperandType.InlineSig or OperandType.InlineString or
                OperandType.InlineTok or OperandType.InlineType or OperandType.ShortInlineR => 4,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => checked(4 * il.ReadInt32()),
                _ => throw new BadImageFormatException($"Unknown operand for IL opcode 0x{opcode:X}.")
            };
            il.Offset += size;
        }
        return false;
    }
}
