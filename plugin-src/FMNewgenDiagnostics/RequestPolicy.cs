using System.Globalization;
using System.Text.RegularExpressions;

namespace FMNewgenDiagnostics;

public sealed class Request
{
    public int protocol { get; set; }
    public string id { get; set; }="";
    public string session { get; set; }="";
    public long player_id { get; set; }
    public double created_at { get; set; }
    public double expires_at { get; set; }
}
public static class RequestPolicy
{
    public static bool RetryableScreen(string reason) => reason is "open_one_full_player_overview" or "person_picture_missing"
        or "person_image_missing" or "default_newgen_face_required" or "portrait_player_id_mismatch" or "portrait_not_visible";
    public static bool Valid(Request request,string session,double now) => request.protocol==1 && request.session==session
        && Regex.IsMatch(request.id,"^[a-f0-9]{32}$") && request.player_id>0 && request.player_id<=uint.MaxValue
        && double.IsFinite(request.created_at) && double.IsFinite(request.expires_at)
        && request.created_at<=now+5 && request.created_at>=now-120 && request.expires_at>now
        && request.expires_at<=request.created_at+90 && request.expires_at>request.created_at;
    public static bool MatchesPortrait(string address,long expected) => address=="newgen_"+expected.ToString(CultureInfo.InvariantCulture);
    public static bool MatchesId(object? value,long expected) => value is byte or sbyte or short or ushort or int or uint or long or ulong
        && decimal.TryParse(Convert.ToString(value,CultureInfo.InvariantCulture),NumberStyles.None,CultureInfo.InvariantCulture,out var number) && number==expected;
}
