namespace Upnp.Core;

/// <summary>An error that occurred in this library.</summary>
/// <param name="Time">When it occurred.</param>
/// <param name="Exception">What occurred. Skipped content is reported here too, without being thrown.</param>
public sealed record UpnpError(DateTimeOffset Time, Exception Exception);

/// <summary>The errors of this library, process-wide.</summary>
public static class UpnpDiagnostics
{
    private static volatile UpnpError? _lastError;

    /// <summary>The most recent error, or null when none has occurred.</summary>
    public static UpnpError? LastError => _lastError;

    /// <summary>
    /// Raised for every error, on the thread where it occurred. Exceptions from handlers are ignored.
    /// The event is static: unsubscribe, or the subscriber is never collected.
    /// </summary>
    public static event EventHandler<UpnpError>? ErrorOccurred;

    /// <summary>Records an error and raises the event. Libraries built on Core report through this.</summary>
    /// <returns>The same exception, so it can be thrown in one expression.</returns>
    public static T Report<T>(T exception) where T : Exception
    {
        var error = new UpnpError(DateTimeOffset.UtcNow, exception);
        _lastError = error;
        foreach (var handler in ErrorOccurred?.GetInvocationList() ?? [])
        {
            try
            {
                ((EventHandler<UpnpError>)handler)(null, error);
            }
            catch (Exception)
            {
                // A broken observer must not change what the parser does.
            }
        }
        return exception;
    }
}
