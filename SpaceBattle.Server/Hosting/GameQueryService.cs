using System.Text;
using SpaceBattle.Server.CommandProcessing;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.Hosting;

public sealed class GameQueryService(
    ICommandStatusReader statuses,
    IGameStateReader states,
    IGameSessionReader sessions,
    IGameJournalReader journalReader)
{
    public CommandStatusResponse? GetCommandStatus(string id)
    {
        if (statuses.TryGet(id, out var record))
            return CommandStatusResponse.FromRecord(record);
        return null;
    }

    public IReadOnlyList<GameStateSnapshot> GetGames() => states.GetAllSnapshots();

    public GameStateSnapshot? GetGame(string id)
    {
        if (states.TryGetSnapshot(id, out var snapshot))
            return snapshot;
        return null;
    }

    public object? GetEvents(string id, long? after, int? limit)
    {
        if (!sessions.TryGetGame(id, out var session))
            return null;
        var events = session.GetEventsAfter(Math.Max(0, after ?? 0), limit ?? 200);
        var lastEventId = Math.Max(0, after ?? 0);
        if (events.Count > 0)
            lastEventId = events[^1].Id;
        return new
        {
            events = events.Select(e => new
            {
                id = e.Id,
                at = e.At,
                tick = e.Event.Tick,
                type = e.Event.Type,
                actor = e.Event.Actor,
                target = e.Event.Target,
                x = e.Event.X,
                y = e.Event.Y,
                message = e.Event.Message
            }),
            last_event_id = lastEventId
        };
    }

    public ApiOperationResult<byte[]> GameLog(string gameId)
    {
        if (!sessions.TryGetGame(gameId, out var session))
            return ApiOperationResult<byte[]>.Failure(404, "Game was not found");
        var text = journalReader.BuildGameLog(session.GameId, session.LatestSnapshot.Events, session.GetEventHistory());
        return ApiOperationResult<byte[]>.Success(
            Encoding.UTF8.GetBytes(text),
            headers: new Dictionary<string, string>
            {
                ["Content-Type"] = "text/plain; charset=utf-8",
                ["Content-Disposition"] = $"attachment; filename=\"game-{gameId}-log.txt\""
            });
    }
}
