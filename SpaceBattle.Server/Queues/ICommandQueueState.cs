namespace SpaceBattle.Server.Queues;

public interface ICommandQueueState
{
    bool IsAccepting { get; }
}
