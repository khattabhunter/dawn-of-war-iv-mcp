namespace Vectrics
{
    public readonly struct Vector2D(float x, float y)
    {
        public readonly float x=x;
        public readonly float y=y;
        public float X=>x;
        public float Y=>y;
    }
}
namespace KingArt.GameLib
{
    public enum GameState { LocalPlaying, MultiplayerPlaying, MainMenu, Replay }
    public enum SelectionMode { Clear, AddEntities,SetMainSelection }
    public enum ResourceType { Requisition, Power, Population, Waaagh, ResearchPoints, Dominion, CommandPoints, VictoryPoints }
    public sealed class Resources
    {
        public float GetResource(int slot,ResourceType type) => type==ResourceType.Requisition?123.5f:40;
        public float GetResourceLimit(int slot,ResourceType type) => 999;
        public float GetResourceNetIncomePerSecond(int slot,ResourceType type) => 2.5f;
    }
    public sealed class BattleView
    {
        public bool SystemActorsReady {get;set;}=true;
        public bool GameFinished {get;set;}
        public int CurrentTick {get;set;}=100;
        public Resources ResourceSystemActor {get;}=new();
        public SpatialActors SpatialSystemActor {get;}=new();
    }
    public enum SpatialId { Unknown }
    public sealed class SpatialActor(int id) { public Vectrics.Vector2D Position {get;}=new(id,id+2); }
    public sealed class SpatialActors
    {
        public bool HasSpatialModel(int id,out SpatialId spatialId){spatialId=(SpatialId)id;return true;}
        public SpatialActor GetSpatialModelActor(SpatialId id)=>new((int)id);
    }
    public sealed class Game
    {
        public bool IsMultiplayerGame {get;set;}
        public bool IsBattleRunning {get;set;}=true;
        public GameState State {get;set;}=GameState.LocalPlaying;
        public int LocalPlayerId {get;set;}=1;
        public int LocalPlayerBattleSlotId {get;set;}=1;
        public long BattleGeneration {get;set;}=7;
        public BattleView BattleView {get;set;}=new();
        public List<string> Calls {get;}=new();
        public Vectrics.Vector2D LastDestination {get;private set;}
        public bool ThrowOnMove {get;set;}
        public void Select(SelectionMode mode,int id,int slot)=>Calls.Add($"select:{mode}:{id}:{slot}");
        public void Move(Vectrics.Vector2D destination,Vectrics.Vector2D direction,int target,bool queued)
        {
            if(ThrowOnMove)throw new InvalidOperationException("fixture native error");
            LastDestination=destination;Calls.Add("move");
        }
        public void AttackMove(Vectrics.Vector2D destination,bool queued){LastDestination=destination;Calls.Add("attack_move");}
        public void Attack(int target,bool queued)=>Calls.Add($"attack:{target}");
        public void Halt()=>Calls.Add("stop");
    }
}
