namespace SpaceBattle.Server.Cluster;

public sealed class ClusterOptions
{
    public const string SectionName = "Server:Cluster";

    public bool Enabled { get; set; }

    public string NodeId { get; set; } = "A";

    public string? PeerBaseUrl { get; set; }

    public string SharedSecret { get; set; } = "cluster-dev-secret";
}
