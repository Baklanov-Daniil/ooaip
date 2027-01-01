namespace SpaceBattle.Server.Games;
public sealed record AutoTickGame(string GameId, int TickIntervalMilliseconds);

public interface IAutoTickGameProvider
{

    IReadOnlyList<AutoTickGame> GetAutoTickGames();
}
