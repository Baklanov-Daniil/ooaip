namespace SpaceBattle.Server.Configuration;

public sealed class HttpServerOptions
{
    public int Port { get; set; } = 5080;
    public int MaxBodyBytes { get; set; } = 65536;
    public int ReadTimeoutMilliseconds { get; set; } = 2000;
    public int MaxConcurrentParsing { get; set; } = 64;
}
