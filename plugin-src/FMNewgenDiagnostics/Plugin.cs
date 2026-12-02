using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using FMFaceRefresh;
using FMFaceRefresh.Diagnostics;
using FMTeamBindings;

namespace FMNewgenDiagnostics;

[BepInPlugin("io.github.d_euh.fmface.newgendiagnostics","FM Newgen Appearance Diagnostics","0.1.3")]
public sealed class Plugin : BasePlugin
{
    private static Plugin? instance;
    private readonly string session=Guid.NewGuid().ToString("N");
    private readonly string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FMFaceAutomator","newgen-diagnostics");
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private string profile="",reason="initialising";
    private Harmony? harmony;
    private QueryState? state;
    private BindingObserver? decoder;
    private object? bindingOwner;
    private Probe? probe;
    private Descriptors.Scan? schema;
    private Request? active;
    private bool ready,busy;
    private double lastTick=-1,lastStatus=-1;
    private object? failure;
    private string SessionDir=>Path.Combine(root,"sessions",Environment.ProcessId+"-"+session);
    private static double Now=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000.0;
    private static void Write(string file,byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!); var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllBytes(temp,data); File.Move(temp,file,true); } finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    private static void Json(string file,object value)=>Write(file,JsonSerializer.SerializeToUtf8Bytes(value));
    public override void Load()
    {
        instance=this;
        try
        {
            if(!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new InvalidOperationException("unsupported_platform");
            profile=GameProfiles.Resolve(Report.SteamBuild(Paths.GameRootPath),relative=> {
                using var input=File.OpenRead(Path.Combine(Paths.GameRootPath,relative)); using var sha=SHA256.Create();
                return Convert.ToHexString(sha.ComputeHash(input)).ToLowerInvariant(); });
            var tick=Api.Method(Api.Type("SI.Core.TickSubsystem"),"Update",false);
            if(tick.ReturnType!=typeof(void)) throw new InvalidOperationException("unexpected_tick_signature");
            decoder=new BindingObserver(Api.Type); state=new QueryState(Api.Type);
            harmony=new Harmony("io.github.d_euh.fmface.newgendiagnostics");
            harmony.Patch(decoder.Get,postfix:new HarmonyMethod(typeof(Plugin),nameof(ObserveOwner)));
            harmony.Patch(tick,postfix:new HarmonyMethod(typeof(Plugin),nameof(Tick)));
            ready=true; reason="ready";
        }
        catch(Exception e) { harmony?.UnpatchSelf(); reason="initialise:"+e.GetBaseException().GetType().Name; Log.LogWarning(reason); }
        try { Status(); } catch { }
    }
    private static void ObserveOwner(object __instance)
    { if(instance is { ready:true,active:not null,bindingOwner:null }) instance.bindingOwner=__instance; }
    private static void Tick() { try { instance?.Pulse(); } catch { /* Never throw into the game's tick. */ } }
    private void Status()
    {
        Json(Path.Combine(SessionDir,"status.json"),new { protocol=1,kind="fm_newgen_diagnostics_session",session,
            pid=Environment.ProcessId,profile,plugin_version="0.1.3",heartbeat=Now,available=ready,reason,
            request_id=active?.id }); lastStatus=clock.Elapsed.TotalSeconds;
    }
    private void Pulse()
    {
        if(busy || clock.Elapsed.TotalSeconds-lastTick<0.5) return;
        busy=true;lastTick=clock.Elapsed.TotalSeconds;
        try
        {
            if(ready && active is null) Accept();
            if(active is not null)
            {
                if(Now>active.expires_at) Finish("failed","request_expired:"+reason);
                else if(state!.Idle()) Capture(); else reason=state.Reason;
            }
            if(clock.Elapsed.TotalSeconds-lastStatus>=1) Status();
        }
        catch(Exception e)
        {
            var cause=e.GetBaseException();
            failure=new { stage=probe?.Stage,exception=cause.GetType().Name,
                code=cause.Message is "ui_tree_limit" or "ui_child_limit" or "ui_named_match_limit" or "ui_named_lookup_limit" or "ui_parent_limit" ? cause.Message : null,
                member=cause is MissingMemberException ? cause.Message[..Math.Min(256,cause.Message.Length)] : null };
            try { Finish("failed","probe_error:"+e.GetBaseException().GetType().Name); }
            catch { ready=false;reason="report_write_failed"; }
            Log.LogWarning("Newgen diagnostic: "+e.GetBaseException().Message);
        }
        finally { busy=false; }
    }
    private void Accept()
    {
        var requests=Path.Combine(root,"requests",session); Directory.CreateDirectory(requests);
        foreach(var file in Directory.EnumerateFiles(requests,"*.json").OrderBy(f=>f,StringComparer.Ordinal).Take(4))
        {
            if(new FileInfo(file).Length>4096) continue;
            Request? request;
            try { request=JsonSerializer.Deserialize<Request>(File.ReadAllText(file)); } catch(JsonException) { continue; }
            if(request is null || Path.GetFileName(file)!=request.id+".json" || !RequestPolicy.Valid(request,session,Now)) continue;
            if(File.Exists(Path.Combine(SessionDir,"results",request.id,"newgen-diagnostic.json"))) { File.Delete(file);continue; }
            File.Delete(file); active=request; bindingOwner=null; failure=null; reason="waiting_for_player_overview";
            probe=new Probe(decoder!);schema=null;Api.ResetSearchTrace(); return;
        }
    }
    private void Capture()
    {
        var request=active!;
        (object Header,object Image,string Address) screen;
        try { screen=Probe.Screen(request.player_id); }
        catch(InvalidOperationException e) when(RequestPolicy.RetryableScreen(e.Message)) { reason=e.Message;return; }
        if(schema is null)
        {
            var type=Api.Type("FM.UI.NewgenAppearanceDescriptionReference");
            var properties=type.GetMethods(BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly)
                .Single(m=>m.Name=="GetPropertiesInternal" && m.ReturnType==typeof(void) && m.GetParameters().Length==1);
            schema=new Descriptors.Scan(type,properties.GetParameters()[0].ParameterType);
        }
        if(!schema.Done) { schema.Step(16);reason="reading_appearance_schema";return; }
        if(!schema.Result.complete || schema.Result.HasErrors) { Finish("partial","appearance_schema_unavailable",screen);return; }
        if(bindingOwner is null)
        {
            try
            {
                var method=Api.Type("SI.Core.GameSubsystems").GetMethods(BindingFlags.Public|BindingFlags.Static)
                    .Single(m=>m.Name=="TryGet" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length==1
                        && m.ReturnType==typeof(bool) && m.GetParameters().Length==1 && m.GetParameters()[0].ParameterType.IsByRef);
                var arguments=new object?[] { null };
                if(method.MakeGenericMethod(Api.Type("SI.Bindable.Bindings")).Invoke(null,arguments) is true) bindingOwner=arguments[0];
            }
            catch { /* The passive Get observer remains a fallback; no guessed singleton or memory offset. */ }
            if(bindingOwner is null) { reason="waiting_for_ui_binding_owner";return; }
        }
        if(probe!.Paths.Length==0) { probe.Begin(screen.Header,bindingOwner,schema.Result);reason="reading_player_appearance";return; }
        var values=probe.Poll(request.player_id); if(values is null) return;
        // Re-check the visible portrait after asynchronous data has arrived.
        screen=Probe.Screen(request.player_id);
        Finish(values.Count>0 && values.Values.Any(v=>!v.is_null && v.error is null) && values.Values.All(v=>v.error is null) ? "captured" : "partial",
            "raw_appearance_values_and_portrait",screen,values);
    }
    private void Finish(string status,string result,(object Header,object Image,string Address)? screen=null,object? values=null)
    {
        if(active is null) return;
        var request=active; var errors=new List<string>(); byte[]? png=null;
        try { probe?.Close(); } catch { errors.Add("group_cleanup_failed"); }
        if(probe?.CleanupFailed==true) { ready=false;errors.Add("restart_game_before_another_probe"); }
        // A read-path failure must still export a usable, ID-checked portrait when available.
        if(screen is null && state?.Idle()==true) { try { screen=Probe.Screen(request.player_id); } catch { } }
        if(screen is not null)
        {
            try { screen=Probe.Screen(request.player_id); png=Portrait.Capture(screen.Value.Image); }
            catch(Exception e) { errors.Add("portrait_capture:"+e.GetBaseException().GetType().Name); }
        }
        if(status=="captured" && (errors.Count>0 || png is null)) status="partial";
        if(status=="failed" && png is not null) status="partial";
        var directory=Path.Combine(SessionDir,"results",request.id);
        if(png is not null) Write(Path.Combine(directory,"newgen-portrait.png"),png);
        var report=new { kind="fm_newgen_appearance_diagnostic",schema_version=1,protocol=1,id=request.id,session,profile,
            plugin_version="0.1.3",player_id=request.player_id,status,reason=result,completed_at=Now,
            gameplay_state_modified=false,save_files_modified=false,facepack_modified=false,ai_called=false,
            identity_verified=values is not null,portrait_address=screen?.Address,
            portrait_file=png is null ? null : "newgen-portrait.png",
            portrait_sha256=png is null ? null : Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant(),
            appearance_values=values,appearance_schema=probe?.Schema ?? schema?.Result,enum_definitions=probe?.Enums,errors,
            api_stage=probe?.Stage,failure,ui_search=Api.SearchTrace(),
            api_shapes=Shapes(),
            notice="Raw game values; enum-to-appearance meanings are not inferred. Only the requested visible newgen is captured. No AI or game/save/facepack writes. A temporary read group is disposed; no private binding root is created." };
        Json(Path.Combine(directory,"newgen-diagnostic.json"),report);
        active=null;bindingOwner=null;schema=null; if(probe?.CleanupFailed!=true) probe=null;
        reason=ready ? "ready" : "cleanup_uncertain_restart_required";
    }
    private static object Shapes()
    {
        var result=new Dictionary<string,object>();
        foreach(var name in new[] { "FM.UI.NewgenAppearanceDescriptionReference","SI.Bindable.BindingRemapper",
            "SI.Bindable.IBindableComponent","SI.Bindable.IReadOnlyNode","SI.UI.Image",
            "UnityEngine.UIElements.UIDocument","UnityEngine.UIElements.VisualElement","UnityEngine.UIElements.UQueryExtensions",
            "UnityEngine.UIElements.IResolvedStyle","UnityEngine.UIElements.DisplayStyle" })
        { try { result[name]=Descriptors.Shape(Api.Type(name)); } catch(Exception e) { result[name]=e.GetBaseException().GetType().Name; } }
        try { result["UnityEngine.UIElements.UQueryBuilder<VisualElement>"]=Descriptors.Shape(
            Api.Type("UnityEngine.UIElements.UQueryBuilder`1").MakeGenericType(Api.Type("UnityEngine.UIElements.VisualElement"))); }
        catch(Exception e) { result["ui_query_builder_shape_error"]=e.GetBaseException().GetType().Name; }
        return result;
    }
    public override bool Unload()
    {
        if(active is not null || probe?.CleanupFailed==true) return false;
        ready=false;harmony?.UnpatchSelf();instance=null;return true;
    }
}
