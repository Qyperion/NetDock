using NetDock.Engine;

using System.Net;

namespace NetDock;

/// <summary>A Docker operation failed: the engine refused it or did not answer, the <c>docker</c> command failed, or something that
/// it needs is not there, such as a published port or a health check.</summary>
/// <remarks>A call that its caller cancels throws <see cref="OperationCanceledException"/> instead.</remarks>
/// <param name="message">What failed and why, in the words of Docker.</param>
/// <param name="innerException">The failure behind this one, if any.</param>
public class DockerException(string message, Exception? innerException = null) : Exception(message, innerException)
{
    /// <summary>A reason for <see cref="FailedTo"/>.</summary>
    internal const string ConnectionDisposed = "the connection was disposed.";

    /// <summary>The HTTP status of the engine's answer, for example <see cref="HttpStatusCode.NotFound"/> for a container
    /// that does not exist and <see cref="HttpStatusCode.Conflict"/> for a name that is taken.</summary>
    /// <remarks>Null when the failure is not an answer of the engine. For example it does not run or its address is not supported,
    /// the time of the request is over, the <c>docker</c> command failed, a port is not published, or a command in a container
    /// ended with another exit code than zero. A success, such as <see cref="HttpStatusCode.OK"/>, means that the library cannot
    /// read the answer.</remarks>
    public HttpStatusCode? StatusCode { get; init; }

    /// <param name="operation">See <see cref="EngineRequest.Operation"/>.</param>
    /// <param name="reason">Why it failed: a sentence, or what Docker said.</param>
    /// <param name="cause">The failure behind this one, if any.</param>
    /// <param name="status">The status of the answer, if there is one.</param>
    internal static DockerException FailedTo(string operation, string reason, Exception? cause = null, HttpStatusCode? status = null) =>
        new($"Docker failed to {operation}: {reason}", cause) { StatusCode = status };
}
