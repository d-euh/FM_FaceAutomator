// Managed doubles exercise the production iterator/reflective getters, not Unity or game execution.
namespace Il2CppInterop.Runtime
{
    public static class Il2CppType { public static object From(System.Type type)=>type; }
}
namespace Il2CppInterop.Runtime.InteropTypes
{
    public class Il2CppObjectBase { public T? TryCast<T>() where T:class=>this as T; }
}
public sealed class FakeElement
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
