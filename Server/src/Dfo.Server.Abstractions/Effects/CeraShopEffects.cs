namespace Dfo.Server.Abstractions.Effects;

public sealed record SetPurchaseRestrictionEffect(int RestrictionId, int? ExpectedEnd, int? ExpectedRemaining, int End, int Remaining) : DomainEffect;
public sealed record PurchaseRestrictionChange(int RestrictionId, int End, int Remaining) : EffectChange;
public sealed record RecordCeraPurchaseGroupEffect(int GroupId) : DomainEffect;
public sealed record CeraPurchaseGroupChange(int GroupId) : EffectChange;
