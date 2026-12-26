using NetDock.Containers;

using System.Data.Common;
using System.Net;

namespace Documentation.Examples;

internal static class ReadinessExamples
{
    internal static async Task LogAsync(DockerContainer cluster)
    {
        // snippet: Readiness.Log
        var members = 0;
        await cluster.WaitForLogAsync(line => line.Text.EndsWith("joined the cluster") && ++members == 3);
        // endsnippet
    }

    internal static async Task HttpAsync(DockerContainer api)
    {
        // snippet: Readiness.Http
        await api.WaitForHttpAsync(8080, isReady: status => status is HttpStatusCode.OK or HttpStatusCode.Redirect);
        // endsnippet
    }

    internal static async Task PortAsync(DockerContainer mongo)
    {
        // snippet: Readiness.Port
        await mongo.WaitForPortAsync(27017);
        // endsnippet
    }

    internal static async Task CommandAsync(DockerContainer postgres)
    {
        // snippet: Readiness.Command
        await postgres.WaitForCommandAsync(["pg_isready", "--host", "localhost"]);
        // endsnippet
    }

    internal static async Task CheckAsync(DockerContainer sql, DbConnection connection, string password)
    {
        // snippet: Readiness.Check
        var endpoint = await sql.GetHostEndpointAsync(1433);
        connection.ConnectionString =
            $"Server={endpoint.Host},{endpoint.Port};User Id=sa;Password={password};TrustServerCertificate=true;Pooling=false";
        await sql.WaitUntilAsync(async cancellationToken =>
        {
            await connection.OpenAsync(cancellationToken);
            return true;
        });
        // endsnippet
    }

    internal static async Task ExitAsync(DockerContainer migration)
    {
        // snippet: Readiness.Exit
        await migration.StartAsync();
        var exitCode = await migration.WaitForExitAsync(TimeSpan.FromMinutes(5));
        Assert.Equal(0, exitCode);
        // endsnippet
    }

    internal static async Task ParallelAsync(DockerContainer redis, DockerContainer api)
    {
        // snippet: Readiness.Parallel
        await Task.WhenAll(redis.StartAsync(), api.StartAsync());
        await Task.WhenAll(
            redis.WaitForLogAsync("Ready to accept connections"),
            api.WaitForHttpAsync(8080, "/health"));
        // endsnippet
    }
}
