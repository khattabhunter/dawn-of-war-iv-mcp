// Independent managed stand-ins for audited native actor shapes. These fixtures
// do not load, copy, or execute game assemblies and are never release payloads.
namespace KingArt.GameLib;

public enum ObservationActorId { None = 0 }
public enum ObservationUnitOrder { None, Move, Attack }
public enum ObservationUnitState { Idle, Moving, Fighting }
public enum ObservationStructurePhase { Constructing, Active, Destroyed }

public sealed partial class BattleView
{
    public object CombatSystemActor { get; set; } = new ObservationCombatActors();
    public object UnitSystemActor { get; set; } = new ObservationUnitActors();
    public object StructureSystemActor { get; set; } = new ObservationStructureActors();
    public object VeterancySystemActor { get; set; } = new ObservationVeterancyActors();
    public object ConquerSystemActor { get; set; } = new ObservationConquerActors();
    public object NavigationSystemActor { get; set; } = new ObservationNavigation();
    public object BuffSystemActor { get; set; } = new ObservationBuffActors();
    public object StatisticSystemActor { get; set; } = new ObservationStatisticActors();
}

public sealed partial class Resources
{
    public Dictionary<int, ObservationResourceProducer> Producers { get; } = new();
    public bool TryGetResourceProducer(int entityId, out ObservationResourceProducer? resourceProducerActor)
        => Producers.TryGetValue(entityId, out resourceProducerActor);
}

public sealed class ObservationDamageActor
{
    public float CurrentHealth { get; set; } = 75;
    public float CurrentHealthRatio { get; set; } = .75f;
    public float MaxHealth { get; set; } = 100;
    public float MaxHealthWithoutMultiplicativeBuffs { get; set; } = 100;
    public float CurrentArmourOfContempt { get; set; } = 8;
    public float CurrentArmourOfContemptRatio { get; set; } = .4f;
    public float MaxArmourOfContempt { get; set; } = 20;
    public float Armor { get; set; } = 15;
    public bool Invulnerable { get; set; }
    public float DamageTaken { get; set; } = 25;
    public float InvulnerabilitySave { get; set; }
    public string VisibilityState { get; set; } = "Visible";
}

public sealed class ObservationCombatActors
{
    public Dictionary<int, ObservationDamageActor> Items { get; } = new();
    public bool ThrowOnLookup { get; set; }
    public List<int> InspectedIds { get; } = new();
    public bool HasDamageModel(int entityId, out ObservationActorId damageModelActorId)
    {
        InspectedIds.Add(entityId);
        if (ThrowOnLookup) throw new InvalidOperationException("Intentional optional fixture lookup failure");
        damageModelActorId = (ObservationActorId)entityId;
        return Items.ContainsKey(entityId);
    }
    public ObservationDamageActor GetDamageModelActor(ObservationActorId damageModelActorId) => Items[(int)damageModelActorId];
}

public sealed class ObservationUnitActor
{
    public ObservationUnitOrder ActiveOrder { get; set; } = ObservationUnitOrder.Move;
    public ObservationUnitState ActiveState { get; set; } = ObservationUnitState.Moving;
    public string ActiveCombatStyle { get; set; } = "Ranged";
    public string ActiveCombatStance { get; set; } = "Aggressive";
    public float ActiveCombatRange { get; set; } = 30;
    public float RangedCombatRange { get; set; } = 35;
    public float ArmorPenetration { get; set; } = 10;
    public int MaxMemberCount { get; set; } = 4;
    public int ModelCount { get; set; } = 3;
    public List<int> MemberIds { get; set; } = new();
    public List<int> AttachedMemberIds { get; set; } = new();
    public List<int> AttackTargets { get; set; } = new();
    public bool MayRetreat { get; set; } = true;
    public bool CanEnterStructure { get; set; } = true;
    public bool CanEnterCover { get; set; } = true;
    public bool IsBeingRepaired { get; set; }
    public bool IsMarkedForDelayedDeath { get; set; }
    public bool IsInReserve { get; set; }
    public bool IsUncontrollable { get; set; }
    public bool DeployActive { get; set; }
    public float DeployRatio { get; set; }
}

public sealed class ObservationUnitActors
{
    public Dictionary<int, ObservationUnitActor> Items { get; } = new();
    public bool IsUnit(int entityId, out ObservationActorId unitActorId)
    { unitActorId = (ObservationActorId)entityId; return Items.ContainsKey(entityId); }
    public ObservationUnitActor GetUnitActor(ObservationActorId unitActorId) => Items[(int)unitActorId];
}

public sealed class ObservationStructureActor
{
    public string Identifier { get; set; } = "fixture_structure";
    public int BattleSlotId { get; set; } = 1;
    public Vectrics.Vector2D Position { get; set; } = new(12, 14);
    public float VisionRange { get; set; } = 50;
    public bool IsRepairable { get; set; } = true;
    public bool CanAutoConstruct { get; set; } = true;
    public ObservationStructurePhase CurrentPhase { get; set; } = ObservationStructurePhase.Constructing;
    public bool ConstructionActive { get; set; } = true;
    public float ConstructionProgressNormalized { get; set; } = .35f;
    public bool IsEnterableStructure { get; set; }
    public bool IsEnterableStructureBlocked { get; set; }
    public bool HasEnterableStructureOccupants { get; set; }
    public int MaxEnterableStructureOccupants { get; set; } = 4;
    public float EnterCooldownProgressNormalized { get; set; } = .2f;
    public bool CanRallyToEnterableStructure { get; set; } = true;
}

public sealed class ObservationStructureActors
{
    public Dictionary<int, ObservationStructureActor> Items { get; } = new();
    public bool IsStructure(int entityId, out ObservationActorId structureActorId)
    { structureActorId = (ObservationActorId)entityId; return Items.ContainsKey(entityId); }
    public ObservationStructureActor GetStructureActor(ObservationActorId structureActorId) => Items[(int)structureActorId];
}

public sealed class ObservationVeterancyActor
{
    public int CurrentLevel { get; set; } = 2;
    public float AccumulatedExperience { get; set; } = 150;
    public float MaxNextLevelExperience { get; set; } = 200;
    public bool HasNextLevel { get; set; } = true;
}

public sealed class ObservationVeterancyActors
{
    public Dictionary<int, ObservationVeterancyActor> Items { get; } = new();
    public bool TryGetActor(int entityId, out ObservationVeterancyActor? veterancyActor) => Items.TryGetValue(entityId, out veterancyActor);
}

public sealed class ObservationConquerableActor
{
    public float Progress { get; set; } = .4f;
    public float Range { get; set; } = 10;
    public bool IsOrderRequired { get; set; } = true;
    public int ProgressBattleSlotId { get; set; } = 1;
    public List<int> ConquerorBattleSlotIds { get; set; } = new() { 1 };
    public bool IsBeingConquered { get; set; } = true;
}

public sealed class ObservationConquerActors
{
    public Dictionary<int, ObservationConquerableActor> Items { get; } = new();
    public bool IsConquerable(int entityId, out ObservationActorId conquerableActorId)
    { conquerableActorId = (ObservationActorId)entityId; return Items.ContainsKey(entityId); }
    public ObservationConquerableActor GetConquerableActor(ObservationActorId conquerableActorId) => Items[(int)conquerableActorId];
}

public sealed class ObservationResourceProducer
{
    public int EntityId { get; set; }
    public bool GrantsResourcesToAllies { get; set; }
    public Dictionary<ResourceType, float> ResourceIncome { get; set; } = new() { [ResourceType.Requisition] = 3.5f };
}

public sealed class ObservationNavigation
{
    public Vectrics.Vector2D[] PlayableArea { get; set; } = new[] { new Vectrics.Vector2D(-40, -20), new Vectrics.Vector2D(80, -20), new Vectrics.Vector2D(80, 60), new Vectrics.Vector2D(-40, 60) };
    public Action? OnGetPlayableArea { get; set; }
    public Vectrics.Vector2D[] GetPlayableArea() { OnGetPlayableArea?.Invoke(); return PlayableArea; }
}

public sealed class ObservationOption<T> where T : class
{
    public T? Value { get; set; }
    public bool IsSome => Value != null;
    public bool IsNone => Value == null;
    public T ValueOrError() => Value ?? throw new InvalidOperationException("No fixture option value");
    public T? ValueOrNull() => Value;
}

public sealed class ObservationBuffEntry
{
    public string BuffIdentifier { get; set; } = "fixture_buff";
    public string Icon { get; set; } = "fixture_icon";
    public string LocaKey { get; set; } = "fixture_description";
    public int AlteredEntityId { get; set; } = 11;
    public bool IsVolatile { get; set; }
    public ObservationRatioOption DurationRatio { get; set; } = new();
}

public sealed class ObservationRatioOption
{
    public bool HasValue { get; set; } = true;
    public bool IsSome => HasValue;
    public float Value { get; set; } = .5f;
    public float ValueOrError() => HasValue ? Value : throw new InvalidOperationException("No duration ratio");
}

public sealed class ObservationBuffActors
{
    public Dictionary<int, List<ObservationBuffEntry>> Items { get; } = new();
    public ObservationOption<List<ObservationBuffEntry>> GetBuffEntries(int entityId)
        => new() { Value = Items.TryGetValue(entityId, out var entries) ? entries : null };
}

public enum ObservationStatisticType { EntityProduced, EntityLost, EntityKilled, ResourceEarn, ResourceSpent, DamageDealt, ResearchCompleted, StructuresDestroyed }
public sealed class ObservationStatisticActors
{
    public Dictionary<ObservationStatisticType, float> Values { get; } = new() { [ObservationStatisticType.DamageDealt] = 42 };
    public float GetStatistic(ObservationStatisticType type, int battleSlotId) => Values.TryGetValue(type, out var value) ? value : 0;
}
