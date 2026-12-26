using System.Diagnostics.Metrics;

namespace NetDock.IntegrationTests.Scenarios;

/// <summary>Counts the HTTP connections of this process that are open, to the engine as well as to the ports of containers. It
/// begins with zero when it is created.</summary>
internal sealed class OpenConnections : IDisposable
{
    private readonly MeterListener _listener = new();
    private long _count;

    public OpenConnections()
    {
        // Closes what earlier tests have forgotten, so that it does not happen in the middle of the count.
        GC.Collect();
        GC.WaitForPendingFinalizers();

        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument is { Meter.Name: "System.Net.Http", Name: "http.client.open_connections" })
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>((_, change, tags, _) =>
        {
            // The test platform sends its telemetry from this process, over HTTPS.
            foreach (var tag in tags)
                if (tag is { Key: "url.scheme", Value: "http" })
                    Interlocked.Add(ref _count, change);
        });
        _listener.Start();
    }

    private long Count => Interlocked.Read(ref _count);

    /// <summary>Waits until all are closed. A connection whose request was cancelled while it was being opened stays for up to a
    /// second.</summary>
    /// <returns>How many are open all the same.</returns>
    public async Task<long> CountForgottenAsync()
    {
        for (var pause = 0; Count > 0 && pause < 50; pause++)
            await Task.Delay(TimeSpan.FromMilliseconds(100));

        return Count;
    }

    public void Dispose() => _listener.Dispose();
}
