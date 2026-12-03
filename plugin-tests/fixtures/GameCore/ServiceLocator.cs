namespace KingArt.GameCore;
public static class ServiceLocator
{
    public static readonly Dictionary<Type,object> Services = new();
    public static T GetService<T>() => (T)Services[typeof(T)];
}
