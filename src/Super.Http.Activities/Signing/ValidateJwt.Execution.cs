using System.Activities;
using System.Security.Cryptography;
using Super.Extensions;
using Super.Shared;

namespace Super.Http.Activities;

public sealed partial class ValidateJwt
{
    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    // Where the one trusted key comes from. Never a record: its generated ToString would include the secret.
    private sealed class Source
    {
        internal byte[]? Secret { get; init; }
        internal JwtKeySet? Keys { get; init; }
        internal Uri? Address { get; init; }
        internal HttpProfile? Profile { get; init; }
    }

    private JwtRules ReadRules(ActivityContext context)
    {
        string issuer = Issuer.Get(context), audience = Audience.Get(context);
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(audience))
            throw new SignatureSettingsException("Set the issuer and the audience that you expect.");
        return new()
        {
            Algorithms = JwtRules.Allow(AllowedAlgorithms.Get(context)), Issuer = issuer, Audience = audience,
            ToleranceSeconds = SigningInput.Seconds(ClockToleranceSeconds?.Get(context), 60, 0, 600, "The clock tolerance")
        };
    }

    private Source ReadSource(ActivityContext context, JwtAlgorithm[] algorithms)
    {
        string? address = JwksUrl?.Get(context), key = PublicKey?.Get(context), secret = OAuthEndpoint.Read(Secret?.Get(context));
        bool remote = !string.IsNullOrWhiteSpace(address), local = !string.IsNullOrWhiteSpace(key);
        if ((remote ? 1 : 0) + (local ? 1 : 0) + (secret != null ? 1 : 0) != 1)
            throw new SignatureSettingsException("Set one key: a key set URL, a public key or a shared secret.");
        if (algorithms[0].IsSecret() != (secret != null))
            throw new SignatureSettingsException("The key does not match the algorithms. HS algorithms need a shared secret, the others a public key.");
        // The longest hash in the list decides.
        if (secret != null) return new() { Secret = JwtAlgorithms.Secret(algorithms.Max(), secret, SecretEncoding) };
        if (local)
        {
            var keys = key!.TrimStart().StartsWith('{')
                ? JwtKeySet.Parse(System.Text.Encoding.UTF8.GetBytes(key)) ??
                    throw new SignatureSettingsException("The JSON has no usable public signature key.")
                : new([JwtPublicKey.FromPem(key)]);
            // Such a key can never accept a token. That is an error of the workflow and not of the token.
            if (!keys.Keys.Any(item => algorithms.Any(item.Fits)))
                throw new SignatureSettingsException("The public key does not match the allowed algorithms. RSA needs 2048 to 8192 bits, and each ES algorithm its own curve.");
            return new() { Keys = keys };
        }
        try { return new() { Address = OAuthEndpoint.Https(address), Profile = SigningInput.Profile(context) }; }
        catch (OAuthFailure) { throw new SignatureSettingsException("The key set URL is not an HTTPS address, or it contains a space, a user name or a fragment."); }
    }

    private static async Task<JwtToken> CheckAsync(string text, JwtRules rules, Source source, CancellationToken cancellation)
    {
        var token = JwtToken.Read(text, rules.Algorithms);
        bool matches = source switch
        {
            { Secret: { } secret } => CryptographicOperations.FixedTimeEquals(
                JwtAlgorithms.Hmac(token.Algorithm.Hash(), secret, token.Data), token.Signature),
            { Keys: { } keys } => keys.Verify(token),
            _ => await JwksCache.Shared.VerifyAsync(token, source.Address!, source.Profile!, cancellation).ConfigureAwait(false)
        };
        if (!matches)
            throw new SignatureRejectedException("No trusted key matches the signature of the token.");
        token.CheckClaims(rules, DateTimeOffset.UtcNow);
        return token;
    }

    /// <inheritdoc />
    protected override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        var rules = ReadRules(context);
        var source = ReadSource(context, rules.Algorithms);
        string text = Token.Get(context);
        var cancellation = new CancellationTokenSource();
        context.UserState = cancellation;
        var done = new TaskCompletionSource<JwtToken>(state, TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try { done.TrySetResult(await CheckAsync(text, rules, source, cancellation.Token).ConfigureAwait(false)); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { done.TrySetCanceled(cancellation.Token); }
            catch (Exception ex) when (ex is SignatureRejectedException or SignatureSettingsException) { done.TrySetException(ex); }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                done.TrySetException(new SignatureSettingsException("Cannot check the token."));
            }
            callback(done.Task);
        });
        return done.Task;
    }

    /// <inheritdoc />
    protected override void Cancel(AsyncCodeActivityContext context) => ((CancellationTokenSource)context.UserState).Cancel();

    /// <inheritdoc />
    protected override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
    {
        using var cancellation = (CancellationTokenSource)context.UserState;
        if (context.IsCancellationRequested)
        {
            context.MarkCanceled();
            return;
        }
        JwtToken? token = null;
        SignatureRejectedException? problem = null;
        try { token = ((Task<JwtToken>)result).GetAwaiter().GetResult(); }
        catch (SignatureRejectedException ex) { problem = ex; }
        IsValid?.Set(context, token != null);
        FailureReason?.Set(context, problem?.Message ?? "");
        ClaimsJson?.Set(context, token?.ClaimsJson ?? "");
        HeaderJson?.Set(context, token?.HeaderJson ?? "");
        ExpiresAt?.Set(context, token?.ExpiresAt ?? DateTimeOffset.MinValue);
        if (problem != null && (ThrowOnInvalid?.Expression == null || ThrowOnInvalid.Get(context))) throw problem;
    }
}
