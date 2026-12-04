namespace Assets.Code.Entities
{
    // Ordinary .NET stand-in for the generated IL2CPP Nullable<EntityType>
    // reference proxy. This tests the argument boundary, not real marshalling.
    public sealed class NullableEntityType
    {
        public NullableEntityType() { }
        public bool HasValue {get;set;}
    }
    public sealed record Entity(int Id,bool Local,bool Visible,bool Selectable,bool Ally=false);
    public sealed class EntityService
    {
        public Dictionary<int,Entity> Items {get;}=new()
        {
            [11]=new(11,true,true,true),[12]=new(12,true,true,false),
            [21]=new(21,false,true,true),[22]=new(22,false,false,true),[31]=new(31,false,true,true,true)
        };
        public NullableEntityType? LastOwnFilter {get;private set;}
        public NullableEntityType? LastKnownFilter {get;private set;}
        public int ExistenceCheckCount {get;private set;}
        private static void ValidateFilter(NullableEntityType filter)
        {
            ArgumentNullException.ThrowIfNull(filter);
            if(filter.HasValue)throw new ArgumentException("Fixture requires the default no-filter nullable proxy.",nameof(filter));
        }
        public List<int> GetOwnEntities(NullableEntityType filter)
        {
            ValidateFilter(filter);LastOwnFilter=filter;return Items.Values.Where(e=>e.Local).Select(e=>e.Id).ToList();
        }
        public List<int> GetKnownEntities(NullableEntityType filter)
        {
            ValidateFilter(filter);LastKnownFilter=filter;return Items.Keys.ToList();
        }
        public bool DoesEntityStillExist(int id){ExistenceCheckCount++;return Items.ContainsKey(id);}
        public bool IsOwner(int id)=>Items[id].Local;
        public bool IsSelectable(int id)=>Items[id].Selectable;
        public string GetEntityIdentifier(int id)=>$"fixture_unit_{id}";
        public string GetEntityType(int id)=>"Unit";
        public float GetVisionRange(int id)=>30;
        public int GetBattleSlotId(int id)=>Items[id].Local?1:2;
        public bool IsVisibleInFogOfWar(int id)=>Items[id].Visible;
        public bool IsAlly(int id)=>Items[id].Ally;
    }
}
namespace KingArt.Spatial
{
    public readonly record struct WorldPosition(float x,float y,float z);
    public sealed class SpatialService
    {
        public WorldPosition GetFloorPosition(int id)=>new(id,0,id+2);
        public Vectrics.Vector2D GetPosition(int id)=>new(id,id+2);
    }
}
