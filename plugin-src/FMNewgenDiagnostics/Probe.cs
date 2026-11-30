using System.Reflection;
using FMTeamBindings;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace FMNewgenDiagnostics;

internal sealed class Probe
{
    private readonly BindingObserver decoder;
    private readonly List<object> roots=new();
    private object? group;
    private MethodInfo? dispose,done,count,read;
    internal bool CleanupFailed { get; private set; }
    internal string Stage { get; private set; }="screen";
    internal object? Schema { get; private set; }
    internal object? Enums { get; private set; }
    internal string[] Paths { get; private set; }=Array.Empty<string>();
    internal Probe(BindingObserver decoder) { this.decoder=decoder; }

    internal static (object Header,object Image,string Address) Screen(long expected)
    {
        var documents=Api.Objects(Api.Type("UnityEngine.UIElements.UIDocument"))
            .Where(d => Api.Get(d,"name") as string is "PanelManager" or "MainUIDocument").Take(3).ToArray();
        var headers=new List<object>(); var seen=new HashSet<IntPtr>();
        foreach(var document in documents)
        {
            var root=Api.Get(document,"rootVisualElement");
            if(root is null) continue;
            foreach(var header in Api.Elements(root).Where(e => Api.Get(e,"name") as string=="ReportHeader"))
            {
                var rect=Api.Get(header,"worldBound")!;
                if(Convert.ToSingle(Api.Get(rect,"width"))>=800 && Convert.ToSingle(Api.Get(rect,"height"))>0
                    && header is Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase native && seen.Add(native.Pointer)) headers.Add(header);
            }
        }
        if(headers.Count!=1) throw new InvalidOperationException("open_one_full_player_overview");
        var elements=Api.Elements(headers[0]);
        var picture=Api.Named(elements,"PersonPicture") ?? throw new InvalidOperationException("person_picture_missing");
        var image=Api.Cast(Api.Named(Api.Elements(picture),"PersonImage"),Api.Type("SI.UI.Image"))
            ?? throw new InvalidOperationException("person_image_missing");
        var address=Api.Get(image,"m_imageAddressableID") as string
            ?? throw new InvalidOperationException("portrait_address_not_string");
        if(!RequestPolicy.MatchesPortrait(address,expected))
            throw new InvalidOperationException(address.StartsWith("person_") ? "default_newgen_face_required" : "portrait_player_id_mismatch");
        return(headers[0],image,address);
    }
    private static object PersonKey(object header,object owner)
    {
        var keyType=Api.Type("SI.Bindable.Bindings+Key"); var nodeType=Api.Type("SI.Bindable.IReadOnlyNode");
        var find=Api.Method(owner.GetType(),"TryGetNode",false,keyType.FullName!+"&",nodeType.FullName!+"&");
        object? Node(object key) { var args=new object?[] { key,null }; return find.Invoke(owner,args) is true ? args[1] : null; }
        foreach(var element in Api.Elements(header))
        {
            var remap=Api.Cast(element,Api.Type("SI.Bindable.BindingRemapper"));
            if(remap is null) continue;
            var component=Api.Cast(remap,Api.Type("SI.Bindable.IBindableComponent"));
            if(component is null) continue;
            var view=Api.Method(Api.Type("SI.Bindable.IBindableComponent"),"GetView",false).Invoke(component,null);
            if(view is null) continue;
            var node=Node(Api.Get(view,"Key")!); if(node is null) continue;
            var mapping=Api.Get(remap,"Mappings") as System.Collections.IEnumerable;
            var from=new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "objectID" };
            if(mapping is not null) foreach(var item in mapping)
            {
                var to=Api.Get(item,"to") as string;
                if(to?.StartsWith("person.",StringComparison.OrdinalIgnoreCase)==true && Api.Get(item,"from") is string name) from.Add(name);
                if(from.Count>64) throw new InvalidOperationException("mapping_limit");
            }
            var visited=new HashSet<IntPtr>();
            for(var child=Api.Get(node,"FirstChild");child is not null;child=Api.Get(child,"NextSibling"))
            {
                if(child is not Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase native || !visited.Add(native.Pointer) || visited.Count>256)
                    throw new InvalidOperationException("binding_child_limit");
                if(!from.Contains(Api.Get(child,"Name") as string ?? "")) continue;
                var target=Node(Api.Get(child,"Alias")!); var person=target is null ? null : Api.Get(target,"Parent");
                if(person is not null) return Api.Get(person,"Key")!;
            }
        }
        throw new InvalidOperationException("person_binding_not_found");
    }
    internal void Begin(object header,object owner,SchemaResult schema)
    {
        if(group is not null) throw new InvalidOperationException("query_already_started");
        Stage="appearance_schema";
        Schema=schema;
        var names=new[] { "Ethnicity","SkinTone","HairColour","HairColor","HairLength","HairStyle","Hairstyle",
            "EyeColour","EyeColor","FacialHairLength","FacialHairType","FacialHairColour","Beard","BodyType","Height","Weight" };
        Paths=new[] { "UniqueId" }.Concat(schema.properties.Where(p => p.kind=="Value" && names.Contains(p.name)
            && p.errors.Count==0).Select(p => "NewgenAppearanceDescription."+p.name)).Distinct().ToArray();
        var enums=new Dictionary<string,object>();
        foreach(var name in new[] { "Ethnicity","SkinTone","HairLength","HairColour","EyeColour","FacialHairLength","BodyType" })
        { try { var type=Api.Type("SI.Match."+name); if(type.IsEnum) enums[type.FullName!]=Enum.GetNames(type).ToDictionary(n=>n,n=>Enum.Format(type,Enum.Parse(type,n),"D")); } catch { } }
        Enums=enums;
        Stage="person_binding";
        var key=PersonKey(header,owner); var bindings=Api.Type("SI.Bindable.Bindings"); var keyType=key.GetType();
        Stage="group_signatures";
        var flags=Api.Type("SI.Bindable.Bindings+GroupFlags");
        var max=Api.Method(bindings,"get_MaxGroupSize",true);
        if(max.ReturnType!=typeof(int) || (int)max.Invoke(null,null)!<Paths.Length) throw new InvalidOperationException("group_size_limit");
        var create=Api.Method(bindings,"CreateGroup",false,keyType.FullName!,flags.FullName!);
        var builderType=create.ReturnType;
        var add=builderType.GetMethods().Single(m=>m.Name=="Add" && !m.IsStatic && !m.ContainsGenericParameters
            && m.ReturnType==builderType && m.GetParameters().Length==3 && m.GetParameters()[0].ParameterType==typeof(int)
            && m.GetParameters()[1].ParameterType==keyType.MakeByRefType());
        var span=add.GetParameters()[2].ParameterType.GetElementType()!;
        if(!span.IsGenericType || span.GetGenericTypeDefinition().FullName!="Il2CppSystem.ReadOnlySpan`1"
            || span.GetGenericArguments()[0]!=typeof(char)) throw new InvalidOperationException("unexpected_span");
        var spanCtor=span.GetConstructors().Single(c=>c.GetParameters().Length==1
            && c.GetParameters()[0].ParameterType.IsAssignableFrom(typeof(Il2CppStructArray<char>)));
        var build=Api.Method(builderType,"Build",false,"SI.Bindable.Bindings+GroupChangedCallback");
        var groupType=build.ReturnType;
        dispose=Api.Method(groupType,"Dispose",false); done=Api.Method(groupType,"get_IsDone",false);
        count=Api.Method(groupType,"get_Count",false); read=Api.Method(groupType,"Get",false,"System.Int32");
        if(dispose.ReturnType!=typeof(void) || done.ReturnType!=typeof(bool) || count.ReturnType!=typeof(int)
            || read.ReturnType.FullName!="SI.Core.TypedValue") throw new InvalidOperationException("unexpected_group_signature");
        // No Set/Create root, channel, game property write or UI navigation. Dispose releases the read group.
        Stage="create_read_group";
        object builder;
        try { builder=create.Invoke(owner,new[] { key,Api.EnumValue(flags,"None") })!; }
        catch { CleanupFailed=true;roots.Add(owner);throw; }
        roots.Add(owner); roots.Add(builder);
        try
        {
            for(var i=0;i<Paths.Length;i++)
            { var chars=new Il2CppStructArray<char>(Paths[i].ToCharArray()); roots.Add(chars); var path=spanCtor.Invoke(new object[] { chars }); roots.Add(path);
                builder=add.Invoke(builder,new[] { (object)i,key,path })!; roots.Add(builder); }
            group=build.Invoke(builder,new object?[] { null }) ?? throw new InvalidOperationException("group_missing"); roots.Add(group);
            if((int)count.Invoke(group,null)! != Paths.Length) throw new InvalidOperationException("group_count_mismatch");
            Stage="poll_read_group";
        }
        catch { if(group is null) CleanupFailed=true; throw; }
    }
    internal Dictionary<string,ObservedValue>? Poll(long expected)
    {
        if(group is null || done!.Invoke(group,null) is not true) return null;
        var id=decoder.DecodeSupplied(read!.Invoke(group,new object[] { 0 })!);
        if(id.error is not null || !RequestPolicy.MatchesId(id.scalar,expected)) throw new InvalidOperationException("queried_player_id_mismatch");
        var values=new Dictionary<string,ObservedValue>();
        for(var i=1;i<Paths.Length;i++) values[Paths[i]]=decoder.DecodeSupplied(read.Invoke(group,new object[] { i })!);
        Stage="read_group_complete";return values;
    }
    internal void Close()
    {
        if(group is not null) { try { dispose!.Invoke(group,null); group=null; } catch { CleanupFailed=true; throw; } }
        if(!CleanupFailed) roots.Clear(); // Keep native wrappers rooted if cleanup was uncertain; do not run another probe.
    }
}
