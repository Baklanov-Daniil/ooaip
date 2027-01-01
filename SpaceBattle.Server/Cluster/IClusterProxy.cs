using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Cluster;

public sealed record ClusterForwardResult(int StatusCode, byte[] Body, string? ContentType);

public sealed record ClusterOperationResult(bool Success, int StatusCode, string? Error = null)
{
    public static ClusterOperationResult Migrated() => new(true, 200, null);
    public static ClusterOperationResult Failed(int statusCode, string error) => new(false, statusCode, error);
}

public interface IClusterProxy
{
    bool Enabled { get; }
    bool IsLocal(string gameId);
    Task<ClusterForwardResult?> ForwardCommandAsync(byte[] body, CancellationToken cancellationToken);
    Task<ClusterForwardResult?> ForwardPostAsync(string path, object body, CancellationToken cancellationToken);
    Task<ClusterOperationResult> MigrateAsync(string gameId, CancellationToken cancellationToken);
}
