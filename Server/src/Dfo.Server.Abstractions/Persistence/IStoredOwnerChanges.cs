using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Persistence;

/// <summary>Whether anything stored for a character or its account has changed since a moment.</summary>
/// <remarks>
/// For what is built from many tables at once and asked for far more often than any of them
/// changes: the builder keeps the stamp it began with and builds again once the stamp has grown.
/// Only rows held by the character or the account move the stamp; anything else the build reads
/// is the builder's to bound some other way.
/// </remarks>
public interface IStoredOwnerChanges
{
    /// <summary>
    /// A stamp that grows whenever a row held by <paramref name="character"/> or
    /// <paramref name="account"/> changes, in any table, or a change to one is taken back.
    /// </summary>
    /// <returns>Nothing where changes are not heard of, such as off the gameplay executor.</returns>
    long? StampOf(CharacterId character, AccountId account);
}
