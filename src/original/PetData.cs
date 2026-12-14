using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace WuwaChest
{
    // 仅在桌宠自己的目录中共享只读打开文件。不启动数据库，也不创建锁或恢复日志。
    internal static class PetFiles
    {
        const string App="com.kuro.wuwatappo.cn";
        internal static string Profile
        {
            get
            {
                string here=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),App,"EBWebView","Default");
                if(Directory.Exists(here)) return here;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),@"AppData\Local",App,"EBWebView","Default");
            }
        }
        internal static FileStream Open(string file)
        {
            return new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        }
        internal static byte[] Read(string file,int max=8388608,long offset=0,int length=-1)
        {
            using(var stream=Open(file))
            {
                long available=stream.Length-offset;
                if(offset<0 || available<0 || (length<0 ? available>max : length>max || length>available))
                    throw new InvalidDataException();
                if(length<0)length=(int)available;
                stream.Position=offset;
                var data=new byte[length];
                for(int i=0;i<length;)
                {
                    int n=stream.Read(data,i,length-i);
                    if(n==0)throw new EndOfStreamException();
                    i+=n;
                }
                return data;
            }
        }
        internal static long? Presses(string file=null)
        {
            try
            {
                if(file==null)file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),App,"key_press_count_cn-cn-prod.dat");
                const string format="kuro-mc-keypress-store-v1";
                const string prefix="{\"t\":";
                using(var stream=Open(file))
                {
                    long value=0;
                    for(int i=0;i<26;i++)
                    {
                        int x=stream.ReadByte();
                        if(x<0)return null;
                        char ch=(char)(x^format[i%format.Length]);
                        if(i<prefix.Length) { if(ch!=prefix[i])return null;continue; }
                        if((ch==',' || ch=='}') && i>prefix.Length)return value;
                        if(ch<'0' || ch>'9')return null;
                        value=checked(value*10+(ch-'0'));
                    }
                }
            }
            catch(Exception) { }
            return null;
        }

        internal static int Number(byte[] bytes,ref int pos)
        {
            uint result=0;
            for(int shift=0;shift<32;shift+=7)
            {
                byte b=bytes[pos++];
                if(shift==28 && b>7)break;
                result|=(uint)(b&127)<<shift;
                if(b<128)return (int)result;
            }
            throw new InvalidDataException();
        }
        // 本地物品目录和 LevelDB 的数据块都可能使用 Snappy 原始块。
        internal static byte[] Unpack(byte[] src,int i)
        {
            int size=Number(src,ref i);
            if(size<1 || size>8388608)throw new InvalidDataException();
            byte[] dst=new byte[size];
            int p=0;
            while(p<size)
            {
                int h=src[i++],kind=h&3,n=h>>2,back=0;
                if(kind==0)
                {
                    if(n>=60)
                    {
                        int extra=n-59;n=0;
                        for(int k=0;k<extra;k++)n|=src[i++]<<(8*k);
                    }
                    if(n<0 || n>=size-p)throw new InvalidDataException();
                    n++;
                    Buffer.BlockCopy(src,i,dst,p,n);
                    p+=n;i+=n;continue;
                }
                if(kind==1){n=4+(n&7);back=((h&224)<<3)+src[i++];}
                else
                {
                    n++;
                    int extra=kind==2 ? 2 : 4;
                    for(int k=0;k<extra;k++)back|=src[i++]<<(8*k);
                }
                if(back<=0 || back>p || n>size-p)throw new InvalidDataException();
                for(int k=0;k<n;k++,p++)dst[p]=dst[p-back];
            }
            if(i!=src.Length)throw new InvalidDataException();
            return dst;
        }
    }

    // 只提取桌宠来源的背包新增标记，按数据库序号合并已归档的表和活动日志。
    internal sealed class BagHistory : SortedDictionary<long,int[]>
    {
        internal long Latest
        {
            get {long seq=-1;foreach(long key in Keys)seq=key;return seq;}
        }
        static readonly byte[] Target=Encoding.ASCII.GetBytes("_http://tauri.localhost\0\u0001bag_new_asset_ids");
        static bool Match(byte[] buf,int at,int n)
        {
            if(n!=Target.Length)return false;
            for(int k=0;k<n;k++)if(buf[at+k]!=Target[k])return false;
            return true;
        }
        void Accept(long seq,int kind,byte[] data,int pos,int length)
        {
            if(seq<0 || length>131072)throw new InvalidDataException();
            if(kind==0){this[seq]=new int[0];return;}
            if(kind!=1 || length<3 || data[pos]>1)throw new InvalidDataException();
            var encoding=data[pos]==1?Encoding.ASCII:Encoding.Unicode;
            string value=encoding.GetString(data,pos+1,length-1).Trim();
            if(!value.StartsWith("[") || !value.EndsWith("]"))throw new InvalidDataException();
            string body=value.Substring(1,value.Length-2).Trim();
            if(body.Length==0){this[seq]=new int[0];return;}
            string[] parts=body.Split(',');
            var items=new int[parts.Length];
            for(int i=0;i<parts.Length;i++)
                if(!int.TryParse(parts[i].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out items[i]) || items[i]<1)
                    throw new InvalidDataException();
            this[seq]=items;
        }
        static int Span(byte[] src,ref int i)
        {
            int n=PetFiles.Number(src,ref i);
            if(n>src.Length-i)throw new InvalidDataException();
            return n;
        }
        void Batch(byte[] b)
        {
            long start=BitConverter.ToInt64(b,0);
            int count=BitConverter.ToInt32(b,8);
            if(count<0 || count>b.Length/2 || start<0 || start>(long.MaxValue>>8))throw new InvalidDataException();
            int pos=12;
            for(int i=0;i<count;i++)
            {
                int kind=b[pos++];
                if(kind>1)throw new InvalidDataException();
                int n=Span(b,ref pos);
                bool wanted=Match(b,pos,n);
                pos+=n;
                int size=kind==1 ? Span(b,ref pos) : 0;
                if(wanted)Accept(start+i,kind,b,pos,size);
                pos+=size;
            }
            if(pos!=b.Length)throw new InvalidDataException();
        }
        static readonly uint[] CrcTable=MakeCrc();
        static uint[] MakeCrc()
        {
            var table=new uint[256];
            for(uint n=0;n<256;n++)
            {
                uint c=n;
                for(int j=0;j<8;j++)c=(c>>1)^((c&1)==0?0:0x82f63b78U);
                table[n]=c;
            }
            return table;
        }
        static uint Checksum(byte[] b,int pos,int size)
        {
            uint c=uint.MaxValue;
            for(int i=0;i<size;i++)c=CrcTable[(c^b[pos+i])&255]^(c>>8);
            c=~c;
            return unchecked(((c>>15)|(c<<17))+0xa282ead8u);
        }
        internal void Log(byte[] b)
        {
            using(var parts=new MemoryStream())
            {
                for(int pos=0;pos<b.Length;)
                {
                    int left=32768-pos%32768;
                    if(left<7){pos+=left;continue;}
                    if(pos+7>b.Length)throw new EndOfStreamException();
                    int size=BitConverter.ToUInt16(b,pos+4),kind=b[pos+6];
                    if(kind==0 && size==0){pos+=left;continue;}
                    if(size+7>left || size+7>b.Length-pos || kind<1 || kind>4 ||
                       BitConverter.ToUInt32(b,pos)!=Checksum(b,pos+6,size+1))throw new InvalidDataException();
                    if(kind==1 || kind==2)parts.SetLength(0);
                    else if(parts.Length==0)throw new InvalidDataException();
                    parts.Write(b,pos+7,size);
                    if(kind==1 || kind==4){Batch(parts.ToArray());parts.SetLength(0);}
                    pos+=size+7;
                }
                if(parts.Length!=0)throw new EndOfStreamException();
            }
        }
        static byte[] Block(byte[] file,ref int offset,byte[] handle)
        {
            int start=PetFiles.Number(handle,ref offset),size=PetFiles.Number(handle,ref offset);
            if(size<1 || start>file.Length-5-size)throw new InvalidDataException();
            int compression=file[start+size];
            if(compression>1 || Checksum(file,start,size+1)!=BitConverter.ToUInt32(file,start+size+1))
                throw new InvalidDataException();
            byte[] data=new byte[size];
            Buffer.BlockCopy(file,start,data,0,size);
            return compression==1?PetFiles.Unpack(data,0):data;
        }
        void Entries(byte[] file,byte[] block,bool index)
        {
            int end=checked(block.Length-4-4*BitConverter.ToInt32(block,block.Length-4));
            if(end<0 || end>block.Length-4)throw new InvalidDataException();
            // 即使别的键很长，也只保留比较目标键及其序号所需的前缀。
            var prefix=new byte[Target.Length+8];
            int prev=0;
            for(int pos=0;pos<end;)
            {
                int same=PetFiles.Number(block,ref pos),diff=PetFiles.Number(block,ref pos),len=PetFiles.Number(block,ref pos);
                if(same>prev || diff>end-pos || len>end-pos-diff)throw new InvalidDataException();
                if(same<prefix.Length)Buffer.BlockCopy(block,pos,prefix,same,Math.Min(diff,prefix.Length-same));
                pos+=diff;prev=checked(same+diff);
                if(index)
                {
                    int handle=pos;
                    byte[] payload=Block(file,ref handle,block);
                    if(handle!=pos+len)throw new InvalidDataException();
                    Entries(file,payload,false);
                }
                else if(Match(prefix,0,prev-8))
                {
                    ulong tag=BitConverter.ToUInt64(prefix,Target.Length);
                    Accept((long)(tag>>8),(int)(tag&255),block,pos,len);
                }
                pos+=len;
            }
        }
        internal void Table(byte[] file)
        {
            if(file.Length<48 || BitConverter.ToUInt64(file,file.Length-8)!=0xdb4775248b80fb57UL)
                throw new InvalidDataException();
            int pos=file.Length-48;
            PetFiles.Number(file,ref pos);PetFiles.Number(file,ref pos);
            Entries(file,Block(file,ref pos,file),true);
        }
        internal static BagHistory Read(string directory=null)
        {
            if(directory==null)directory=Path.Combine(PetFiles.Profile,@"Local Storage\leveldb");
            var history=new BagHistory();
            int n=0;long size=0;
            foreach(string path in Directory.GetFiles(directory))
            {
                string suffix=Path.GetExtension(path);
                int index;
                if((suffix!=".log" && suffix!=".ldb") || !int.TryParse(Path.GetFileNameWithoutExtension(path),out index))continue;
                if(++n>100 || (size+=new FileInfo(path).Length)>16777216)throw new InvalidDataException();
                byte[] file=PetFiles.Read(path);
                if(suffix==".log")history.Log(file);
                else history.Table(file);
            }
            if(n==0)throw new FileNotFoundException();
            return history;
        }
    }
}
