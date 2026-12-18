using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

namespace SpaceBattle.Server.Configuration;

public sealed class KestrelServerOptionsSetup(IOptions<ServerOptions> serverOptions)
    : IConfigureOptions<KestrelServerOptions>
{
    public void Configure(KestrelServerOptions options)
    {
        var http = serverOptions.Value.Http;
        options.ListenAnyIP(http.Port);
        options.Limits.MaxRequestBodySize = http.MaxBodyBytes;
    }
}
