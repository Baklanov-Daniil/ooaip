namespace SpaceBattle.Server.Games;

public interface IAutoTickGameProvider
{
    IReadOnlyList<string> GetAutoTickGameIds();
}
