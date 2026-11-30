using System.Collections;

namespace FMNewgenDiagnostics;

internal static class Portrait
{
    internal static byte[] Capture(object image)
    {
        var sprite=Api.Get(image,"sprite");
        var texture=(sprite is null ? null : Api.Get(sprite,"texture")) ?? Api.Get(image,"m_createdTexture") ?? Api.Get(image,"image")
            ?? throw new InvalidOperationException("portrait_texture_not_ready");
        var textureType=Api.Type("UnityEngine.Texture");
        texture=Api.Cast(texture,textureType) ?? throw new InvalidOperationException("portrait_texture_type_mismatch");
        var w=Convert.ToInt32(Api.Get(texture,"width")); var h=Convert.ToInt32(Api.Get(texture,"height"));
        var rect=sprite is null ? null : Api.Get(sprite,"textureRect");
        float Number(string name,float fallback) => rect is null ? fallback : Convert.ToSingle(Api.Get(rect,name));
        var x=Number("x",0); var y=Number("y",0); var rw=Number("width",w); var rh=Number("height",h);
        if(w<16 || h<16 || w>8192 || h>8192 || !float.IsFinite(x+y+rw+rh) || x<0 || y<0 || rw<16 || rh<16
            || x+rw>w+1 || y+rh>h+1) throw new InvalidOperationException("invalid_portrait_rect");
        var ratio=Math.Min(1f,512f/Math.Max(rw,rh));
        var width=(int)Math.Round(rw*ratio); var height=(int)Math.Round(rh*ratio);
        var render=Api.Type("UnityEngine.RenderTexture"); var graphic=Api.Type("UnityEngine.Graphics");
        var tex2d=Api.Type("UnityEngine.Texture2D"); var vector=Api.Type("UnityEngine.Vector2"); var rectType=Api.Type("UnityEngine.Rect");
        var format=Api.Type("UnityEngine.RenderTextureFormat"); var readWrite=Api.Type("UnityEngine.RenderTextureReadWrite");
        var textureFormat=Api.Type("UnityEngine.TextureFormat"); var unityObject=Api.Type("UnityEngine.Object");
        // Resolve all signatures before allocating a render target or changing RenderTexture.active.
        var temporary=Api.Method(render,"GetTemporary",true,"System.Int32","System.Int32","System.Int32",format.FullName!,readWrite.FullName!);
        var release=Api.Method(render,"ReleaseTemporary",true,render.FullName!);
        var active=Api.Method(render,"get_active",true); var setActive=Api.Method(render,"set_active",true,render.FullName!);
        var blit=Api.Method(graphic,"Blit",true,textureType.FullName!,render.FullName!,vector.FullName!,vector.FullName!);
        var read=Api.Method(tex2d,"ReadPixels",false,rectType.FullName!,"System.Int32","System.Int32");
        var apply=Api.Method(tex2d,"Apply",false); var pixels=Api.Method(tex2d,"GetPixels32",false);
        var destroy=Api.Method(unityObject,"Destroy",true,unityObject.FullName!);
        var constructor=tex2d.GetConstructor(new[] { typeof(int),typeof(int),textureFormat,typeof(bool) })
            ?? throw new MissingMethodException("Texture2D constructor");
        var old=active.Invoke(null,null); object? target=null,copy=null;
        try
        {
            target=temporary.Invoke(null,new[] { (object)width,height,0,Api.EnumValue(format,"ARGB32"),Api.EnumValue(readWrite,"sRGB") })
                ?? throw new InvalidOperationException("render_target_unavailable");
            blit.Invoke(null,new[] { texture,target,Activator.CreateInstance(vector,rw/w,rh/h)!,Activator.CreateInstance(vector,x/w,y/h)! });
            setActive.Invoke(null,new[] { target });
            copy=constructor.Invoke(new[] { (object)width,height,Api.EnumValue(textureFormat,"RGBA32"),false });
            read.Invoke(copy,new[] { Activator.CreateInstance(rectType,0f,0f,(float)width,(float)height)!,0,0 }); apply.Invoke(copy,null);
            var values=pixels.Invoke(copy,null) as IEnumerable ?? throw new InvalidOperationException("pixels_unavailable");
            var rgba=new byte[width*height*4]; var index=0;
            System.Reflection.FieldInfo[]? channels=null;
            foreach(var pixel in values)
            {
                if(index+4>rgba.Length) throw new InvalidOperationException("pixel_count_mismatch");
                channels ??= new[] { "r","g","b","a" }.Select(n=>pixel.GetType().GetField(n)
                    ?? throw new InvalidOperationException("pixel_type_mismatch")).ToArray();
                foreach(var member in channels) { if(member.FieldType!=typeof(byte)) throw new InvalidOperationException("pixel_type_mismatch");
                    rgba[index++]=(byte)member.GetValue(pixel)!; }
            }
            if(index!=rgba.Length) throw new InvalidOperationException("pixel_count_mismatch");
            return Png.Encode(width,height,rgba);
        }
        finally
        {
            try { setActive.Invoke(null,new[] { old }); }
            finally { try { if(target is not null) release.Invoke(null,new[] { target }); }
                finally { if(copy is not null) destroy.Invoke(null,new[] { copy }); } }
        }
    }
}
