namespace SpaceBattle.Server.Contracts;

public sealed class RequestState
{
    public CommandEnvelope? Envelope { get; set; }

    public byte[]? Body { get; set; }

    /// <summary>Session resolved from envelope.game_id (name or key) by GameValidationMiddleware.</summary>
    public Games.GameSession? Game { get; set; }
}
