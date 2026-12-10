using SpaceBattle.Server.Configuration;

namespace SpaceBattle.Server.Games;

/// <summary>
/// Complete construction spec of a game session: participants, the fleet layout (ship ids per
/// participant, first id is always the participant's default ship), the fully resolved
/// <see cref="EffectiveGameRules"/> and the initial flags. Built by <see cref="GameRulesAdapter"/>
/// from a create-game request and the optional uploaded rules file.
/// </summary>
public sealed record GameSessionSpec(
    string GameId,
    IReadOnlyList<string> Participants,
    IReadOnlyDictionary<string, IReadOnlyList<string>> FleetShips,
    EffectiveGameRules EffectiveRules,
    bool AutoTickEnabled,
    bool ArenaSpawn);
