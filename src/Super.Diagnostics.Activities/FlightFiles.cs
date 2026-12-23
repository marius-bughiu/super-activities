using System.Text.Json;
using Super.Extensions;

namespace Super.Diagnostics.Activities;

internal static class FlightFiles
{
    // The recorder supplies one compact JSON value. Never reserialize its private fields.
    internal static string Write(string directory, ReadOnlyMemory<byte> json, int maxFiles, int days, DateTime utcNow,
        Action<FileInfo>? delete = null)
    {
        if (json.Length is 0 or > 8 * 1024 * 1024 || json.Span.IndexOfAny((byte)'\r', (byte)'\n') >= 0)
            throw new ArgumentException("Supply one compact snapshot within the size limit.");
        return PrivateFiles.Flight.Publish(directory, json, maxFiles, days, utcNow, delete);
    }

    internal static string WriteFailure(string directory, ReadOnlyMemory<byte> json, int maxFiles, int days, DateTime utcNow)
    {
        if (json.Length is 0 or > 16 * 1024 * 1024)
            throw new ArgumentException("Supply a failure bundle within the size limit.");
        try
        {
            // Validate one complete document without allocating a second copy of the recording.
            var reader = new Utf8JsonReader(json.Span);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new JsonException();
            reader.Skip();
            if (reader.Read()) throw new JsonException();
        }
        catch (JsonException) { throw new ArgumentException("Supply one JSON failure bundle."); }
        return PrivateFiles.Failure.Publish(directory, json, maxFiles, days, utcNow);
    }
}
