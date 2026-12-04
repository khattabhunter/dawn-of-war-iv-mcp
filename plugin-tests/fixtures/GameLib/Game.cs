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
    public sealed partial class Resources
    {
        public float GetResource(int slot,ResourceType type) => type==ResourceType.Requisition?123.5f:40;
        public float GetResourceLimit(int slot,ResourceType type) => 999;
        public float GetResourceNetIncomePerSecond(int slot,ResourceType type) => 2.5f;
    }
    public sealed partial class BattleView
    {
        public bool SystemActorsReady {get;set;}=true;
        public bool GameFinished {get;set;}
        public int CurrentTick {get;set;}=100;
        public Resources ResourceSystemActor {get;}=new();
        public SpatialActors SpatialSystemActor {get;}=new();
        private readonly Dictionary<int,SelectionActor> _selectionActors=new();
        public SelectionActor GetSelectionActor(int playerId)
        {
            if(!_selectionActors.TryGetValue(playerId,out var actor))_selectionActors[playerId]=actor=new();
            return actor;
        }
    }
    public sealed class SelectionActor { public List<int> SelectedEntities=new(); }
    public sealed record CapturedOrder(string Kind,int[] EntityIds,int? TargetId);
    public enum SpatialId { Unknown }
    public sealed class SpatialActor(int id) { public Vectrics.Vector2D Position {get;}=new(id,id+2); }
    public sealed class SpatialActors
    {
        public bool HasSpatialModel(int id,out SpatialId spatialId){spatialId=(SpatialId)id;return true;}
        public SpatialActor GetSpatialModelActor(SpatialId id)=>new((int)id);
    }
    public sealed partial class Game
    {
        public bool IsMultiplayerGame {get;set;}
        public bool IsBattleRunning {get;set;}=true;
        public GameState State {get;set;}=GameState.LocalPlaying;
        public int LocalPlayerId {get;set;}=1;
        public int LocalPlayerBattleSlotId {get;set;}=1;
        public long BattleGeneration {get;set;}=7;
        public string CurrentGameID {get;set;}="fixture-session-1";
        public BattleView BattleView {get;set;}=new();
        public List<string> Calls {get;}=new();
        public List<CapturedOrder> IssuedCommands {get;}=new();
        public List<int> SelectedEntityIds=>BattleView.GetSelectionActor(LocalPlayerId).SelectedEntities;
        private readonly Queue<(SelectionMode Mode,int Id,int Slot)> _pendingSelections=new();
        public int PendingSelectionCount=>_pendingSelections.Count;
        public Vectrics.Vector2D LastDestination {get;private set;}
        public bool ThrowOnMove {get;set;}
        public void Select(SelectionMode mode,int id,int slot)
        {
            Calls.Add($"select:{mode}:{id}:{slot}");
            _pendingSelections.Enqueue((mode,id,slot));
        }
        public void ApplySelectionActions()
        {
            while(_pendingSelections.TryDequeue(out var action))
            {
                if(action.Mode==SelectionMode.Clear)SelectedEntityIds.Clear();
                else if(action.Mode==SelectionMode.AddEntities&&!SelectedEntityIds.Contains(action.Id))SelectedEntityIds.Add(action.Id);
            }
        }
        public void AdvanceTick(bool applySelection=true)
        {
            if(applySelection)ApplySelectionActions();
            BattleView.CurrentTick++;
        }
        private void Capture(string kind,int? targetId=null)=>IssuedCommands.Add(new(kind,SelectedEntityIds.ToArray(),targetId));
        public void Move(Vectrics.Vector2D destination,Vectrics.Vector2D direction,int target,bool queued)
        {
            if(ThrowOnMove)throw new InvalidOperationException("fixture native error");
            Capture("move");if(SelectedEntityIds.Count>0)LastDestination=destination;Calls.Add("move");
        }
        public void AttackMove(Vectrics.Vector2D destination,bool queued){Capture("attack_move");if(SelectedEntityIds.Count>0)LastDestination=destination;Calls.Add("attack_move");}
        public void Attack(int target,bool queued){Capture("attack",target);Calls.Add($"attack:{target}");}
        public void Halt(){Capture("stop");Calls.Add("stop");}
    }
}
