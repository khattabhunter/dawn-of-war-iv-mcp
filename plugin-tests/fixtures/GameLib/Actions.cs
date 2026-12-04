using KingArt.BattleLib.Actors;
using KingArt.BattleLib.Abilities;
using KingArt.BattleLib.Systems;
using KingArt.BattleLib.Resources;

namespace KingArt.GameLib;

public enum NativeOptionId { Invalid = -1 }
public enum NativeStatus { Visible, Hidden, Locked }
public sealed class NativeCondition { public bool IsValid=true; public bool Enabled=true; public string AdditionalTooltip="fixture condition"; }
public sealed class NativeConditions { public bool AllValid {get;set;}=true; public List<NativeCondition> Conditions {get;}=new(); }
public sealed class NativeOption
{
    public int ProductionOptionModelId {get;set;}=100;
    public int ModelId {get;set;}=100;
    public string Identifier {get;set;}="fixture_native_unit";
    public NativeStatus Status=NativeStatus.Visible;
    public string LockedReason="TemporarilyLocked";
    public NativeConditions ConditionsActor=new();
    public NativeConditions GlobalConditionsActor=new();
    public NativeConditions LocalConditionsActor=new();
    public object BuildCost {get;set;} = new ResourceCost[] { new(KingArt.BattleLib.Resources.ResourceType.Requisition,20) };
    public ResourceCost[] UpgradeCost {get;set;} = { new(KingArt.BattleLib.Resources.ResourceType.Power,10) };
    public float BuildTime=>2.5f;
    public bool Initialized=true;
    public bool IsAvailable=true;
    public bool IsResearched;
    public bool IsOtherResearching;
    public int Duration=50;
    public int QueuePosition=-1;
    public bool Available=true;
    public string UnavailableReason="None";
    public float UpgradeTime=3;
    public bool Hidden;
    public string Provider="Unit";
}
public sealed class NativePool<T>
{
    public List<T> Items {get;}=new();
    public List<T>.Enumerator GetEnumerator()=>Items.GetEnumerator();
}
public sealed class NativeProductionProgress
{
    public string ProductionIdentifier="fixture_native_unit";
    public float ProductionTime=2.5f;
    public float ProductionProgressNormalized=0.4f;
}
public sealed class NativeProducer
{
    public NativePool<NativeOption> ProductionOptions {get;}=new();
    public NativeProductionProgress[] Progress {get;set;}=Array.Empty<NativeProductionProgress>();
    public int ProgressReads {get;set;}
    public NativeProductionProgress[] ActiveProductionProgress() { ProgressReads++; return Progress; }
    public bool HasProductionProgress() { ProgressReads++; return Progress.Length!=0; }
}
public sealed class NativeProductionActors
{
    public Dictionary<int,NativeProducer> Producers {get;}=new();
    public int ProducerReads {get;set;}
    public bool IsProducer(int id) { ProducerReads++; return Producers.ContainsKey(id); }
    public NativeProducer GetProducerActor(int id) { ProducerReads++; return Producers[id]; }
}
public sealed class NativeResearchOptions { public List<NativeOption> ResearchOptions=new(); }
public sealed class NativeResearchActors
{
    public Dictionary<int,NativeResearchOptions> Options {get;}=new();
    public bool TryGetResearchOptionsActor(int id,out NativeResearchOptions? options)=>Options.TryGetValue(id,out options);
}
public sealed class NativeUpgradeSlot
{
    public int Id=3;
    public string SlotState="Free";
    public string SlottedUpgrade="";
    public List<NativeOption> UpgradeOptions=new();
}
public sealed class NativeUpgradeOptions { public List<NativeUpgradeSlot> UpgradeSlots {get;}=new(); }
public sealed class NativeUpgradeActors
{
    public Dictionary<int,NativeUpgradeOptions> Options {get;}=new();
    public bool TryGetUpgradeOptionsActor(int id,out NativeUpgradeOptions? options)=>Options.TryGetValue(id,out options);
}
public sealed class NativeConstructionActors
{
    public bool IsInitialized {get;set;}=true;
    public Dictionary<int,List<NativeOption>> EntityOptions {get;}=new();
    public List<NativeOption> GlobalOptions {get;}=new();
    public void GetEntityConstructionOptions(int id,List<NativeOption> fill){if(EntityOptions.TryGetValue(id,out var options))fill.AddRange(options);}
    public void GetGlobalConstructionOptions(int slot,List<NativeOption> fill)=>fill.AddRange(GlobalOptions);
}
public sealed class NativeAbilityActors
{
    public Dictionary<int,List<BuffAbilityActor>> Abilities {get;}=new();
    public void GetAbilities(int id,List<BuffAbilityActor> fill){if(Abilities.TryGetValue(id,out var abilities))fill.AddRange(abilities);}
}
public sealed partial class Resources
{
    public float ActionBudget {get;set;}=100;
    public int AffordabilityReads {get;set;}
    public bool CanPayResource(int slot,ResourceCost cost) { AffordabilityReads++; return cost.Amount<=ActionBudget; }
}
public sealed partial class BattleView
{
    public NativeProductionActors ProductionSystemActor {get;}=new();
    public NativeResearchActors ResearchSystemActor {get;}=new();
    public NativeUpgradeActors UpgradeSystemActor {get;}=new();
    public NativeConstructionActors ConstructionSystemActor {get;}=new();
    public NativeAbilityActors AbilitySystemActor {get;}=new();
}
public sealed partial class Game
{
    public List<(string Kind,int EntityId,int NativeId,int? Slot,int TargetId)> NativeActions {get;}=new();
    public bool ThrowOnNativeAction {get;set;}
    private void CaptureAction(string kind,int entity,int id,int? slot=null,int target=-1)
    {
        if(ThrowOnNativeAction)throw new InvalidOperationException("fixture native action error");
        NativeActions.Add((kind,entity,id,slot,target));
    }
    public void StartProduction(int entityId,int slot,NativeOptionId option)=>CaptureAction("produce",entityId,(int)option);
    public void StartResearch(int entityId,int slot,NativeOptionId option)=>CaptureAction("research",entityId,(int)option);
    public void StartUpgrade(int entityId,int slot,NativeOptionId option,int upgradeSlot)=>CaptureAction("upgrade",entityId,(int)option,upgradeSlot);
    public void StartConstruction(int slot,NativeOptionId option,Vectrics.Vector2D position,float direction,bool queued)
        =>CaptureAction("construct",SelectedEntityIds.SingleOrDefault(-1),(int)option);
    public void UseAbility(AbilityType type,AbilityId abilityId,int target,Vectrics.Vector2D position,Vectrics.Vector2D direction,bool modifier,bool queued)
        =>CaptureAction("ability",SelectedEntityIds.SingleOrDefault(-1),(int)abilityId,null,target);
}
