using System.Activities;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

// These are names shared by convention. The package has no binary dependency on either library.
namespace UiPath.Core
{
    internal class BusinessRuleException : Exception;
    internal sealed class SpecialCase : BusinessRuleException;
}

namespace Super.Coordination.Activities
{
    internal sealed class CircuitOpenException : Exception;
}

namespace Super.Activities.Tests
{
    public sealed class RetryFilterTests
    {
        private sealed class CircuitOpenException : Exception;
        private sealed class BusinessRuleException : Exception;
        private sealed class Fail(Exception failure, Action increment) : CodeActivity
        {
            protected override void Execute(CodeActivityContext context)
            {
                increment();
                throw failure;
            }
        }

        [Theory]
        [InlineData(true, 1)]
        [InlineData(false, 3)]
        public void BusinessExceptionKeepsItsIdentity(bool stop, int expected)
        {
            var attempts = 0;
            var failure = new UiPath.Core.BusinessRuleException();
            var scope = new RetryWithBackoff
            {
                Body = new ActivityAction { Handler = new Fail(failure, () => attempts++) },
                StopOnBusinessException = stop,
                RetryOn = "System.Exception",
                InitialDelay = TimeSpan.Zero
            };
            Assert.Same(failure, Assert.Throws<UiPath.Core.BusinessRuleException>(
                () => WorkflowInvoker.Invoke(scope, TimeSpan.FromSeconds(5))));
            Assert.Equal(expected, attempts);
        }

        [Fact]
        public void BusinessAndCircuitFiltersUseExactNames()
        {
            Assert.True(RetryFilter.Allows(new BusinessRuleException(), null, null, true));
            Assert.True(RetryFilter.Allows(new CircuitOpenException(), "", null, true));
            Assert.False(RetryFilter.Allows(new UiPath.Core.SpecialCase(), null, null, true));
            Assert.False(RetryFilter.Allows(new Coordination.Activities.CircuitOpenException(), null, null, false));
            Assert.False(RetryFilter.Allows(new TaskCanceledException(), "System.Exception", null, false));
        }

        [Fact]
        public void OnlyBusinessAndFatalErrorsOutrankACancellation()
        {
            Assert.True(RetryFilter.IsBusinessOrFatal(new IOException("wrapped", new UiPath.Core.SpecialCase())));
            Assert.True(RetryFilter.IsBusinessOrFatal(new AggregateException(new TaskCanceledException(), new AccessViolationException())));
            Assert.False(RetryFilter.IsBusinessOrFatal(new BusinessRuleException()));
            Assert.False(RetryFilter.IsBusinessOrFatal(new Coordination.Activities.CircuitOpenException()));
            Assert.False(RetryFilter.IsBusinessOrFatal(new TaskCanceledException("HTTP timeout", new TimeoutException())));
        }

        [Fact]
        public void FatalErrorsAreNeverEligible()
        {
            foreach (var fatal in new Exception[]
            {
                new OutOfMemoryException(), new InsufficientMemoryException(), new StackOverflowException(),
                new AccessViolationException(), (Exception)RuntimeHelpers.GetUninitializedObject(typeof(ThreadAbortException))
            })
            {
                Assert.False(RetryFilter.Allows(fatal, "System.Exception", null, false));
                Assert.False(RetryFilter.Allows(new TypeInitializationException("Type", fatal), null, null, false));
                Assert.False(RetryFilter.Lists(new TargetInvocationException(fatal), "System.Exception"));
            }
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData(" ,;\r\n", false)]
        [InlineData("System.ArgumentException", false)]
        [InlineData("System.ArgumentException;System.IO.IOException", true)]
        public void OnlyNamedTypesAreListed(string? types, bool expected)
        {
            Assert.Equal(expected, RetryFilter.Lists(new FileNotFoundException(), types));
            Assert.False(RetryFilter.Lists(new IOException("wrapped", new UiPath.Core.SpecialCase()), types));
        }

        [Fact]
        public void MatchesAnyCauseButAnExclusionWinsAcrossTheEntireChain()
        {
            var io = new FileNotFoundException();
            var aggregate = new AggregateException(io, io, new TargetInvocationException(new UiPath.Core.SpecialCase()));
            const string filter = " System.ArgumentException, \r\nSystem.IO.IOException ;\n";
            Assert.True(RetryFilter.Allows(aggregate, filter, null, false));
            Assert.False(RetryFilter.Allows(aggregate, filter, null, true));
            Assert.False(RetryFilter.Allows(aggregate, filter, "UiPath.Core.BusinessRuleException", false));
            Assert.False(RetryFilter.Allows(io, "System.IO.ioexception", null, true));
            Assert.False(RetryFilter.Allows(new Exception(), filter, "", false));
        }
    }
}
