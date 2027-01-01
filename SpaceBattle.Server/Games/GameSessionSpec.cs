using SpaceBattle.Server.Configuration;

namespace SpaceBattle.Server.Games;
public sealed record GameSessionSpec(
    string GameId,
    IReadOnlyList<string> Participants,
    IReadOnlyDictionary<string, IReadOnlyList<string>> FleetShips,
    EffectiveGameRules EffectiveRules,
    bool AutoTickEnabled,

    bool ArenaSpawn);
