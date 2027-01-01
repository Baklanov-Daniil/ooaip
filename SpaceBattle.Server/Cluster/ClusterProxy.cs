using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.Cluster;

public sealed class ClusterProxy(
    IGameRegistry registry,
    IHttpClientFactory httpClientFactory,
    IOptions<ServerOptions> options) : IClusterProxy
{
    private readonly HttpClient _http = httpClientFactory.CreateClient("cluster");
    private readonly ClusterOptions _cluster = options.Value.Cluster;

    public bool Enabled => _cluster.Enabled && !string.IsNullOrWhiteSpace(_cluster.PeerBaseUrl);
    public bool IsLocal(string gameId) => registry.Exists(gameId);

    public async Task<ClusterForwardResult?> ForwardCommandAsync(byte[] body, CancellationToken cancellationToken)
    {
        if (!Enabled) return null;
        return await SendAsync(HttpMethod.Post, "/command", new ByteArrayContent(body), "application/json", cancellationToken);
    }

    public async Task<ClusterForwardResult?> ForwardPostAsync(string path, object body, CancellationToken cancellationToken)
    {
        if (!Enabled) return null;
        return await SendAsync(HttpMethod.Post, path, JsonContent.Create(body), "application/json", cancellationToken);
    }

    public async Task<ClusterOperationResult> MigrateAsync(string gameId, CancellationToken cancellationToken)
    {
        if (!Enabled) return ClusterOperationResult.Failed(503, "Cluster is disabled");
        if (!registry.TryResolveGame(gameId, out var session))
            return ClusterOperationResult.Failed(404, "Game was not found");
        var record = session.BuildDumpRecord();
        var response = await SendAsync(HttpMethod.Post, "/internal/games", JsonContent.Create(record), "application/json", cancellationToken);
        if (response is null) return ClusterOperationResult.Failed(503, "Peer is unavailable");
        if (response.StatusCode is < 200 or >= 300)
            return ClusterOperationResult.Failed(response.StatusCode, System.Text.Encoding.UTF8.GetString(response.Body));
        using var document = System.Text.Json.JsonDocument.Parse(response.Body);
        var restored = document.RootElement.GetProperty("counts").GetProperty("restored_games").GetInt32();
        if (restored == 0)
            return ClusterOperationResult.Failed(409, "Game already exists on the peer node");
        registry.Remove(gameId);
        return ClusterOperationResult.Migrated();
    }

    private async Task<ClusterForwardResult?> SendAsync(
        HttpMethod method,
        string path,
        HttpContent content,
        string contentType,
        CancellationToken cancellationToken)
    {
        var baseAddress = _cluster.PeerBaseUrl!.TrimEnd('/');
        using var request = new HttpRequestMessage(method, baseAddress + path) { Content = content };
        request.Headers.Add("X-Cluster-Key", _cluster.SharedSecret);
        request.Content.Headers.ContentType = new(contentType);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        return new ClusterForwardResult((int)response.StatusCode, body, response.Content.Headers.ContentType?.MediaType);
    }
}
