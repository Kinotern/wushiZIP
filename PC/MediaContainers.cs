using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace WushiZip;

/// <summary>Steganographier's two MP4 layouts and MKV attachments are separate from Apate.</summary>
public static class MediaContainers
{
    private sealed record Atom(long Offset,long Size,int Header,string Type);
    private static readonly HashSet<string> Containers=new("moov trak mdia minf stbl udta edts dinf mvex moof traf mfra meta".Split(' '));
    private static byte[] FreeHeader(long payload)
    {
        long total=checked(payload+8);byte[] bytes=new byte[total<=uint.MaxValue?8:16];
        BinaryPrimitives.WriteUInt32BigEndian(bytes,total<=uint.MaxValue?(uint)total:1);"free"u8.CopyTo(bytes.AsSpan(4));
        if(bytes.Length==16)BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(8),(ulong)checked(payload+16));return bytes;
    }
    private static List<Atom> Inspect(Stream source)
    {
        var atoms=new List<Atom>();long position=0;byte[] header=new byte[16];
        while(position<source.Length){if(position>source.Length-8)throw new IOException("MP4 原子结构不完整。");source.Position=position;source.ReadExactly(header.AsSpan(0,8));uint size=BinaryPrimitives.ReadUInt32BigEndian(header);int count=8;long length=size;
            if(size==1){source.ReadExactly(header.AsSpan(8,8));ulong wide=BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));if(wide>long.MaxValue)throw new IOException("MP4 原子长度无效。");length=(long)wide;count=16;}
            if(size==0)length=source.Length-position;if(length<count||length>source.Length-position)throw new IOException("MP4 原子长度越界。");
            atoms.Add(new(position,length,count,Encoding.ASCII.GetString(header,4,4)));position+=length;
        }if(atoms.Count==0||atoms[0].Type!="ftyp")throw new IOException("请选择以 ftyp 开头的有效 MP4 封面。");return atoms;
    }
    private static byte[] Patch(byte[] atom,Func<ulong,ulong> adjust,int depth=0)
    {
        if(depth>32||atom.Length<8)throw new IOException("MP4 元数据层数或长度无效。");string type=Encoding.ASCII.GetString(atom,4,4);int header=BinaryPrimitives.ReadUInt32BigEndian(atom)==1?16:8;
        if(type is "stco" or "co64"){
            if(atom.Length<header+8)throw new IOException("MP4 偏移表不完整。");uint count=BinaryPrimitives.ReadUInt32BigEndian(atom.AsSpan(header+4));int oldWidth=type=="stco"?4:8;
            if(count>(atom.Length-header-8)/oldWidth)throw new IOException("MP4 偏移表越界。");var offsets=new ulong[count];bool wide=oldWidth==8;
            for(int index=0;index<count;index++){int at=header+8+index*oldWidth;offsets[index]=adjust(oldWidth==4?BinaryPrimitives.ReadUInt32BigEndian(atom.AsSpan(at)):BinaryPrimitives.ReadUInt64BigEndian(atom.AsSpan(at)));wide|=offsets[index]>uint.MaxValue;}
            int width=wide?8:4;byte[] result=new byte[checked(header+8+(int)count*width)];atom.AsSpan(0,header+8).CopyTo(result);Encoding.ASCII.GetBytes(wide?"co64":"stco").CopyTo(result,4);
            for(int index=0;index<count;index++){int at=header+8+index*width;if(wide)BinaryPrimitives.WriteUInt64BigEndian(result.AsSpan(at),offsets[index]);else BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(at),(uint)offsets[index]);}
            SetSize(result,header);return result;
        }
        if(type=="tfhd"&&atom.Length>=header+16&&(atom[header+3]&1)!=0){byte[] result=(byte[])atom.Clone();BinaryPrimitives.WriteUInt64BigEndian(result.AsSpan(header+8),adjust(BinaryPrimitives.ReadUInt64BigEndian(result.AsSpan(header+8))));return result;}
        if(!Containers.Contains(type))return atom;
        int start=header+(type=="meta"?4:0);if(start>atom.Length)throw new IOException("MP4 元数据不完整。");using var output=new MemoryStream();output.Write(atom,0,start);
        for(int at=start;at<atom.Length;){if(at>atom.Length-8)throw new IOException("MP4 子原子不完整。");long size=BinaryPrimitives.ReadUInt32BigEndian(atom.AsSpan(at));int childHeader=8;
            if(size==1){if(at>atom.Length-16)throw new IOException("MP4 子原子不完整。");ulong wide=BinaryPrimitives.ReadUInt64BigEndian(atom.AsSpan(at+8));if(wide>int.MaxValue)throw new IOException("MP4 元数据过大。");size=(long)wide;childHeader=16;}
            if(size==0)size=atom.Length-at;if(size<childHeader||size>atom.Length-at)throw new IOException("MP4 子原子越界。");byte[] child=atom.AsSpan(at,(int)size).ToArray();byte[] patched=Patch(child,adjust,depth+1);output.Write(patched);at+=(int)size;
        }byte[] data=output.ToArray();SetSize(data,header);return data;
    }
    private static void SetSize(byte[] atom,int header){if(header==16){BinaryPrimitives.WriteUInt32BigEndian(atom,1);BinaryPrimitives.WriteUInt64BigEndian(atom.AsSpan(8),(ulong)atom.Length);}else BinaryPrimitives.WriteUInt32BigEndian(atom,(uint)atom.Length);}
    private static async Task Copy(Stream source,Stream target,long length,CancellationToken stop)
    {byte[] buffer=new byte[1024*1024];while(length>0){stop.ThrowIfCancellationRequested();int count=(int)Math.Min(buffer.Length,length);await source.ReadExactlyAsync(buffer.AsMemory(0,count),stop);await target.WriteAsync(buffer.AsMemory(0,count),stop);length-=count;}}
    public static async Task ReadMp4ZipAsync(string source, string zip, CancellationToken stop)
    {
        await using var video = File.OpenRead(source);
        var atoms = Inspect(video);
        byte[] magic = new byte[4];
        foreach (var atom in atoms.AsEnumerable().Reverse())
        {
            stop.ThrowIfCancellationRequested();
            if (atom.Type != "free") continue;
            foreach (int padding in new[] { 0, 128 })
            {
                long length = atom.Size - atom.Header - padding;
                if (length < 22) continue;
                long start = atom.Offset + atom.Header + padding;
                video.Position = start;
                await video.ReadExactlyAsync(magic, stop);
                if (!magic.AsSpan().SequenceEqual("PK\x03\x04"u8) && !magic.AsSpan().SequenceEqual("PK\x05\x06"u8)) continue;
                video.Position = start;
                await using var output = File.Open(zip, FileMode.CreateNew, FileAccess.Write);
                await Copy(video, output, length, stop);
                return;
            }
        }
        throw new IOException("视频中未找到支持的 MP4 归档。");
    }

    public static async Task Mp4Async(string zip,string output,string cover,bool zarchiver,CancellationToken stop)
    {
        await using var video=File.OpenRead(cover);var atoms=Inspect(video);await using var payload=File.OpenRead(zip);int padding=zarchiver?0:128;byte[] free=FreeHeader(checked(payload.Length+padding));
        await using var target=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024,true);
        async Task Insert(){await target.WriteAsync(free,stop);if(padding>0)await target.WriteAsync(RandomNumberGenerator.GetBytes(padding),stop);payload.Position=0;await Copy(payload,target,payload.Length,stop);}
        if(!zarchiver){video.Position=0;await Copy(video,target,video.Length,stop);await Insert();return;}
        long insertion=atoms[0].Offset+atoms[0].Size,delta=payload.Length+free.Length;var originals=new Dictionary<long,byte[]>();var rewritten=new Dictionary<long,byte[]>();var growth=new Dictionary<long,long>();
        foreach(var atom in atoms.Where(atom=>Containers.Contains(atom.Type))){if(atom.Size>128*1024*1024)throw new IOException("MP4 元数据超过 128 MiB。");video.Position=atom.Offset;byte[] data=new byte[atom.Size];video.ReadExactly(data);originals[atom.Offset]=data;growth[atom.Offset]=0;}
        bool stable=false;for(int iteration=0;iteration<32&&!stable;iteration++){
            ulong Adjust(ulong old){ulong result=checked(old+(old>=(ulong)insertion?(ulong)delta:0));foreach(var entry in growth)if(old>=(ulong)(entry.Key+originals[entry.Key].Length))result=checked(result+(ulong)entry.Value);return result;}
            var next=new Dictionary<long,long>();foreach(var entry in originals){byte[] data=Patch(entry.Value,Adjust);rewritten[entry.Key]=data;next[entry.Key]=data.Length-entry.Value.Length;}stable=next.All(entry=>growth[entry.Key]==entry.Value);growth=next;
        }if(!stable)throw new IOException("MP4 偏移表无法稳定转换。");
        foreach(var atom in atoms){stop.ThrowIfCancellationRequested();if(rewritten.TryGetValue(atom.Offset,out var data))await target.WriteAsync(data,stop);else{video.Position=atom.Offset;await Copy(video,target,atom.Size,stop);}if(atom==atoms[0])await Insert();}
    }
    public static async Task WrapApateAsync(string payload,string target,string? cover,CancellationToken cancellation)
    {
        byte[] simple={0,0,0,32,102,116,121,112,105,115,111,109,0,0,2,0,105,115,111,109,105,115,111,50,97,118,99,49,109,112,52,49};
        int mask=simple.Length;
        await using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024,true);
        if(!string.IsNullOrWhiteSpace(cover)){
            await using var video=File.OpenRead(cover);if(video.Length<8||video.Length>int.MaxValue/7)throw new IOException("MP4 封面文件大小无效。");
            byte[] header=new byte[8];await video.ReadExactlyAsync(header,cancellation);if(!header.AsSpan(4).SequenceEqual("ftyp"u8))throw new IOException("请选择有效的 MP4 封面。");
            mask=(int)video.Length;video.Position=0;await video.CopyToAsync(output,1024*1024,cancellation);
        }else await output.WriteAsync(simple,cancellation);
        await using var source=File.OpenRead(payload);long saved=Math.Min(mask,source.Length);
        source.Position=saved;await source.CopyToAsync(output,1024*1024,cancellation);
        byte[] buffer=new byte[1024*1024];long remaining=saved;
        while(remaining>0){cancellation.ThrowIfCancellationRequested();int size=(int)Math.Min(buffer.Length,remaining);source.Position=remaining-size;await source.ReadExactlyAsync(buffer.AsMemory(0,size),cancellation);buffer.AsSpan(0,size).Reverse();await output.WriteAsync(buffer.AsMemory(0,size),cancellation);remaining-=size;}
        byte[] trailer=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(trailer,mask);await output.WriteAsync(trailer,cancellation);
    }
#if !APPLE_ARCHIVES
    public static async Task MkvAsync(string payload,string output,string cover,string tools,CancellationToken stop)
    {
        if (!File.Exists(Path.Combine(tools,"mkv","mkvmerge.exe")))
        {
            await Core.Matroska.AttachAsync(payload, output, cover, stop);
            return;
        }
        string name=Path.GetFileName(payload);var result=await ProcessRunner.RunAsync(Path.Combine(tools,"mkv","mkvmerge.exe"),new[]{"-o",output,"--attachment-name",name,"--attachment-mime-type","application/octet-stream","--attach-file",payload,cover},Path.GetDirectoryName(output)!,stop);
        if(result.Code>1||!File.Exists(output))throw new IOException("MKV 附件封装失败："+result.Error);
    }
#endif
}
