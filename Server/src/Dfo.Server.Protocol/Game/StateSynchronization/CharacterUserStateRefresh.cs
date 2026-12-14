using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.World;

namespace Dfo.Server.Protocol.Game.StateSynchronization;

internal sealed record CharacterUserStateRefresh(SelectedSessionIdentity Owner, bool RefreshGuildMedalAura = false,
    bool PublicOnly = false)
    : INotification<CharacterUserStateRefresh>;

internal sealed class CharacterUserStateRefreshHandler(ISelectedSessionDomainService sessions,
    ISelectedCharacterCurrentViewDomainService views, ICharacterVisibleSessionDomainService visibility)
    : INotificationHandler<CharacterUserStateRefresh>
{
    // NotificationBus creates one handler scope per publication. Share the read
    // only for that publication, never the owner's private frames or visibility.
    private CharacterUserStateRefresh? captured;
    private SelectCharacterResult? snapshot;

    public async ValueTask<IReadOnlyList<IServerNetworkMessage>> ComposeAsync(NotificationRecipient recipient,
        CharacterUserStateRefresh notification, CancellationToken ct)
    {
        var owner = notification.Owner;
        if (!sessions.TryGetInWorld(recipient.ConnectionId, out var receiver) || receiver.CharacterId != recipient.CharacterId
            || recipient.ExpectedSession is { } expected && expected != receiver
            || !sessions.IsInWorld(owner) || !visibility.Resolve(owner).Contains(receiver)) return [];
        var current = ReferenceEquals(captured, notification)
            ? snapshot
            : await views.TryLoadAsync(owner, ct).ConfigureAwait(false);
        if (current is null || !sessions.IsInWorld(receiver)
            || !sessions.IsInWorld(owner) || !visibility.Resolve(owner).Contains(receiver)) return [];
        captured = notification;
        snapshot = current;
        return CharacterUserStateProjection.Compose(current, receiver == owner, notification.RefreshGuildMedalAura,
            notification.PublicOnly);
    }
}
