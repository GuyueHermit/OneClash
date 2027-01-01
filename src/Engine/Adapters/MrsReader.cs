using System.Buffers.Binary;
using ZstdSharp;
using static OneClash.Engine.EnginePlan;

namespace OneClash.Engine;

// Limit the outer frame and check the advertised family. Only the selected
// Mihomo parses and evaluates rule membership, always from the original bytes.
internal static class MrsReader
{
    internal const int MaxBytes=32<<20,MaxEntries=500_000;
    internal static int Validate(byte[] data,string behavior,CancellationToken ct,int max)
    {
        if(data.Length is <12 or >SubscriptionSource.Limit||max is <22 or >MaxBytes||
           !data.AsSpan(0,4).SequenceEqual(new byte[]{0x28,0xb5,0x2f,0xfd}))
            throw Unsupported("MRS 规则文件大小或格式不正确");
        try
        {
            using var input=new MemoryStream(data,false);
            using var stream=new DecompressionStream(input);
            stream.SetParameter(ZstdSharp.Unsafe.ZSTD_dParameter.ZSTD_d_windowLogMax,25);
            Span<byte> header=stackalloc byte[22];
            stream.ReadExactly(header);
            if(!header[..4].SequenceEqual("MRS\u0001"u8)||
               header[4]!=(behavior=="domain"?0:behavior=="ipcidr"?1:-1)||
               BinaryPrimitives.ReadInt64BigEndian(header[5..]) is <1 or >MaxEntries||
               BinaryPrimitives.ReadInt64BigEndian(header[13..])!=0||header[21]!=1)
                throw Unsupported("MRS 规则类型、版本或数量不符");
            var scratch=new byte[16384];
            int size=header.Length;
            for(int n;(n=stream.Read(scratch))>0;)
            {
                ct.ThrowIfCancellationRequested();
                if((size+=n)>max)throw Unsupported("MRS 规则解压合计超过限制");
            }
            if(size<=header.Length)throw Unsupported("MRS 规则为空");
            return size;
        }
        catch(Exception e)when(e is ZstdException or IOException or InvalidDataException or OverflowException)
        {throw Unsupported("MRS 规则数据损坏或截断");}
    }
}
