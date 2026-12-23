using System.Activities;
using System.Net;
using System.Xml.Linq;
using UiPath.Web.Activities.Http.Models;
using Xunit;

namespace Super.Activities.Tests
{
    /// <summary>Runs the Robot checks and the samples in simulated time with their published settings.</summary>
    public sealed class PollWorkflowTests
    {
        private static readonly HttpResponseSummary Running = Status("Running");
        private readonly ManualTimers _timers = new();

        [Fact]
        public async Task RobotFixtureVerifiesTheThirdValueAndTheTimeout()
        {
            Assert.Equal(
            [
                "Poll check 1", "Poll check 2", "Poll check 3",
                "Timeout check 1", "Timeout check 2", "Timeout check 3",
                "Poll Until reached its timeout of 00:00:05 without meeting the condition. Attempts: 3. Last value: 3.",
                "Poll checks passed"
            ], await Write(XDocument.Parse(WorkflowFile.Read("Poll/Main.xaml"))));
            Assert.Equal([1, 2, 2, 2, 1], _timers.Waits.Select(wait => wait.TotalSeconds));
        }

        [Fact]
        public async Task StopSignalInTheParallelBranchEndsTheWaitWithoutAnotherCheck() =>
            Assert.Equal(["Stop check 1", "Final check count 1"],
                await Write(WorkflowFile.StopAtFirstCheck("Poll/OrchestratorStop.xaml")));

        [Fact]
        public async Task FileSampleReturnsTheSizeOnceTheFileStopsGrowing()
        {
            var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            try
            {
                var job = WaitForFile(file);
                await job.RunToIdle();
                File.WriteAllText(file, "");
                await job.RunToIdle(_timers.Next());
                File.WriteAllText(file, "id");
                await job.RunToIdle(_timers.Next());
                File.AppendAllText(file, ",total");
                await job.RunToIdle(_timers.Next());
                job.Resume(_timers.Next());
                Assert.Equal(8L, (await job.Completed).Outputs["out_FileSize"]);
            }
            finally { File.Delete(file); }
        }

        [Fact]
        public async Task FileSampleTimesOutWithTheMissingFileAsCause()
        {
            var job = await WaitForFile(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())).RunToEnd(_timers);
            var error = Assert.IsType<TimeoutException>(job.TerminationException);
            Assert.EndsWith("of 00:05:00 without meeting the condition. Attempts: 150. No check returned a value.", error.Message);
            Assert.IsType<FileNotFoundException>(error.InnerException);
        }

        [Fact]
        public async Task JobSampleChecksAgainAfterTemporaryFailures()
        {
            var service = new JobService(_timers.Clock, Running, null, Status(HttpStatusCode.ServiceUnavailable),
                Status(HttpStatusCode.TooManyRequests), Status("Completed"));
            var job = await WaitForJob(service);
            Assert.Null(job.TerminationException);
            Assert.Equal(5, service.Requests.Count);
            Assert.All(service.Requests, request => Assert.Equal("https://jobs.example.invalid/v1/jobs/7%2F1", request.Url));
        }

        [Theory]
        [InlineData("Failed")]
        [InlineData("Canceled")]
        public async Task JobSampleStopsWaitingForAJobThatDidNotSucceed(string status)
        {
            var job = await WaitForJob(new(_timers.Clock, Status(status)));
            Assert.Equal($"The job ended with status {status}.",
                Assert.IsType<InvalidOperationException>(job.TerminationException).Message);
        }

        [Fact]
        public async Task JobSampleStopsAtOnceIfTheServiceRefusesTheRequest()
        {
            var service = new JobService(_timers.Clock, Status(HttpStatusCode.NotFound));
            var job = await WaitForJob(service);
            Assert.Equal("The job service returned HTTP 404.",
                Assert.IsType<InvalidOperationException>(job.TerminationException).Message);
            Assert.Single(service.Requests);
            Assert.Empty(_timers.Waits);
        }

        [Fact]
        public async Task JobSampleFollowsTheDocumentedScheduleUntilItsTimeout()
        {
            var service = new JobService(_timers.Clock, Running);
            var job = await WaitForJob(service);
            Assert.StartsWith("Poll Until reached its timeout of 00:10:00 ",
                Assert.IsType<TimeoutException>(job.TerminationException).Message);
            var start = service.Requests[0].Time;
            var times = service.Requests.Select(request => (request.Time - start).TotalSeconds).ToArray();
            Assert.Equal([0, 1, 3, 7, 15, 31, 61, 91], times.Take(8));
            Assert.Equal(571, times[^1]);
        }

        private async Task<string[]> Write(XDocument workflow)
        {
            using var output = new StringWriter();
            var job = await new Job(WorkflowFile.Compile(workflow), _timers, extensions: [output]).RunToEnd(_timers);
            Assert.Null(job.TerminationException);
            return output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        }

        private Job WaitForFile(string file) => new(
            WorkflowFile.Compile(XDocument.Parse(WorkflowFile.Read("Samples/WaitForFile.xaml"))), _timers,
            new Dictionary<string, object> { ["in_FilePath"] = file });

        private Task<WorkflowApplicationCompletedEventArgs> WaitForJob(JobService service)
        {
            // Only the HTTP activity is replaced. The rest of the sample runs unchanged.
            var sample = WorkflowFile.Read("Samples/WaitForJob.xaml")
                .Replace("assembly=UiPath.Web.Activities", "assembly=Super.Activities.Tests")
                .Replace("<AssemblyReference>UiPath.Web.Activities<", "<AssemblyReference>Super.Activities.Tests<");
            return new Job(WorkflowFile.Compile(XDocument.Parse(sample)), _timers,
                new Dictionary<string, object> { ["in_JobId"] = "7/1" }, service).RunToEnd(_timers);
        }

        private static HttpResponseSummary Status(string status) =>
            new() { StatusCode = HttpStatusCode.OK, TextContent = $$"""{"status":"{{status}}"}""" };

        private static HttpResponseSummary Status(HttpStatusCode code) => new() { StatusCode = code };
    }

    /// <summary>Returns the prepared responses in turn and repeats the last one.</summary>
    internal sealed class JobService(ManualClock clock, params HttpResponseSummary?[] responses)
    {
        internal List<(string Url, TimeSpan Time)> Requests { get; } = [];

        internal HttpResponseSummary? Get(string url)
        {
            Requests.Add((url, clock.Now));
            return responses[Math.Min(Requests.Count, responses.Length) - 1];
        }
    }
}

// The parts of UiPath.WebAPI.Activities 2.5.3 that the job sample uses.
namespace UiPath.Web.Activities.Http
{
    public sealed class NetHttpRequest : CodeActivity<HttpResponseSummary?>
    {
        public string? Method { get; set; }
        public InArgument<string> RequestUrl { get; set; } = new();
        public InArgument<bool> FollowRedirects { get; set; } = true;
        public InArgument<bool> EnableCookies { get; set; } = true;
        public InArgument<bool> SaveRawRequestResponse { get; set; } = false;
        public string? RetryPolicyType { get; set; }
        public InArgument<bool> ContinueOnError { get; set; } = true;

        protected override HttpResponseSummary? Execute(CodeActivityContext context) =>
            context.GetExtension<Super.Activities.Tests.JobService>().Get(RequestUrl.Get(context));
    }
}

namespace UiPath.Web.Activities.Http.Models
{
    public sealed class HttpResponseSummary
    {
        public HttpStatusCode StatusCode { get; init; }
        public string? TextContent { get; init; }
    }
}
