using System.Activities;
using System.Security;

// Inert stand-ins with the exact public type names that tools/siem checks in the real packages.
// They have the properties that samples/security-events/Main.xaml sets or that the privacy tests need.
namespace UiPath.Core.Activities
{
    public sealed class GetRobotCredential : CodeActivity
    {
        internal const string DefaultUser = "synthetic-user", DefaultSecret = "synthetic-password";
        internal string User { get; init; } = DefaultUser;
        internal string Secret { get; init; } = DefaultSecret;
        public InArgument<string> AssetName { get; set; } = new();
        public InArgument<string> FolderPath { get; set; } = new();
        public OutArgument<string> Username { get; set; } = new();
        public OutArgument<SecureString> Password { get; set; } = new();

        protected override void Execute(CodeActivityContext context)
        {
            Username.Set(context, User);
            Password.Set(context, GetSecret.Protect(Secret));
        }
    }

    public sealed class GetRobotAsset : CodeActivity
    {
        internal string Text { get; init; } = "value";
        public InArgument<string> AssetName { get; set; } = new();
        public InArgument<string> FolderPath { get; set; } = new();
        public OutArgument<string> Value { get; set; } = new();
        protected override void Execute(CodeActivityContext context) => Value.Set(context, Text);
    }

    public sealed class GetSecret : CodeActivity
    {
        internal string Text { get; init; } = "secret";
        public InArgument<string> AssetName { get; set; } = new();
        public InArgument<string> FolderPath { get; set; } = new();
        public OutArgument<SecureString> Secret { get; set; } = new();
        protected override void Execute(CodeActivityContext context) => Secret.Set(context, Protect(Text));

        internal static SecureString Protect(string text)
        {
            var value = new SecureString();
            foreach (char c in text) value.AppendChar(c);
            value.MakeReadOnly();
            return value;
        }
    }

    public sealed class StartProcess : CodeActivity
    {
        internal Exception? Error { get; init; }
        public InArgument<string> FileName { get; set; } = new();
        public InArgument<string> Arguments { get; set; } = new();
        protected override void Execute(CodeActivityContext context)
        {
            if (Error != null) throw Error;
        }
    }
}

namespace UiPath.Activities.System
{
    public sealed class GetUsernamePasswordX : CodeActivity
    {
        public InArgument<string> CredentialName { get; set; } = new();
        public InArgument<string> OrchestratorCredentialName { get; set; } = new();
        public InArgument<string> OrchestratorFolderPath { get; set; } = new();
        protected override void Execute(CodeActivityContext context) { }
    }
}

namespace UiPath.Credentials.Activities
{
    public sealed class GetSecureCredential : CodeActivity
    {
        public InArgument<string> Target { get; set; } = new();
        protected override void Execute(CodeActivityContext context) { }
    }
}

namespace UiPath.Web.Activities.Http
{
    public sealed class NetHttpRequest : CodeActivity
    {
        public string? Method { get; set; }
        public InArgument<string> RequestUrl { get; set; } = new();
        public InArgument<string> OAuthToken { get; set; } = new();
        public InArgument<SecureString> Certificate { get; set; } = new();
        public OutArgument<string> Response { get; set; } = new();
        protected override void Execute(CodeActivityContext context) => Response.Set(context, "response body");
    }
}

namespace UiPath.Mail.SMTP.Activities
{
    public sealed class SendMail : CodeActivity
    {
        public InArgument<string> Server { get; set; } = new();
        public InArgument<int> Port { get; set; } = new();
        public InArgument<string> From { get; set; } = new();
        public InArgument<string> To { get; set; } = new();
        public InArgument<string> Subject { get; set; } = new();
        public InArgument<string> Body { get; set; } = new();
        public InArgument<string> Password { get; set; } = new();
        protected override void Execute(CodeActivityContext context) { }
    }
}
