// Managed doubles exercise the production iterator/reflective getters, not Unity or game execution.
namespace Il2CppInterop.Runtime
{
    public static class Il2CppType { public static object From(System.Type type)=>type; }
}
namespace Il2CppInterop.Runtime.InteropTypes
{
    public class Il2CppObjectBase { public T? TryCast<T>() where T:class=>this as T; }
}
public class FakeElement
{
    public static int HierarchyReads;
    public string name { get; init; }="";
    public bool Shown { get; init; }=true;
    public List<FakeElement> Children { get; }=new();
    public FakeRect worldBound=>new(Shown ? 1000 : 0,Shown ? 400 : 0);
    public FakeHierarchy hierarchy { get { HierarchyReads++;return new(this); } }
}
public sealed record FakeRect(float width,float height);
public sealed class FakeHierarchy(FakeElement element)
{
    public int childCount=>element.Children.Count;
    public FakeElement ElementAt(int index)=>element.Children[index];
}
namespace UnityEngine.UIElements
{
    public sealed class VisualElement:FakeElement { public List<VisualElement> NamedMatches { get; }=new(); }
    public readonly struct UQueryBuilder<T>(List<T> values)
    { public List<T> ToList()=>values.ToList(); }
}
public static class FakeQueries
{
    public static int Queries;
    public static UnityEngine.UIElements.VisualElement? Q(UnityEngine.UIElements.VisualElement root,string name,string? className)
        =>root.NamedMatches.FirstOrDefault(e=>e.name==name);
    public static UnityEngine.UIElements.UQueryBuilder<UnityEngine.UIElements.VisualElement> Query(
        UnityEngine.UIElements.VisualElement root,string name,string? className)
    { Queries++;return new(root.NamedMatches.Where(e=>e.name==name).ToList()); }
}
