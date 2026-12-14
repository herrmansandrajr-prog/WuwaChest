using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WuwaChest
{
    internal sealed class RewardCatalog
    {
        const string Server="https://mc-wuwatappo.kurogames-global.com/";
        static readonly Encoding Bytes=Encoding.GetEncoding(28591);
        // 只接受本地物品目录的三类 PNG 相对路径。路径只用于匹配缓存键，永不作为文件路径或网络请求。
        static readonly Regex Item=new Regex(
            @"I(.{1,3}?)o(?:""\x0fheight_light_idI(.{1,3}?))?""\x0cgame_role_idI(.{1,3}?)""\x03url"".((?:accessory|character|emote)(?:_atlas)?/[a-z0-9-]{1,90}\.png)",
            RegexOptions.CultureInvariant | RegexOptions.Singleline,TimeSpan.FromSeconds(1));
        sealed class Asset
        {
            internal int Role;
            internal string Original,Preview;
        }
        readonly Dictionary<int,Asset> assets=new Dictionary<int,Asset>();
        internal int Count { get {return assets.Count;} }

        static int Integer(Group g)
        {
            int pos=0;
            int n=PetFiles.Number(Bytes.GetBytes(g.Value),ref pos);
            if(pos!=g.Length || (n&1)!=0)throw new InvalidDataException();
            return n>>1;
        }
        internal static RewardCatalog Parse(byte[] raw)
        {
            if(raw.Length>3 && raw[0]==255 && raw[2]==2)raw=PetFiles.Unpack(raw,3);
            string data=Bytes.GetString(raw);
            if(data.IndexOf("appearance_asset_catalog_v1",StringComparison.Ordinal)<0)return null;
            var result=new RewardCatalog();
            foreach(Match m in Item.Matches(data))
            {
                bool preview=m.Groups[2].Success;
                int id=Integer(m.Groups[preview?2:1]);
                string path=m.Groups[4].Value;
                if(id<1 || preview!=path.Contains("_atlas/"))continue;
                Asset a;
                if(!result.assets.TryGetValue(id,out a))result.assets.Add(id,a=new Asset());
                if(preview)a.Preview=path;
                else {a.Original=path;a.Role=Integer(m.Groups[3]);}
            }
            return result.Count==0?null:result;
        }
        internal static RewardCatalog Load()
        {
            try
            {
                string root=Path.Combine(PetFiles.Profile,@"IndexedDB\http_tauri.localhost_0.indexeddb.blob");
                var files=new DirectoryInfo(root).GetFiles("*",SearchOption.AllDirectories);
                Array.Sort(files,(a,b)=>b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                foreach(var f in files)
                {
                    if(f.Length<1000 || f.Length>8388608)continue;
                    try
                    {
                        var catalog=Parse(PetFiles.Read(f.FullName));
                        if(catalog!=null)return catalog;
                    }
                    catch(Exception) { }
                }
            }
            catch(Exception) { }
            return new RewardCatalog();
        }
        // 物品与图鉴按 height_light_id 配对。版本没有本地中文标题时，保留精确的物品编号。
        static readonly Dictionary<int,string> Roles=new Dictionary<int,string> {
            {1102,"散华"},{1103,"白芷"},{1104,"凌阳"},{1105,"折枝"},{1106,"釉瑚"},{1107,"珂莱塔"},
            {1202,"炽霞"},{1203,"安可"},{1204,"莫特斐"},{1205,"长离"},{1206,"布兰特"},{1207,"露帕"},{1208,"嘉贝莉娜"},
            {1301,"卡卡罗"},{1302,"吟霖"},{1303,"渊武"},{1304,"今汐"},{1305,"相里要"},{1306,"奥古斯塔"},
            {1402,"秧秧"},{1403,"秋水"},{1404,"忌炎"},{1405,"鉴心"},{1407,"夏空"},{1409,"卡提希娅"},{1411,"仇远"},
            {1501,"漂泊者（男）"},{1502,"漂泊者（女）"},{1503,"维里奈"},{1504,"灯灯"},{1505,"守岸人"},{1506,"菲比"},{1507,"赞妮"},
            {1601,"桃祈"},{1602,"丹瑾"},{1603,"椿"},{1606,"洛可可"},{1607,"坎特蕾拉"},{1608,"弗洛洛"},
            {1108,"绯雪"},{1109,"洛瑟菈"},{1110,"穗穗"},{1209,"莫宁"},{1210,"爱弥斯"},{1211,"达妮娅"},{1212,"景燃"},
            {1307,"卜灵"},{1311,"心"},{1312,"锁暝"},{1410,"尤诺"},{1412,"西格莉卡"},{1413,"清宵"},
            {1508,"千咲"},{1509,"琳奈"},{1510,"陆·赫斯"},{1512,"莉莉"},{1610,"秧秧·玄翎"}
        };
        internal string Name(int id)
        {
            Asset a;
            if(!assets.TryGetValue(RewardQuality.OriginalId(id),out a))return "物品  #"+id;
            string path=a.Original??a.Preview;
            string kind=path.StartsWith("emote")?"表情":path.StartsWith("character")?"角色外观":"配饰";
            string role;
            return (Roles.TryGetValue(a.Role,out role)?role+" · ":"")+kind+"  #"+id;
        }
        static byte[] StreamBytes(string dir,uint address,int size)
        {
            if((address&0x80000000)==0 || size<33 || size>4194304)return null;
            int type=(int)(address>>28)&7,bank=(int)(address>>16)&255;
            if(type==0)return PetFiles.Read(Path.Combine(dir,"f_"+(address&0x0fffffff).ToString("x6")),4194304,0,size);
            if(bank<1 || bank>3 || type!=bank+1)return null;
            int unit=256<<((type-2)*2);
            if(size>unit*(((address>>24)&3)+1))return null;
            return PetFiles.Read(Path.Combine(dir,"data_"+bank),4194304,8192L+(address&65535)*unit,size);
        }
        internal static Bitmap Png(byte[] b)
        {
            if(b==null || b.Length<33 || BitConverter.ToUInt64(b,0)!=0x0a1a0a0d474e5089UL)return null;
            for(int p=16;p<=20;p+=4)
                if(b[p]!=0 || b[p+1]!=0 || b[p+2]>=16 || (b[p+2]==0 && b[p+3]==0))return null;
            using(var ms=new MemoryStream(b,false))
            using(var source=Image.FromStream(ms,false,true))
                return new Bitmap(source);
        }
        static Bitmap Find(string dir,byte[] index,string path)
        {
            if(path==null)return null;
            string full=Server+path;
            for(int pos=8192;pos+256<=index.Length;pos+=256)
            {
                int len=BitConverter.ToInt32(index,pos+32);
                if(len<full.Length || len>910 || len>index.Length-pos-96 ||
                   BitConverter.ToInt32(index,pos+20)!=0 || BitConverter.ToInt32(index,pos+36)!=0)continue;
                string key=Encoding.ASCII.GetString(index,pos+96,len);
                int start=key.IndexOf(full,StringComparison.Ordinal);
                if(start<0 || (start+full.Length<len && key[start+full.Length]!='?'))continue;
                try
                {
                    var icon=Png(StreamBytes(dir,BitConverter.ToUInt32(index,pos+60),BitConverter.ToInt32(index,pos+44)));
                    if(icon!=null)return icon;
                }
                catch(Exception) { }
            }
            return null;
        }
        internal Bitmap Picture(int id)
        {
            Asset a;
            if(!assets.TryGetValue(RewardQuality.OriginalId(id),out a))return null;
            try
            {
                string dir=Path.Combine(PetFiles.Profile,@"Cache\Cache_Data");
                byte[] index=PetFiles.Read(Path.Combine(dir,"data_1"),33554432);
                return Find(dir,index,a.Preview)??Find(dir,index,a.Original);
            }
            catch(Exception) {return null;}
        }
    }
}
