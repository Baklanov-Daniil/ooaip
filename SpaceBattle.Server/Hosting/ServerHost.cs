using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using SpaceBattle.Server.Cluster;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.CommandProcessing.Handlers;
using SpaceBattle.Server.CommandProcessing.SystemHandlers;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Games;
using SpaceBattle.Server.Health;
using SpaceBattle.Server.Middleware;
using SpaceBattle.Server.Queues;
using SpaceBattle.Server.RateLimiting;
using SpaceBattle.Server.Routing;
using SpaceBattle.Server.Workers;
namespace SpaceBattle.Server.Hosting;
public static class ServerHost
{
    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        ConfigureServices(builder.Services, builder.Logging);
        builder.Services.AddControllers().ConfigureApiBehaviorOptions(options =>
        {
            options.InvalidModelStateResponseFactory = context =>
            {
                return new Microsoft.AspNetCore.Mvc.BadRequestObjectResult(
                    new SpaceBattle.Server.Contracts.ErrorResponse("Invalid request body"));
            };
        });
        var app = builder.Build();
        ConfigurePipeline(app);
        return app;
    }
    private static void ConfigureServices(IServiceCollection services, ILoggingBuilder logging)
    {
        services
            .AddOptions<ServerOptions>()
            .BindConfiguration(ServerOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ServerOptions>, ServerOptionsValidator>();
        services.AddSingleton<IConfigureOptions<KestrelServerOptions>, KestrelServerOptionsSetup>();
        services.AddSingleton(TimeProvider.System);
        var journal = new InMemoryGameJournal(TimeProvider.System);
        services.AddSingleton(journal);
        services.AddSingleton<IGameJournalWriter>(sp => sp.GetRequiredService<InMemoryGameJournal>());
        services.AddSingleton<IGameJournalReader>(sp => sp.GetRequiredService<InMemoryGameJournal>());
        logging.AddProvider(new GameJournalLoggerProvider(journal));
        services.AddSingleton<ServerReadinessState>();
        services.AddSingleton<IReadinessReader>(sp => sp.GetRequiredService<ServerReadinessState>());
        services.AddSingleton<IReadinessReporter>(sp => sp.GetRequiredService<ServerReadinessState>());
        services.AddSingleton<IRoutingTable, HashRoutingTable>();
        services.AddSingleton<InMemoryGameRegistry>();
        services.AddSingleton<IGameRegistry>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
        services.AddSingleton<IGameAccessValidator>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
        services.AddSingleton<IGameSessionReader>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
        services.AddSingleton<IGameStateReader>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
        services.AddSingleton<IAutoTickGameProvider>(sp => sp.GetRequiredService<InMemoryGameRegistry>());
        services.AddSingleton<IGameMigrationJournal, InMemoryGameMigrationJournal>();
        services.AddSingleton<ISequenceGenerator, MonotonicSequenceGenerator>();
        services.AddSingleton<IRateLimiter, TokenBucketRateLimiter>();
        services.AddHttpClient("cluster");
        services.AddSingleton<IClusterProxy, ClusterProxy>();
        services.AddSingleton<PartitionedCommandQueue>();
        services.AddSingleton<ICommandQueueState>(sp => sp.GetRequiredService<PartitionedCommandQueue>());
        services.AddSingleton<ICommandEnqueuer>(sp => sp.GetRequiredService<PartitionedCommandQueue>());
        services.AddSingleton<ICommandQueueConsumer>(sp => sp.GetRequiredService<PartitionedCommandQueue>());
        services.AddSingleton<ICommandQueueDiagnostics>(sp => sp.GetRequiredService<PartitionedCommandQueue>());
        services.AddSingleton<WorkerDiagnosticsState>();
        services.AddSingleton<IWorkerDiagnosticsReporter>(sp => sp.GetRequiredService<WorkerDiagnosticsState>());
        services.AddSingleton<IWorkerDiagnosticsReader>(sp => sp.GetRequiredService<WorkerDiagnosticsState>());
        services.AddSingleton<InMemoryCommandStatusStore>();
        services.AddSingleton<ICommandStatusReader>(sp => sp.GetRequiredService<InMemoryCommandStatusStore>());
        services.AddSingleton<ICommandStatusWriter>(sp => sp.GetRequiredService<InMemoryCommandStatusStore>());
        services.AddSingleton<ICommandArgumentParser, JsonCommandArgumentParser>();
        services.AddSingleton<IGameCommandHandler, StartCommandHandler>();
        services.AddSingleton<IGameCommandHandler, StopCommandHandler>();
        services.AddSingleton<IGameCommandHandler, MoveCommandHandler>();
        services.AddSingleton<IGameCommandHandler, ThrustCommandHandler>();
        services.AddSingleton<IGameCommandHandler, RotateCommandHandler>();
        services.AddSingleton<IGameCommandHandler, FireCommandHandler>();
        services.AddSingleton<IGameCommandHandler, NoOpCommandHandler>();
        services.AddSingleton<ISystemCommandHandler, TickSystemCommandHandler>();
        services.AddSingleton<ISystemCommandHandler, ResetArenaSystemCommandHandler>();
        services.AddSingleton<ISystemCommandHandler, SetAutoTickSystemCommandHandler>();
        services.AddSingleton<ISystemCommandHandler, MigrateGameSystemCommandHandler>();
        services.AddSingleton<ISystemCommandDispatcher, SystemCommandDispatcher>();
        services.AddSingleton<ICommandProcessor, GameCommandProcessor>();
        services.AddHostedService<CommandWorkerService>();
        services.AddHostedService<GameTickService>();
        services.AddSingleton<ServerMaintenanceState>();
        services.AddSingleton<GamePersistence>();
        services.AddSingleton<GameApiService>();
    }
    private static void ConfigurePipeline(WebApplication app)
    {
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseRouting();
        app.UseMiddleware<ClusterInternalMiddleware>();
        app.UseMiddleware<UnhandledExceptionMiddleware>();
        app.UseMiddleware<RequestStateMiddleware>();
        app.UseMiddleware<ParsingConcurrencyMiddleware>();
        app.UseMiddleware<RequestBodyMiddleware>();
        app.UseMiddleware<StrictJsonMiddleware>();
        app.UseMiddleware<ClusterProxyMiddleware>();
        app.UseMiddleware<GameValidationMiddleware>();
        app.UseMiddleware<ParticipantValidationMiddleware>();
        app.UseMiddleware<RateLimitMiddleware>();
        app.UseMiddleware<CommandEndpointMiddleware>();
        app.MapControllers();
    }
}
