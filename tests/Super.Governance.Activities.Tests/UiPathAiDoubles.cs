using System.Activities;

// Stand-ins with the type and property names of the UiPath activities. The counter compares names only.
namespace UiPath.IntegrationService.Activities.Runtime.Activities
{
    public sealed class ConnectorActivity : CodeActivity
    {
        public string? Configuration { get; set; }
        public string? UiPathActivityTypeId { get; set; }
        public bool Fails { get; set; }

        protected override void Execute(CodeActivityContext context)
        {
            if (Fails) throw new TimeoutException("synthetic");
        }
    }
}

namespace UiPath.Web.Activities.Http
{
    public sealed class NetHttpRequest : CodeActivity
    {
        public InArgument<string> RequestUrl { get; set; } = new();
        public bool Fails { get; set; }

        protected override void Execute(CodeActivityContext context)
        {
            if (Fails) throw new TimeoutException("synthetic");
        }
    }
}

namespace UiPath.Activities.System.Jobs
{
    public sealed class RunJob : CodeActivity
    {
        public InArgument<string> ProcessName { get; set; } = new();

        protected override void Execute(CodeActivityContext context) { }
    }
}

namespace UiPath.IntelligentOCR.StudioWeb.Activities
{
    public sealed class ExtractDocumentDataWithDocumentData<T> : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) { }
    }
}
