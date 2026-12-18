using System.Diagnostics.CodeAnalysis;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.CommandProcessing;

public interface ICommandStatusReader
{
    bool TryGet(string commandId, [NotNullWhen(true)] out CommandStatusRecord? record);
}
