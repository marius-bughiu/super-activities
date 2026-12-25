using Confluent.Kafka;
using Super.Messaging.Activities;
using Super.Shared;

namespace Super.Messaging.Kafka.Activities;

/// <summary>Finds librdkafka in the NuGet package folder when the host does not.</summary>
internal static class KafkaNative
{
    private const string Package = "librdkafka.redist";
    private static readonly string Extension = OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so";

    /// <summary>Runs the client's own loader with this search as a fallback.</summary>
    internal static void EnsureLoaded(Func<bool> load)
    {
        // The client asks for librdkafka and, on Linux, for a variant when the first one cannot be loaded.
        NativePackage.Attach(typeof(Library).Assembly, Package,
            static name => name.EndsWith("librdkafka", StringComparison.Ordinal) ? name + Extension : null);
        try { load(); }
        catch (Exception ex) when (NativePackage.IsMissing(ex))
        {
            throw new BrokerException($"Kafka needs the native library librdkafka, which could not be loaded. Restore " +
                $"the package {Package} and check that it contains runtimes/{NativePackage.Rid}/native. There is no build for Windows on ARM.", NativePackage.Rid);
        }
    }
}
