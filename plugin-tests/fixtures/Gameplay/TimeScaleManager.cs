namespace KingArt.TimeScale;
[Flags]
public enum PauseCause { None=0,PauseFeature=1,UserMenu=2 }
public sealed class TimeScaleManager
{
    public HashSet<PauseCause> Causes {get;}=new();
    public bool IsPaused=>Causes.Count>0;
    public PauseCause CurrentCauses=>Causes.Aggregate(PauseCause.None,(a,b)=>a|b);
    public void Pause(PauseCause cause)=>Causes.Add(cause);
    public void Resume(PauseCause cause)=>Causes.Remove(cause);
    public void Update(){}
}
