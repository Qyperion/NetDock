using NetDock.Tests.Fakes;

using System.Net;

namespace NetDock.Tests.Compose;

/// <summary>What a fake engine has of a Compose project.</summary>
internal static class ProjectAnswers
{
    /// <summary>An image that Compose built for the service <c>web</c> of the project <c>orders</c>, which has no name for it in its
    /// file.</summary>
    public const string BuiltImage = """{"RepoTags":["orders-web:latest"],"Labels":{"com.docker.compose.service":"web"}}""";

    /// <summary>Adds an answer to each of the requests that ask what there is. Several are given in turn, the last one also to every
    /// further request.</summary>
    /// <param name="containers">Their names. The id is the name with <c>id-of-</c> before it, as for the networks.</param>
    /// <param name="networks">Their names.</param>
    /// <param name="volumes">Their names.</param>
    /// <param name="images">The JSON of each.</param>
    public static FakeEngineHandler AnswerProject(
        this FakeEngineHandler handler, string[]? containers = null, string[]? networks = null, string[]? volumes = null, string[]? images = null) => handler
        .Answer(HttpMethod.Get, "containers/json", HttpStatusCode.OK, List(containers?.Select(
            c => $$"""{"Id":"id-of-{{c}}","Names":["/{{c}}"],"Image":"alpine","State":"running"}""")))
        .Answer(HttpMethod.Get, "networks", HttpStatusCode.OK, List(networks?.Select(n => $$"""{"Id":"id-of-{{n}}","Name":"{{n}}"}""")))
        .Answer(HttpMethod.Get, "volumes", HttpStatusCode.OK, $$"""{"Volumes":{{List(volumes?.Select(v => $$"""{"Name":"{{v}}"}"""))}}}""")
        .Answer(HttpMethod.Get, "images/json", HttpStatusCode.OK, List(images));

    /// <summary>Lets a start take the name <c>orders</c>: the engine creates the volume for it.</summary>
    /// <param name="isReplaced">Whether another start with this name has removed the project since and taken the name. Null for
    /// never.</param>
    public static FakeEngineHandler AcceptName(this FakeEngineHandler handler, Func<bool>? isReplaced = null)
    {
        var volume = "{}";
        return handler
            .Answer(HttpMethod.Post, "volumes/create", (request, _) => Created(volume = request.Body!))
            .Answer(HttpMethod.Get, "volumes/orders_netdock", (_, _) => Created(isReplaced?.Invoke() == true
                ? """{"Name":"orders_netdock","Labels":{"io.github.qyperion.netdock.creation":"of the other start"}}"""
                : volume));

        static Task<HttpResponseMessage> Created(string volume) =>
            Task.FromResult(FakeEngineHandler.CreateResponse(HttpStatusCode.Created, volume));
    }

    /// <summary>Tells that these containers run.</summary>
    public static FakeEngineHandler AnswerStates(this FakeEngineHandler handler, params string[] containers) => containers.Aggregate(
        handler, (h, name) => h.Answer(HttpMethod.Get, $"containers/id-of-{name}/json", HttpStatusCode.OK, FakeEngineHandler.Inspection()));

    /// <summary>Lets the engine remove the parts that <see cref="AnswerProject"/> names.</summary>
    /// <param name="paths">For example <c>networks/id-of-orders_default</c>.</param>
    public static FakeEngineHandler AnswerRemovals(this FakeEngineHandler handler, params string[] paths) =>
        paths.Aggregate(handler, (h, path) => h.Answer(HttpMethod.Delete, path, HttpStatusCode.NoContent));

    /// <summary>What was removed, in the order of the requests.</summary>
    public static string[] Removals(this FakeEngineHandler handler) =>
        [.. handler.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Path)];

    private static string List(IEnumerable<string>? items) => $"[{string.Join(',', items ?? [])}]";
}
