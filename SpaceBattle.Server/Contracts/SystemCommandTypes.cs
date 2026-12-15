namespace SpaceBattle.Server.Contracts;

/// <summary>Server-originated command types that travel through the game's command queue.</summary>
public static class SystemCommandTypes
{
    /// <summary>Migration barrier; see MigrateGameSystemCommandHandler.</summary>
    public const string MigrateGame = "MigrateGame";

    /// <summary>Simulation heartbeat; originates from GameTickService and the /games/{id}/tick endpoint.</summary>
    public const string Tick = "Tick";

    /// <summary>Rebuilds ships in their initial spawn positions; /games/{id}/reset-arena.</summary>
    public const string ResetArena = "ResetArena";

    /// <summary>Turns the game's automatic ticking on or off; /admin/games/{id} auto_tick.</summary>
    public const string SetAutoTick = "SetAutoTick";
}
