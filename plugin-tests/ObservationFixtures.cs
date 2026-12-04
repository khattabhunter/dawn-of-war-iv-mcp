using System.Text.Json;
using Assets.Code.Entities;
using DawnOfWarIV.McpBridge;
using KingArt.GameCore;
using KingArt.GameLib;
using KingArt.Spatial;
using KingArt.TimeScale;

internal sealed class ObservationFixture
{
    public const int HiddenMemberId = 900022;
    public const int OwnMemberId = 1011;
    public Game Game { get; } = new();
    public EntityService Entities { get; } = new();
    public TimeScaleManager Time { get; } = new();
    public GameAdapter Adapter { get; }
    public ObservationCombatActors Combat { get; } = new();
    public ObservationUnitActors Units { get; } = new();
    public ObservationStructureActors Structures { get; } = new();
    public ObservationVeterancyActors Veterancy { get; } = new();
    public ObservationConquerActors Conquer { get; } = new();
    public ObservationNavigation Navigation { get; } = new();
    public ObservationBuffActors Buffs { get; } = new();
    public ObservationFixture()
    {
        Game.BattleView.CombatSystemActor = Combat;
        Game.BattleView.UnitSystemActor = Units;
        Game.BattleView.StructureSystemActor = Structures;
        Game.BattleView.VeterancySystemActor = Veterancy;
        Game.BattleView.ConquerSystemActor = Conquer;
        Game.BattleView.NavigationSystemActor = Navigation;
        Game.BattleView.BuffSystemActor = Buffs;
        Entities.Items[OwnMemberId] = new(OwnMemberId, true, false, false);
        Entities.Items[HiddenMemberId] = new(HiddenMemberId, false, false, false);
        Units.Items[11] = new() { MemberIds = new() { OwnMemberId, 21, HiddenMemberId }, AttackTargets = new() { 21, HiddenMemberId } };
        Units.Items[21] = new() { MemberIds = new() { 21, HiddenMemberId } };
        Combat.Items[11] = new();
        Combat.Items[OwnMemberId] = new() { CurrentHealth = 40, MaxHealth = 50 };
        Combat.Items[21] = new() { CurrentHealth = 25, MaxHealth = 100 };
        Combat.Items[HiddenMemberId] = new() { CurrentHealth = 987654, MaxHealth = 987655 };
        Structures.Items[12] = new();
        Veterancy.Items[11] = new();
        Conquer.Items[21] = new();
        Conquer.Items[HiddenMemberId] = new();
        Game.BattleView.ResourceSystemActor.Producers[12] = new() { EntityId = 12 };
        Game.BattleView.ResourceSystemActor.Producers[HiddenMemberId] = new() { EntityId = HiddenMemberId };
        Buffs.Items[11] = new() { new() };
        ServiceLocator.Services[typeof(Game)] = Game;
        ServiceLocator.Services[typeof(EntityService)] = Entities;
        ServiceLocator.Services[typeof(SpatialService)] = new SpatialService();
        Adapter = new GameAdapter(_ => { }, allowControl: true);
        Adapter.ObserveTimeManager(Time);
    }
    public JsonElement Call(string method, object args) => JsonSerializer.SerializeToElement(Adapter.Execute(method, JsonSerializer.SerializeToElement(args)));
}
