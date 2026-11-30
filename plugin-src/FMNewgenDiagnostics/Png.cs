using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace FMNewgenDiagnostics;

public static class Png
{
    // Pixels from Unity ReadPixels are bottom-up. PNG scanlines are top-down.
    public static byte[] Encode(int width, int height, byte[] rgba)
    {
        if (width < 16 || height < 16 || width > 1024 || height > 1024 || rgba.Length != checked(width * height * 4))
            throw new ArgumentException("invalid_portrait_pixels");
        using var output = new MemoryStream(); output.Write(new byte[] { 137,80,78,71,13,10,26,10 });
        var header = new byte[13]; BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0,4),width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4,4),height); header[8] = 8; header[9] = 6;
        Chunk(output,"IHDR",header);
        using var data = new MemoryStream();
        using (var zip = new ZLibStream(data,CompressionLevel.Fastest,true))
            for (var row=height-1;row>=0;row--) { zip.WriteByte(0); zip.Write(rgba,row*width*4,width*4); }
        Chunk(output,"IDAT",data.ToArray()); Chunk(output,"IEND",Array.Empty<byte>()); return output.ToArray();
    }
    private static void Chunk(Stream output,string kind,byte[] data)
    {
        var length=new byte[4]; BinaryPrimitives.WriteInt32BigEndian(length,data.Length); output.Write(length);
        var name=Encoding.ASCII.GetBytes(kind); output.Write(name); output.Write(data);
        uint crc=0xffffffff;
        foreach (var part in new[] { name,data }) foreach (var b in part)
        { crc^=b; for(var bit=0;bit<8;bit++) crc=(crc&1)!=0 ? (crc>>1)^0xedb88320 : crc>>1; }
        BinaryPrimitives.WriteUInt32BigEndian(length,crc^0xffffffff); output.Write(length);
    }
}
