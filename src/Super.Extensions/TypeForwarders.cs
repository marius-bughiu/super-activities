using System.Runtime.CompilerServices;
using Super.Extensions;

// Resolve extensions built against the runtime before the contract package split.
[assembly: TypeForwardedTo(typeof(ISink))]
[assembly: TypeForwardedTo(typeof(SinkEvent))]
[assembly: TypeForwardedTo(typeof(SuperExtensionAttribute))]
[assembly: TypeForwardedTo(typeof(ActivityState))]
[assembly: TypeForwardedTo(typeof(RunOutcome))]
