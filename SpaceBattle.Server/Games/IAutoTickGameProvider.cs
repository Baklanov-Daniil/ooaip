namespace SpaceBattle.Server.Games;

/// <summary>A game with automatic ticks enabled, with its own per-game tick interval.</summary>
public sealed record AutoTickGame(string GameId, int TickIntervalMilliseconds);

public interface IAutoTickGameProvider
{
    IReadOnlyList<AutoTickGame> GetAutoTickGames();
}
