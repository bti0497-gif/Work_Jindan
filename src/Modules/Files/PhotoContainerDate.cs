using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Jindan.Modules.Files;

// Metadata-only paths for HEIC and PNG. Never decode pixels, follow external data references,
// or examine compressed image bytes for strings that happen to resemble dates.
internal static class PhotoContainerDate
{
    const int MaxMetadata=4*1024*1024;
    sealed class Cursor(Stream stream,long end){
        public long Number(int size){
            if(size>8 || size<0 || stream.Position>end-size)throw new InvalidDataException();
            long value=0;for(int i=0;i<size;i++)value=checked(value*256+stream.ReadByte());
            return value;
        }
        public string FourCC(){
            Span<byte> bytes=stackalloc byte[4];if(stream.Position>end-bytes.Length)throw new InvalidDataException();
            stream.ReadExactly(bytes);return Encoding.ASCII.GetString(bytes);
        }
    }
    readonly record struct Box(string Type,long Start,long End);
    static IEnumerable<Box> Boxes(Stream file,long start,long end){
        var cursor=new Cursor(file,end);
        for(int count=0;start<end && count<8192;count++){
            file.Position=start;long size=cursor.Number(4);var type=cursor.FourCC();
            if(size==1)size=cursor.Number(8);
            long next=size==0?end:checked(start+size);
            if(next<file.Position||next>end)throw new InvalidDataException();
            yield return new(type,file.Position,next);start=next;
        }
    }
    internal static DateOnly? Read(Stream file){
        try{
            file.Position=0;Span<byte> signature=stackalloc byte[8];
            if(file.Read(signature)!=8)return null;
            if(signature.SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})){
                var reader=new Cursor(file,file.Length);
                while(file.Position+12<=file.Length){
                    long size=reader.Number(4);string type=reader.FourCC();
                    if(size>file.Length-file.Position-4 || type=="IEND")return null;
                    if(type=="eXIf")return Tiff(ReadBlock(file,size));
                    file.Position+=size+4;
                }
            }
            if(!signature[4..].SequenceEqual("ftyp"u8))return null;
            var meta=Boxes(file,0,file.Length).FirstOrDefault(b=>b.Type=="meta");
            if(meta.End==0)return null;
            var boxes=Boxes(file,meta.Start+4,meta.End).ToArray();
            var info=boxes.FirstOrDefault(b=>b.Type=="iinf");var loc=boxes.FirstOrDefault(b=>b.Type=="iloc");
            if(info.End==0||loc.End==0)return null;
            var cursor=new Cursor(file,info.End);file.Position=info.Start;
            var version=cursor.Number(1);cursor.Number(3);cursor.Number(version==0?2:4);
            var ids=new HashSet<long>();
            foreach(var item in Boxes(file,file.Position,info.End).Where(b=>b.Type=="infe")){
                file.Position=item.Start;var c=new Cursor(file,item.End);version=c.Number(1);c.Number(3);
                if(version is not (2 or 3))continue;
                long id=c.Number(version==2?2:4);long protection=c.Number(2);
                if(c.FourCC()=="Exif" && protection==0)ids.Add(id);
            }
            if(ids.Count!=1)return null; // Multiple source images require the platform's primary-image metadata.
            var data=boxes.FirstOrDefault(b=>b.Type=="idat");
            cursor=new Cursor(file,loc.End);file.Position=loc.Start;version=cursor.Number(1);cursor.Number(3);
            if(version>2)return null;
            int widths=(int)cursor.Number(1),baseAndIndex=(int)cursor.Number(1);
            long items=cursor.Number(version==2?4:2);
            for(int i=0;i<items&&i<65536;i++){
                long id=cursor.Number(version==2?4:2),method=version==0?0:cursor.Number(2)&15;
                var reference=cursor.Number(2);var baseOffset=cursor.Number(baseAndIndex>>4);long extents=cursor.Number(2);
                bool selected=ids.Contains(id) && reference==0 && (method==0||method==1&&data.End!=0);
                using var payload=new MemoryStream();
                for(int j=0;j<extents;j++){
                    if(version!=0)cursor.Number(baseAndIndex&15);
                    long offset=cursor.Number(widths>>4),size=cursor.Number(widths&15);
                    if(!selected)continue;
                    long at=checked((method==1?data.Start:0)+baseOffset+offset);
                    if(size==0||size>MaxMetadata-payload.Length||at>(method==1?data.End:file.Length)-size)return null;
                    var resume=file.Position;file.Position=at;payload.Write(ReadBlock(file,size));file.Position=resume;
                }
                if(selected){
                    byte[] raw=payload.ToArray();if(raw.Length<12)return null;
                    long offset=4L+BinaryPrimitives.ReadUInt32BigEndian(raw);
                    return offset<=raw.Length-8?Tiff(raw.AsSpan((int)offset)):null;
                }
            }
        }catch(Exception error) when(error is InvalidDataException or EndOfStreamException or OverflowException){return null;}
        finally{file.Position=0;}
        return null;
    }
    static byte[] ReadBlock(Stream stream,long size){
        if(size<0||size>MaxMetadata)throw new InvalidDataException();
        byte[] bytes=new byte[(int)size];stream.ReadExactly(bytes);return bytes;
    }
    static int Value(ReadOnlySpan<byte> b,int pos,int size,bool little){
        if(pos<0||pos>b.Length-size)throw new InvalidDataException();
        var field=b.Slice(pos,size);
        if(size==2)return little?BinaryPrimitives.ReadUInt16LittleEndian(field):BinaryPrimitives.ReadUInt16BigEndian(field);
        return checked((int)(little?BinaryPrimitives.ReadUInt32LittleEndian(field):BinaryPrimitives.ReadUInt32BigEndian(field)));
    }
    static int Entry(ReadOnlySpan<byte> b,int dir,int tag,bool little){
        int count=Value(b,dir,2,little);
        for(int i=0;i<count;i++){
            int at=checked(dir+2+i*12);
            if(Value(b,at,2,little)==tag)return at;
        }
        return -1;
    }
    static DateOnly? Tiff(ReadOnlySpan<byte> b){
        if(b.Length<8)return null;
        bool little=b[..2].SequenceEqual("II"u8);
        if(!little&&!b[..2].SequenceEqual("MM"u8)||Value(b,2,2,little)!=42)return null;
        int pointer=Entry(b,Value(b,4,4,little),0x8769,little);
        if(pointer<0)return null;
        int entry=Entry(b,Value(b,pointer+8,4,little),0x9003,little);
        if(entry<0||Value(b,entry+2,2,little)!=2||Value(b,entry+4,4,little)<19)return null;
        int text=Value(b,entry+8,4,little);
        if(text>b.Length-19)return null;
        return DateTime.TryParseExact(Encoding.ASCII.GetString(b.Slice(text,19)),"yyyy:MM:dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)?DateOnly.FromDateTime(date):null;
    }
}
