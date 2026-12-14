using Dfo.Server.Data.Content;

namespace Dfo.Server.Abstractions.Content;

public interface ICreatureCapsuleDefinitionSource
{
    ValueTask<CreatureCapsuleTables> GetAsync(CancellationToken cancellationToken);
}
