using System.Activities.DurableInstancing;
using System.Activities.Runtime.DurableInstancing;
using System.Runtime.Serialization;
using System.Xml;
using System.Xml.Linq;

namespace Super.TestFixtures;

/// <summary>
/// Fixture for sequential WorkflowApplication hosts. Saves the actual serialized executor so a load
/// cannot reuse the original host. <see cref="Export"/> and <see cref="Import"/> move a snapshot to
/// another process. No durable storage or owner recovery.
/// </summary>
public sealed class MemoryInstanceStore : InstanceStore
{
    private readonly Dictionary<Guid, byte[]> _snapshots = new();
    private readonly DataContractSerializer _serializer = new(typeof(Dictionary<string, object>),
        new DataContractSerializerSettings { PreserveObjectReferences = true, DataContractResolver = new SavedTypes() });
    private long _version;

    /// <summary>Fail one nonterminal unload before changing the saved snapshot or releasing its lock.</summary>
    public bool FailNextUnload { get; set; }

    /// <summary>The XML of the last saved state, with the names of all types that it needs.</summary>
    public string Export(Guid id) => System.Text.Encoding.UTF8.GetString(_snapshots[id]);

    /// <summary>Use a state that another store exported.</summary>
    public void Import(Guid id, string snapshot) => _snapshots[id] = System.Text.Encoding.UTF8.GetBytes(snapshot);

    // WorkflowApplication uses the asynchronous store API for the final unload, even
    // when the host explicitly called the synchronous Persist, Unload and Load methods.
    protected override IAsyncResult BeginTryCommand(InstancePersistenceContext context,
        InstancePersistenceCommand command, TimeSpan timeout, AsyncCallback callback, object state)
    {
        var result = new TaskCompletionSource<bool>(state);
        result.SetResult(TryCommand(context, command, timeout));
        callback?.Invoke(result.Task);
        return result.Task;
    }

    protected override bool EndTryCommand(IAsyncResult result) => ((Task<bool>)result).GetAwaiter().GetResult();

    protected override bool TryCommand(InstancePersistenceContext context, InstancePersistenceCommand command,
        TimeSpan timeout)
    {
        var view = context.InstanceView;
        switch (command)
        {
            case CreateWorkflowOwnerCommand or CreateWorkflowOwnerWithIdentityCommand:
                context.BindInstanceOwner(Guid.NewGuid(), Guid.NewGuid());
                return true;
            case DeleteWorkflowOwnerCommand:
                return true;
            case SaveWorkflowCommand save:
                if (FailNextUnload && save.UnlockInstance && !save.CompleteInstance)
                {
                    FailNextUnload = false;
                    throw new InstancePersistenceException("Simulated retryable unload failure.");
                }
                if (!view.IsBoundToLock) context.BindAcquiredLock(++_version);
                if (save.CompleteInstance)
                {
                    _snapshots.Remove(view.InstanceId);
                    context.CompletedInstance();
                }
                else if (save.InstanceData.Count > 0)
                {
                    // Store the readable values only. XName keys are not data contracts.
                    var values = save.InstanceData
                        .Where(pair => !pair.Value.Options.HasFlag(InstanceValueOptions.WriteOnly))
                        .ToDictionary(pair => pair.Key.ToString(), pair => pair.Value.Value);
                    using var buffer = new MemoryStream();
                    _serializer.WriteObject(buffer, values);
                    _snapshots[view.InstanceId] = buffer.ToArray();
                    context.PersistedInstance(save.InstanceData);
                }
                if (save.UnlockInstance) context.InstanceHandle.Free();
                return true;
            case LoadWorkflowCommand:
            {
                if (!_snapshots.TryGetValue(view.InstanceId, out var saved))
                    throw new InvalidOperationException($"No saved workflow {view.InstanceId}.");
                if (!view.IsBoundToLock) context.BindAcquiredLock(++_version);
                using var input = new MemoryStream(saved, writable: false);
                var data = (Dictionary<string, object>)_serializer.ReadObject(input)!;
                context.LoadedInstance(InstanceState.Initialized,
                    data.ToDictionary(pair => XName.Get(pair.Key), pair => new InstanceValue(pair.Value)),
                    null, null, null);
                return true;
            }
            default:
                return false;
        }
    }

    // CoreWF's internal executor types are determined by the workflow. Tests load only snapshots
    // that a test wrote, so resolving any named type is safe here and nowhere else.
    private sealed class SavedTypes : DataContractResolver
    {
        private readonly XmlDictionary _names = new();

        public override bool TryResolveType(Type type, Type? declaredType, DataContractResolver knownTypeResolver,
            out XmlDictionaryString? typeName, out XmlDictionaryString? typeNamespace)
        {
            typeName = _names.Add(XmlConvert.EncodeLocalName(type.AssemblyQualifiedName!));
            typeNamespace = _names.Add("urn:super:test");
            return true;
        }

        public override Type ResolveName(string typeName, string? typeNamespace, Type? declaredType,
            DataContractResolver knownTypeResolver) =>
            Type.GetType(XmlConvert.DecodeName(typeName), throwOnError: true)!;
    }
}
