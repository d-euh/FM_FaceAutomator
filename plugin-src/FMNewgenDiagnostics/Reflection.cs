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
    internal static IEnumerable<object> Elements(object root, Func<object,bool>? descend=null)
    {
        var visited=0; var stack = new Stack<object>(); stack.Push(root);
        while (stack.Count > 0)
        {
            if (++visited > 12000) throw new InvalidOperationException("ui_tree_limit");
            var item = stack.Pop();
            yield return item; // A matched header/portrait stops before unrelated UI descendants are read.
            if(descend is not null && !descend(item)) continue;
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
    private static MethodInfo? query;
    internal static object? Named(object root, string name)
    {
        var visual=Type("UnityEngine.UIElements.VisualElement");
        query ??= Type("UnityEngine.UIElements.UQueryExtensions").GetMethods(BindingFlags.Public|BindingFlags.Static)
            .Single(m=>m.Name=="Q" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length==1
                && m.ReturnType.IsGenericParameter && m.GetParameters().Select(p=>p.ParameterType.FullName)
                    .SequenceEqual(new[] { visual.FullName!,"System.String","System.String" })).MakeGenericMethod(visual);
        var found=query.Invoke(null,new object?[] { root,name,null });
        if(found is null || Visible(found)) return found;
        // Q may find a cached, hidden panel first. Walk lazily and prune matching hidden panels.
        return Elements(root,e=>Get(e,"name") as string!=name || Visible(e))
            .FirstOrDefault(e=>Get(e,"name") as string==name && Visible(e));
    }
    internal static object EnumValue(Type type, string name) => type.IsEnum && Enum.IsDefined(type, name)
        ? Enum.Parse(type, name) : throw new InvalidOperationException("enum_signature_unavailable:" + name);
}
