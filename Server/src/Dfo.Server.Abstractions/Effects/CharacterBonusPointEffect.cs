using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Effects;

public sealed record SetCharacterBonusPointsEffect(CharacterSkillPointBasisState Expected,
    CharacterSkillPointBasisState Value) : DomainEffect;
public sealed record CharacterBonusPointsChange(CharacterSkillPointBasisState Basis) : EffectChange;
