using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using FMNewgenDiagnostics;

static void Check(bool valid,string message) { if(!valid) throw new Exception(message); }
const string session="1234567890abcdef1234567890abcdef";
var request=new Request { protocol=1,id=session,session=session,player_id=2000000010,created_at=100,expires_at=190 };
Check(RequestPolicy.Valid(request,session,101),"valid request");
request.expires_at=double.NaN;Check(!RequestPolicy.Valid(request,session,101),"NaN expiry rejected");
request.expires_at=190;Check(!RequestPolicy.Valid(request,session,191),"expired request rejected");
Check(!RequestPolicy.Valid(request,"other",101),"wrong game session rejected");
Check(RequestPolicy.MatchesPortrait("newgen_2000000010",2000000010),"correct newgen portrait");
Check(!RequestPolicy.MatchesPortrait("person_2000000010",2000000010),"replacement face rejected");
Check(!RequestPolicy.MatchesPortrait("newgen_2000000011",2000000010),"different player rejected");
Check(RequestPolicy.MatchesId((uint)2000000010,2000000010),"native numeric ID accepted");
Check(!RequestPolicy.MatchesId("2000000010",2000000010),"opaque string ID rejected");
Check(!RequestPolicy.MatchesId(2000000011L,2000000010),"different queried player rejected");
Check(RequestPolicy.RetryableScreen("person_image_missing"),"wait for a loading portrait");
Check(!RequestPolicy.RetryableScreen("ui_tree_limit"),"a deterministic traversal failure must not wait 90 seconds");

var root=new FakeElement();var header=new FakeElement { name="ReportHeader" };root.Children.Add(header);
var tail=new FakeElement();root.Children.Add(tail);
for(var i=0;i<130;i++) { var branch=new FakeElement();tail.Children.Add(branch);for(var j=0;j<100;j++) branch.Children.Add(new()); }
FakeElement.HierarchyReads=0;
Check(Api.Elements(root).First(e=>Api.Get(e,"name") as string=="ReportHeader")==header,"find header before 13000 unrelated nodes");
Check(FakeElement.HierarchyReads==1,"finding a header must not read its descendants or the unrelated tail");
try { Api.Elements(root).Count();throw new Exception("traversal limit must remain"); }
catch(InvalidOperationException e) { Check(e.Message=="ui_tree_limit","preserve the bounded fallback traversal"); }
// Name lookup includes layoutless containers; it must never scan unrelated descendants.
var queryRoot=new UnityEngine.UIElements.VisualElement();
var hidden=new UnityEngine.UIElements.VisualElement { name="ReportHeader",Shown=false };
var visible=new UnityEngine.UIElements.VisualElement { name="ReportHeader" };
queryRoot.Children.Add(hidden);queryRoot.Children.Add(tail);queryRoot.Children.Add(visible);
queryRoot.NamedMatches.Add(hidden);queryRoot.NamedMatches.Add(visible);
FakeElement.HierarchyReads=0;
Check(Api.NamedAll(queryRoot,"ReportHeader",typeof(FakeQueries)).Count==2,"include hidden and visible named containers");
Check(FakeQueries.Queries==1 && FakeElement.HierarchyReads==0,"query only matching names; never fall back to the full managed tree");
Check(Api.NamedAll(queryRoot,"Missing",typeof(FakeQueries)).Count==0,"missing named elements stay missing");
for(var i=0;i<127;i++) queryRoot.NamedMatches.Add(new() { name="ReportHeader" });
try { Api.NamedAll(queryRoot,"ReportHeader",typeof(FakeQueries));throw new Exception("named-match limit must remain"); }
catch(InvalidOperationException e) { Check(e.Message=="ui_named_match_limit","bound named matches, not the total screen size"); }

var document=new UnityEngine.UIElements.VisualElement();
var layoutlessHeader=new UnityEngine.UIElements.VisualElement { name="ReportHeader",Width=0,Height=0,parent=document };
var layoutlessPicture=new UnityEngine.UIElements.VisualElement { name="PersonPicture",Width=0,Height=0,parent=layoutlessHeader };
var portrait=new UnityEngine.UIElements.VisualElement { name="PersonImage",Width=350,Height=350,parent=layoutlessPicture,m_imageAddressableID="newgen_2000000010" };
document.NamedMatches.Add(layoutlessHeader);layoutlessHeader.NamedMatches.Add(layoutlessPicture);layoutlessPicture.NamedMatches.Add(portrait);
Api.ResetSearchTrace();FakeElement.HierarchyReads=0;
var selected=ScreenSelection.Find(new object[] { document },2000000010,e=>e,typeof(FakeQueries));
Check(selected.Header==layoutlessHeader && selected.Image==portrait,"select the displayed requested portrait inside zero-area containers");
Check(FakeElement.HierarchyReads==0,"screen selection must not walk the managed visual tree");
layoutlessHeader.Display=UnityEngine.UIElements.DisplayStyle.None;
try { ScreenSelection.Find(new object[] { document },2000000010,e=>e,typeof(FakeQueries));throw new Exception("hidden screen must fail"); }
catch(InvalidOperationException e) { Check(e.Message=="portrait_not_visible","reject hidden ancestors even when the image retains a rectangle"); }
layoutlessHeader.Display=UnityEngine.UIElements.DisplayStyle.Contents;
Check(ScreenSelection.Find(new object[] { document },2000000010,e=>e,typeof(FakeQueries)).Image==portrait,"display:contents may have zero bounds");
portrait.Shown=false;
try { ScreenSelection.Find(new object[] { document },2000000010,e=>e,typeof(FakeQueries));throw new Exception("hidden image must fail"); }
catch(InvalidOperationException e) { Check(e.Message=="portrait_not_visible","reject visibility:hidden while a rectangle is retained"); }
portrait.Shown=true;
portrait.panel=null;
try { ScreenSelection.Find(new object[] { document },2000000010,e=>e,typeof(FakeQueries));throw new Exception("detached screen must fail"); }
catch(InvalidOperationException e) { Check(e.Message=="portrait_not_visible","reject detached cached portraits"); }
portrait.panel=new();portrait.m_imageAddressableID="newgen_2000000011";
try { ScreenSelection.Find(new object[] { document },2000000010,e=>e,typeof(FakeQueries));throw new Exception("wrong identity must fail"); }
catch(InvalidOperationException e) { Check(e.Message=="portrait_player_id_mismatch","keep the requested portrait identity guard"); }
portrait.m_imageAddressableID="newgen_2000000010";
Check(ScreenSelection.Find(new object[] { document,document },2000000010,e=>e,typeof(FakeQueries)).Image==portrait,"deduplicate a document alias by image identity");
portrait.parent=portrait;
try { ScreenSelection.Find(new object[] { document },2000000010,e=>e,typeof(FakeQueries));throw new Exception("parent cycle must fail"); }
catch(InvalidOperationException e) { Check(e.Message=="ui_parent_limit","bound the parent visibility walk"); }
portrait.parent=layoutlessPicture;
Check(Api.SearchTrace().Length<=24,"bound metadata-only screen observations");

var pixels=new byte[16*16*4];
for(var i=0;i<pixels.Length;i+=4) { pixels[i]=(byte)(i/(16*4)); pixels[i+3]=255; }
var png=Png.Encode(16,16,pixels);
Check(png.AsSpan(0,8).SequenceEqual(new byte[] { 137,80,78,71,13,10,26,10 }),"PNG signature");
using var compressed=new MemoryStream();
for(var i=8;i<png.Length;)
{
    var length=BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(i,4));var kind=Encoding.ASCII.GetString(png,i+4,4);
    uint crc=0xffffffff;
    for(var j=i+4;j<i+8+length;j++) { crc^=png[j];for(var b=0;b<8;b++) crc=(crc&1)!=0?(crc>>1)^0xedb88320:crc>>1; }
    Check((crc^0xffffffff)==BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(i+8+length,4)),"PNG chunk CRC");
    if(kind=="IDAT") compressed.Write(png,i+8,length);
    i+=length+12;
}
compressed.Position=0; using var zip=new ZLibStream(compressed,CompressionMode.Decompress);using var raw=new MemoryStream();zip.CopyTo(raw);
var rows=raw.ToArray();Check(rows.Length==16*(16*4+1),"PNG scanline length");
Check(rows[0]==0 && rows[1]==15 && rows[15*65+1]==0,"bottom-up Unity pixels become top-down PNG");
try { Png.Encode(2048,16,Array.Empty<byte>());throw new Exception("size must fail"); } catch(ArgumentException) { }
Console.WriteLine("Newgen identity/expiry, named lookup, actual layoutless-container screen selection, hidden/detached/wrong-ID guards, bounds and PNG checks passed.");
