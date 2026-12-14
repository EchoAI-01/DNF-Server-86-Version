namespace Dfo.Server.Abstractions.Content;

/// <summary>Allows optional routing indexes to use an already loaded, immutable catalog
/// without triggering archive I/O or moving a consumer's load failure into the publisher.</summary>
public interface IContentReadiness
{
    bool IsLoaded { get; }
}
