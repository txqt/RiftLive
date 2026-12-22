using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RiftLive;

// What a caller can do about a failure, not what caused it: the same exception means different
// things depending on context (a bad web page vs a corrupt saved file).
public enum FailureKind { Cancelled, ClientGone, Unavailable, Malformed, Storage, Rejected, Unexpected }

public static class Failure
{
    public static FailureKind Kind(Exception ex) => ex switch
    {
        OperationCanceledException => FailureKind.Cancelled,
        // ObjectDisposedException derives from InvalidOperationException, so it must come first.
        ObjectDisposedException => FailureKind.ClientGone,
        HttpRequestException => FailureKind.Unavailable,
        JsonException or FormatException or RegexMatchTimeoutException => FailureKind.Malformed,
        IOException or UnauthorizedAccessException => FailureKind.Storage,
        InvalidOperationException => FailureKind.Rejected,
        _ => FailureKind.Unexpected
    };

    // Nothing to show: the client is gone or the answer was cancelled or unusable. Callers ignore these.
    public static bool Missing(Exception ex) => Kind(ex)
        is FailureKind.Cancelled or FailureKind.ClientGone or FailureKind.Unavailable or FailureKind.Malformed;

    // A public page (OP.GG, Blitz) failed in a way that is worth a retry, never a crash.
    public static bool Web(Exception ex) => Kind(ex)
        is FailureKind.Cancelled or FailureKind.Unavailable or FailureKind.Malformed;

    // Anything a UI handler should survive and report: every kind but a genuine programming error.
    public static bool Expected(Exception ex) => Kind(ex) != FailureKind.Unexpected;
}
