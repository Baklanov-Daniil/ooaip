namespace SpaceBattle.Server.Contracts;

/// <summary>Server-originated command types that travel through the game's command queue.</summary>
public static class SystemCommandTypes
{
    /// <summary>Migration barrier; see MigrateGameSystemCommandHandler.</summary>
    public const string MigrateGame = "MigrateGame";
}
