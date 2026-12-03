namespace SpaceBattle.Server.Contracts;

public sealed class RequestState
{
    public CommandEnvelope? Envelope { get; set; }
    public byte[]? Body { get; set; }
}
