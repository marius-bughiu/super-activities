using System.Activities;
using System.Activities.Hosting;
using System.Activities.Tracking;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

/// <summary>Check the actual runtime assembly loaded by the test host, including in the CoreWF canary.</summary>
public sealed class WorkflowContractTests
{
    private static readonly IHookMemberResolver Resolver = ReflectionHookMemberResolver.Instance;

    [Fact]
    public void ReloadCanReadTheCurrentHostsWorkflowExtensions()
    {
        var host = Resolver.FindField(typeof(WorkflowInstanceProxy), "_instance");
        Assert.True(host?.FieldType == typeof(WorkflowInstance),
            "WorkflowInstanceProxy._instance must hold a WorkflowInstance.");

        var lookup = Resolver.FindMethod(typeof(WorkflowInstance), "GetExtension");
        Assert.True(lookup is { IsGenericMethodDefinition: true } && lookup.GetParameters().Length == 0 &&
                    lookup.GetGenericArguments() is [var result] && lookup.ReturnType == result,
            "WorkflowInstance.GetExtension<T>() must be parameterless and return T.");
        Assert.Equal(typeof(IExecutorRuntime), lookup.MakeGenericMethod(typeof(IExecutorRuntime)).ReturnType);
    }

    [Fact]
    public void ExecutorLeadsToTheWorkflowHost()
    {
        var executor = Resolver.FindField(typeof(ActivityContext), "_executor");
        Assert.True(executor?.FieldType.FullName == "System.Activities.Runtime.ActivityExecutor",
            "ActivityContext._executor must hold an ActivityExecutor.");
        var host = Resolver.FindField(executor.FieldType, "_host");
        Assert.True(host?.FieldType == typeof(WorkflowInstance),
            "ActivityExecutor._host must hold a WorkflowInstance.");
    }

    [Fact]
    public void HostExposesTheRootAndTrackingSwitch()
    {
        var root = Resolver.FindProperty(typeof(WorkflowInstance), "WorkflowDefinition");
        Assert.True(root?.PropertyType == typeof(Activity) && root.GetGetMethod(true) != null &&
                    root.GetIndexParameters().Length == 0,
            "WorkflowInstance.WorkflowDefinition must be a readable Activity property.");

        var flag = Resolver.FindProperty(typeof(WorkflowInstance), "HasTrackingParticipant");
        Assert.True(flag?.PropertyType == typeof(bool) && flag.GetIndexParameters().Length == 0,
            "WorkflowInstance.HasTrackingParticipant must be a Boolean property.");
        Assert.True(flag.GetGetMethod(true) != null, "WorkflowInstance.HasTrackingParticipant needs a getter.");
        Assert.True(flag.GetSetMethod(true) != null, "WorkflowInstance.HasTrackingParticipant needs a setter.");
    }

    [Fact]
    public void HostAcceptsANewProviderAndTrackingParticipant()
    {
        var field = Resolver.FindField(typeof(WorkflowInstance), "_trackingProvider");
        Assert.True(field?.FieldType.FullName == "System.Activities.Tracking.TrackingProvider" && !field.IsInitOnly,
            "WorkflowInstance._trackingProvider must be a writable TrackingProvider field.");

        // LiveExecutionHook uses Activator.CreateInstance, which can only see public constructors here.
        var provider = field.FieldType;
        Assert.True(!provider.IsAbstract && provider.GetConstructors().Any(c =>
                c.GetParameters() is [var parameter] && parameter.ParameterType == typeof(Activity)),
            "TrackingProvider(Activity) must be a public constructor on a concrete type.");

        var add = Resolver.FindMethod(provider, "AddParticipant");
        Assert.True(add?.ReturnType == typeof(void) && !add.ContainsGenericParameters &&
                    add.GetParameters() is [var argument] && argument.ParameterType == typeof(TrackingParticipant),
            "TrackingProvider.AddParticipant must accept one TrackingParticipant and return void.");
    }
}
