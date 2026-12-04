namespace KingArt.BattleLib.Systems { public enum AbilityId { Invalid = -1 } }
namespace KingArt.BattleLib.Abilities
{
    public enum AbilityType { Buff, Retreat, MultiStep }
    public enum AbilityTargetType { Self, Enemy, Ally, Free, OwnBattleSlot, AnyBattleSlot }
    public enum AbilityExecution { Active, Passive, Hidden }
    public enum AbilityState { ReadyToExecute, Cooldown, Executing }
}
namespace KingArt.BattleLib.Resources
{
    public enum ResourceType { Requisition, Power, Population }
    public readonly struct ResourceCost(ResourceType type, float amount)
    {
        public ResourceType TypeOfResource { get; } = type;
        public float Amount { get; } = amount;
    }
}
namespace KingArt.BattleLib.Actors
{
    using Abilities;
    using Resources;
    using Systems;
    public class BuffAbilityActor
    {
        public AbilityType AbilityType { get; set; } = AbilityType.Buff;
        public AbilityId AbilityId { get; set; } = (AbilityId)400;
        public AbilityTargetType TargetType { get; set; } = AbilityTargetType.Self;
        public AbilityExecution Execution { get; set; } = AbilityExecution.Active;
        public AbilityState State { get; set; } = AbilityState.ReadyToExecute;
        public string Identifier { get; set; } = "fixture_native_buff";
        public int OwnerEntityId { get; set; } = 11;
        public bool ConditionsValid { get; set; } = true;
        public bool Enabled { get; set; } = true;
        public bool CanAfford { get; set; } = true;
        public bool Visible { get; set; } = true;
        public bool IsVisible() => Visible;
        public bool IsEnabled() => Enabled;
        public string GetAbilityDisableReason() => Enabled ? "None" : "FixtureDisabled";
        public List<string> UnavailableReasons { get; } = new();
        public bool IsAutoExecuting() => Execution == AbilityExecution.Passive;
        public ResourceCost[] ResourceCost { get; set; } = Array.Empty<ResourceCost>();
        public float ResourceCostPercent => 1;
        public float CurrentCooldown { get; set; }
        public float MaxCooldown => 10;
        public int CurrentCharges => 2;
        public int MaxCharges => 3;
        public float CurrentChargeRefillCooldown => 0;
        public float MaxChargeRefillCooldown => 20;
        public float ActiveProgress => 0;
        public string ToolTipLocaKeyName => "fixture.name";
        public string ToolTipLocaKeyDescription => "fixture.description";
    }
    public sealed class RetreatAbilityActor : BuffAbilityActor
    {
        public RetreatAbilityActor() { AbilityType = AbilityType.Retreat; AbilityId = (AbilityId)401; Identifier = "fixture_retreat"; }
        public string Eligibility { get; set; } = "True";
        public string IsAbleToRetreat() => Eligibility;
    }
    public sealed class MultiStepAbilityActor : BuffAbilityActor
    {
        public MultiStepAbilityActor() { AbilityType = AbilityType.MultiStep; AbilityId = (AbilityId)402; Identifier = "fixture_multistep"; }
        public string StructureIdentifier { get; set; } = "";
    }
}
