namespace ModernWorkElevate.Core.Graph;

using System.Text.Json;
using Microsoft.Graph;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Serialization;

/// <summary>
/// Raw requests to the Microsoft Graph <c>beta</c> endpoint through a v1.0
/// <see cref="GraphServiceClient"/>. The SDK has no beta request builders, but its
/// request adapter carries the whole pipeline — the account's token, retries and the
/// claims-challenge handler — so sending through it keeps every call on the same path.
/// </summary>
/// <remarks>
/// Only for operations Graph offers nowhere but beta (approving directory-role
/// activations, as of writing). Beta may change without notice: callers treat a failure
/// here as "this one feature is unavailable", never as a reason to fail a whole read.
/// </remarks>
public static class GraphBetaRequests
{
    private const string V1Segment = "/v1.0";

    private static readonly Dictionary<string, ParsableFactory<IParsable>> ErrorMapping = new()
    {
        ["XXX"] = ODataError.CreateFromDiscriminatorValue,
    };

    /// <summary>
    /// The beta base URL that belongs to <paramref name="v1BaseUrl"/> — same cloud, same
    /// host, <c>/beta</c> instead of <c>/v1.0</c>.
    /// </summary>
    public static string BetaBaseUrl(string? v1BaseUrl)
    {
        var baseUrl = string.IsNullOrWhiteSpace(v1BaseUrl) ? "https://graph.microsoft.com/v1.0" : v1BaseUrl.TrimEnd('/');
        return baseUrl.EndsWith(V1Segment, StringComparison.OrdinalIgnoreCase)
            ? baseUrl[..^V1Segment.Length] + "/beta"
            : baseUrl + "/beta";
    }

    /// <summary>GETs <paramref name="relativePath"/> from beta and returns the parsed body.</summary>
    /// <exception cref="ODataError">Graph answered with an error.</exception>
    public static async Task<JsonDocument> GetAsync(GraphServiceClient graph, string relativePath, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var request = Build(graph, Method.GET, relativePath);
        request.Headers.Add("Accept", "application/json");

        var stream = await graph.RequestAdapter
            .SendPrimitiveAsync<Stream>(request, ErrorMapping, ct)
            .ConfigureAwait(false);
        if (stream is null)
        {
            return JsonDocument.Parse("{}");
        }

        await using (stream.ConfigureAwait(false))
        {
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        }
    }

    /// <summary>PATCHes <paramref name="body"/> (serialized as JSON) to <paramref name="relativePath"/> on beta.</summary>
    /// <exception cref="ODataError">Graph answered with an error.</exception>
    public static async Task PatchAsync(GraphServiceClient graph, string relativePath, object body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var request = Build(graph, Method.PATCH, relativePath);
        var content = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(body));
        await using (content.ConfigureAwait(false))
        {
            request.SetStreamContent(content, "application/json");
            await graph.RequestAdapter.SendNoContentAsync(request, ErrorMapping, ct).ConfigureAwait(false);
        }
    }

    private static RequestInformation Build(GraphServiceClient graph, Method method, string relativePath)
        => new()
        {
            HttpMethod = method,
            URI = new Uri($"{BetaBaseUrl(graph.RequestAdapter.BaseUrl)}/{relativePath.TrimStart('/')}"),
        };
}
