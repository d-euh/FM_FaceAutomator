using System.Collections;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes;

namespace FMNewgenDiagnostics;

internal static class Api
{
    private static readonly Dictionary<(Type,string,bool,string),MethodInfo> methods=new();
    internal static Type Type(string name)
    {
        var assembly = name.StartsWith("UnityEngine.UIElements.") ? "UnityEngine.UIElementsModule"
            : name.StartsWith("UnityEngine.") ? "UnityEngine.CoreModule"
            : name.StartsWith("FM.UI.") ? "FM.UI" : name.StartsWith("SI.UI.") ? "SI.UI"
            : name.StartsWith("SI.Bindable.") ? "SI.Bindable" : name.StartsWith("SI.Match.") ? "SI.Match" : "SI.Core";
        return Assembly.Load(assembly).GetType(name, true)!;
    }
    internal static MethodInfo Method(Type type, string name, bool isStatic, params string[] args)
    {
        var key=(type,name,isStatic,string.Join("|",args));
        if(methods.TryGetValue(key,out var cached)) return cached;
        var found=type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Where(m => m.Name == name && m.IsStatic == isStatic && !m.ContainsGenericParameters
                && m.GetParameters().Select(p => p.ParameterType.FullName).SequenceEqual(args)).Take(2).ToArray();
        if(found.Length!=1) throw new MissingMethodException(type.FullName,name+"("+string.Join(",",args)+")");
        return methods[key]=found[0];
    }
    internal static object? Get(object owner, string name) => Method(owner.GetType(), "get_" + name, false).Invoke(owner, null);
    internal static object? Cast(object? value, Type type)
    {
        if (value is null) return null;
        if (type.IsInstanceOfType(value)) return value;
        if (value is not Il2CppObjectBase) return null;
        return typeof(Il2CppObjectBase).GetMethods().Single(m => m.Name == "TryCast" && m.IsGenericMethodDefinition
            && m.GetParameters().Length == 0).MakeGenericMethod(type).Invoke(value, null);
    }
    internal static IEnumerable<object> Objects(Type type)
    {
        var nativeType = typeof(Il2CppInterop.Runtime.Il2CppType).GetMethods().Single(m => m.Name == "From"
            && !m.IsGenericMethodDefinition && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { typeof(Type) }));
        var array = Method(Type("UnityEngine.Resources"), "FindObjectsOfTypeAll", true, "Il2CppSystem.Type")
            .Invoke(null, new[] { nativeType.Invoke(null, new object[] { type }) }) as IEnumerable
            ?? throw new InvalidOperationException("object_array_unavailable");
        foreach (var item in array) { var cast = Cast(item, type); if (cast is not null) yield return cast; }
    }
    internal static IEnumerable<object> Elements(object root)
    {
        var visited=0; var stack = new Stack<object>(); stack.Push(root);
        while (stack.Count > 0)
        {
            if (++visited > 12000) throw new InvalidOperationException("ui_tree_limit");
            var item = stack.Pop();
            yield return item; // A matched header/portrait stops before unrelated UI descendants are read.
            var hierarchy = Get(item, "hierarchy")!;
            var count = Convert.ToInt32(Get(hierarchy, "childCount"));
            if (count < 0 || count > 12000) throw new InvalidOperationException("ui_child_limit");
            for (var i = count - 1; i >= 0; i--)
                stack.Push(Method(hierarchy.GetType(), "ElementAt", false, "System.Int32").Invoke(hierarchy, new object[] { i })!);
        }
    }
    internal static bool Visible(object element)
    {
        var rect=Get(element,"worldBound")!;
        return Convert.ToSingle(Get(rect,"width"))>0 && Convert.ToSingle(Get(rect,"height"))>0;
    }
    private static readonly Queue<object> searchTrace=new();
    internal static void ResetSearchTrace()=>searchTrace.Clear();
    internal static object[] SearchTrace()=>searchTrace.ToArray();
    private static void Search(string name,string mode,int? count=null,int? visible=null)
    {
        if(searchTrace.Count==24) searchTrace.Dequeue();
        searchTrace.Enqueue(new { name,mode,matches=count,visible_matches=visible });
    }
    internal static object? Named(object root,string name)=>Named(root,name,Type("UnityEngine.UIElements.UQueryExtensions"));
    // The overload also exercises the actual selection path with signature-compatible managed test doubles.
    internal static object? Named(object root,string name,Type queryApi)
    {
        const string visual="UnityEngine.UIElements.VisualElement";
        Search(name,"Q");
        var quick=Method(queryApi,"Q",true,visual,"System.String","System.String");
        if(quick.ReturnType.FullName!=visual) throw new InvalidOperationException("unexpected_ui_query_return");
        var found=quick.Invoke(null,new object?[] { root,name,null });
        if(found is null || Visible(found)) { Search(name,"Q_complete",found is null ? 0 : 1,found is null ? 0 : 1);return found; }
        // Hidden cached panels must never send us back through the full managed UI tree.
        Search(name,"Query_ToList");
        var query=Method(queryApi,"Query",true,visual,"System.String","System.String");
        if(!query.ReturnType.IsGenericType || query.ReturnType.GetGenericTypeDefinition().FullName!="UnityEngine.UIElements.UQueryBuilder`1"
            || query.ReturnType.GetGenericArguments()[0].FullName!=visual) throw new InvalidOperationException("unexpected_ui_query_builder");
        var builder=query.Invoke(null,new object?[] { root,name,null }) ?? throw new InvalidOperationException("ui_query_builder_missing");
        var toList=Method(builder.GetType(),"ToList",false);var listType=toList.ReturnType;
        if(!listType.IsGenericType || listType.GetGenericArguments()[0].FullName!=visual
            || listType.GetGenericTypeDefinition().FullName is not ("Il2CppSystem.Collections.Generic.List`1" or "System.Collections.Generic.List`1"))
            throw new InvalidOperationException("unexpected_ui_query_list_type");
        var count=Method(listType,"get_Count",false);var item=Method(listType,"get_Item",false,"System.Int32");
        if(count.ReturnType!=typeof(int) || item.ReturnType.FullName!=visual) throw new InvalidOperationException("unexpected_ui_query_list");
        var list=toList.Invoke(builder,null) ?? throw new InvalidOperationException("ui_query_list_missing");
        var size=(int)count.Invoke(list,null)!;
        if(size<0 || size>128) { Search(name,"named_match_limit",size);throw new InvalidOperationException("ui_named_match_limit"); }
        object? selected=null;var visible=0;
        for(var i=0;i<size;i++)
        {
            var candidate=item.Invoke(list,new object[] { i });
            if(candidate is null || !Visible(candidate)) continue;
            selected ??= candidate;visible++;
        }
        Search(name,"Query_complete",size,visible);return selected;
    }
    internal static object EnumValue(Type type, string name) => type.IsEnum && Enum.IsDefined(type, name)
        ? Enum.Parse(type, name) : throw new InvalidOperationException("enum_signature_unavailable:" + name);
}
