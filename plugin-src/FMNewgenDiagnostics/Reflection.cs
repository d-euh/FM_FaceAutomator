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
    internal static object Identity(object element)=>element is Il2CppObjectBase native ? native.Pointer : element;
    internal static string ImageVisibility(object image)
    {
        if(!Visible(image)) return "image_has_no_bounds";
        if(Get(image,"panel") is null) return "image_detached";
        if(Get(image,"visible") is not bool visible) throw new InvalidOperationException("unexpected_ui_visibility_type");
        if(!visible) return "image_visibility_hidden";
        var seen=new HashSet<object>();
        for(object? current=image;current is not null;current=Get(current,"parent"))
        {
            if(!seen.Add(Identity(current)) || seen.Count>128) throw new InvalidOperationException("ui_parent_limit");
            var style=Get(current,"resolvedStyle") ?? throw new InvalidOperationException("ui_style_missing");
            var display=Get(style,"display") ?? throw new InvalidOperationException("ui_display_missing");
            if(!display.GetType().IsEnum || display.GetType().FullName!="UnityEngine.UIElements.DisplayStyle")
                throw new InvalidOperationException("unexpected_ui_display_type");
            var name=Enum.GetName(display.GetType(),display) ?? throw new InvalidOperationException("unknown_ui_display");
            if(name=="None") return "ancestor_display_none";
        }
        return "displayed";
    }
    private static readonly Queue<object> searchTrace=new();
    internal static void ResetSearchTrace()=>searchTrace.Clear();
    internal static object[] SearchTrace()=>searchTrace.ToArray();
    private static object Bounds(object element)
    {
        var rect=Get(element,"worldBound")!;
        float? Dimension(string name) { var n=Convert.ToSingle(Get(rect,name));return float.IsFinite(n)?n:null; }
        return new { width=Dimension("width"),height=Dimension("height") };
    }
    private static void Search(string name,string mode,int? count=null,int? visible=null,object[]? boxes=null)
    {
        if(searchTrace.Count==24) searchTrace.Dequeue();
        searchTrace.Enqueue(new { name,mode,matches=count,nonzero_bounds_matches=visible,boxes });
    }
    internal static void ObserveImage(object image,bool requested,string visibility)
    {
        var rect=Get(image,"worldBound")!;
        float? Dimension(string name) { var n=Convert.ToSingle(Get(rect,name));return float.IsFinite(n)?n:null; }
        if(searchTrace.Count==24) searchTrace.Dequeue();
        searchTrace.Enqueue(new { name="PersonImage",mode="profile_candidate",requested_id_matches=requested,
            visibility,width=Dimension("width"),height=Dimension("height") });
    }
    internal static IReadOnlyList<object> NamedAll(object root,string name,Type? queryApi=null)
    {
        const string visual="UnityEngine.UIElements.VisualElement";
        queryApi ??= Type("UnityEngine.UIElements.UQueryExtensions");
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
        var result=new List<object>();var visible=0;
        for(var i=0;i<size;i++)
        {
            var candidate=item.Invoke(list,new object[] { i });
            if(candidate is null) continue;
            result.Add(candidate);if(Visible(candidate)) visible++;
        }
        Search(name,"Query_complete",size,visible,result.Take(4).Select(Bounds).ToArray());return result;
    }
    internal static object EnumValue(Type type, string name) => type.IsEnum && Enum.IsDefined(type, name)
        ? Enum.Parse(type, name) : throw new InvalidOperationException("enum_signature_unavailable:" + name);
}

internal static class ScreenSelection
{
    internal static (object Header,object Image,string Address) Find(IEnumerable<object> roots,long expected,
        Func<object,object?> castImage,Type? queryApi=null)
    {
        var selected=new List<(object Header,object Image,string Address)>();var seen=new HashSet<object>();
        var headers=0;var pictures=0;var images=0;var displayed=0;var lookups=0;
        IReadOnlyList<object> Named(object root,string name)
        {
            if(++lookups>128) throw new InvalidOperationException("ui_named_lookup_limit");
            return Api.NamedAll(root,name,queryApi);
        }
        foreach(var root in roots.Take(3))
        foreach(var header in Named(root,"ReportHeader"))
        {
            headers++;
            foreach(var picture in Named(header,"PersonPicture"))
            {
                pictures++;
                foreach(var raw in Named(picture,"PersonImage"))
                {
                    var image=castImage(raw);if(image is null || !seen.Add(Api.Identity(image))) continue;
                    if(++images>128) throw new InvalidOperationException("ui_named_match_limit");
                    var address=Api.Get(image,"m_imageAddressableID") as string;
                    var requested=address is not null && RequestPolicy.MatchesPortrait(address,expected);
                    var visibility=Api.ImageVisibility(image);Api.ObserveImage(image,requested,visibility);
                    if(visibility!="displayed") continue;
                    displayed++;
                    if(requested) selected.Add((header,image,address!));
                }
            }
        }
        // Containers may use absolute children/display:contents and have no layout rectangle of their own.
        // Only an attached, displayed portrait of the requested player establishes the screen candidate.
        if(selected.Count==1) return selected[0];
        if(headers==0 || selected.Count>1) throw new InvalidOperationException("open_one_full_player_overview");
        if(pictures==0) throw new InvalidOperationException("person_picture_missing");
        if(images==0) throw new InvalidOperationException("person_image_missing");
        if(displayed==0) throw new InvalidOperationException("portrait_not_visible");
        throw new InvalidOperationException("portrait_player_id_mismatch");
    }
}
