// Managed doubles exercise the production iterator/reflective getters, not Unity or game execution.
namespace Il2CppInterop.Runtime
{
    public static class Il2CppType { public static object From(System.Type type)=>type; }
}
namespace Il2CppInterop.Runtime.InteropTypes
{
    public class Il2CppObjectBase { public IntPtr Pointer { get; init; } public T? TryCast<T>() where T:class=>this as T; }
}
public class FakeElement
{
    public static int HierarchyReads;
    public string name { get; init; }="";
    public bool Shown { get; set; }=true;
    public float Width { get; init; }=1000;
    public float Height { get; init; }=400;
    public object? panel { get; set; }=new();
    public FakeElement? parent { get; set; }
    public bool visible=>Shown;
    public UnityEngine.UIElements.DisplayStyle Display { get; set; }=UnityEngine.UIElements.DisplayStyle.Flex;
    public FakeStyle resolvedStyle=>new(Display);
    public string m_imageAddressableID { get; set; }="";
    public List<FakeElement> Children { get; }=new();
    public FakeRect worldBound=>new(Width,Height);
    public FakeHierarchy hierarchy { get { HierarchyReads++;return new(this); } }
}
public sealed record FakeRect(float width,float height);
public sealed record FakeStyle(UnityEngine.UIElements.DisplayStyle display);
public sealed class FakeHierarchy(FakeElement element)
{
    public int childCount=>element.Children.Count;
    public FakeElement ElementAt(int index)=>element.Children[index];
}
namespace UnityEngine.UIElements
{
    public enum DisplayStyle { Flex,None,Contents }
    public sealed class VisualElement:FakeElement { public List<VisualElement> NamedMatches { get; }=new(); }
    public readonly struct UQueryBuilder<T>(List<T> values)
    { public List<T> ToList()=>values.ToList(); }
}
public static class FakeQueries
{
    public static int Queries;
    public static UnityEngine.UIElements.UQueryBuilder<UnityEngine.UIElements.VisualElement> Query(
        UnityEngine.UIElements.VisualElement root,string name,string? className)
    { Queries++;return new(root.NamedMatches.Where(e=>e.name==name).ToList()); }
}
