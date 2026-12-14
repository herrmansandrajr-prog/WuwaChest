using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace WuwaChest
{
    internal static partial class TappoWindow
    {
        // 只观察本人桌宠窗口可见性的变化。不注册热键，不监听用户按了什么。
        internal static bool? PetVisible(bool? previous=null)
        {
            try
            {
                var ids=PetIds();
                if(ids.Count==0)return null;
                bool? panes=null,render=null;
                EnumWindows(delegate(IntPtr h,IntPtr unused) {
                    if(!ids.Contains(Pid(h)))return true;
                    RECT bounds;
                    if(!GetWindowRect(h,out bounds) || bounds.R-bounds.L<26 || bounds.B-bounds.T<21)return true;
                    bool visible=IsWindowVisible(h) && !IsIconic(h);
                    if(IsPane(h))panes=(panes??false)||visible;
                    else
                    {
                        var name=new StringBuilder(180);
                        GetWindowText(h,name,name.Capacity);
                        if(name.ToString().Replace(" ","").Equals("WuwaTappo",StringComparison.OrdinalIgnoreCase))
                            render=(render??false)||visible;
                    }
                    return true;
                },IntPtr.Zero);
                // 全屏时客户端可能只撤下输入区。画面窗仍在时不能把它当成新的 F9 隐藏。
                if(render==true && panes==false && OtherFullScreen())return previous;
                return panes??render;
            }
            catch(Exception){return null;}
        }
    }

    internal sealed class LocalSample
    {
        internal long? Presses;
        internal BagHistory Bag;
        internal static LocalSample Read()
        {
            var sample=new LocalSample {Presses=PetFiles.Presses()};
            try {sample.Bag=BagHistory.Read();}
            catch(Exception) { } // WebView 正在写入、整理或缓存格式变化。保留上次状态，下次重读。
            return sample;
        }
    }

    internal sealed class Reward
    {
        internal int Id;
        internal DateTime Time;
        internal long Sequence;
        internal Quality Grade;
        internal bool Edited;
    }

    internal sealed class HiddenSession
    {
        internal DateTime Start,End;
        internal bool Native,Active,Partial,Gap,KeyOK,BagOK,Reset;
        internal long? Increase;
        internal readonly List<Reward> Rewards=new List<Reward>();
        long? lastKey;
        bool hasBag,first=true;
        long lastSeq=-1,baselineSeq=-1;
        int[] previous=new int[0];
        RewardProbe pending;

        // 取色和背包轮询在不同时间完成。等同一段写入全部处理后，只有唯一的新增项能配色。
        internal void Observe(RewardProbe probe)
        {
            if(!Active || Native || !hasBag || probe==null || probe.Grade==Quality.Unknown ||
                probe.Before<baselineSeq || probe.After<=probe.Before)return;
            pending=probe;
            MatchReward();
        }
        void MatchReward()
        {
            if(pending==null || lastSeq<pending.After)return;
            var probe=pending;pending=null;
            Reward match=null;
            for(int i=Rewards.Count-1;i>=0;i--)
            {
                Reward item=Rewards[i];
                if(item.Sequence<=probe.Before)break;
                if(item.Sequence>probe.After)continue;
                if(match!=null)return;
                match=item;
            }
            if(match!=null && !match.Edited)match.Grade=probe.Grade;
        }

        internal static HiddenSession Begin(bool native,LocalSample sample)
        {
            var s=new HiddenSession{Start=DateTime.Now,Active=true,Native=native};
            s.Update(sample);
            return s;
        }
        internal void Finish(LocalSample sample)
        {
            if(!Active)return;
            Update(sample);
            End=DateTime.Now;
            Active=false;
        }
        internal void Update(LocalSample sample)
        {
            if(!Active)return;
            KeyOK=sample.Presses.HasValue;
            if(KeyOK)
            {
                long current=sample.Presses.Value;
                if(lastKey.HasValue)
                {
                    long step=current-lastKey.Value;
                    if(step>=0 && step<=long.MaxValue-Increase.Value)Increase+=step;
                    else if(current==0)Reset=true;
                    else Partial=true; // 非零回退时重设起点，不把整个新值当作增长。
                }
                else {Increase=0;Partial=!first;}
                lastKey=current;
            }
            BagOK=sample.Bag!=null;
            if(BagOK)
            {
                // 首次可读的最终快照只用作基线。之后逐个处理写入，中间曾新增又已读的也能保留。
                long newest=sample.Bag.Latest;
                if(!hasBag || newest<lastSeq)
                {
                    Gap=!first;pending=null;
                    previous=newest<0?new int[0]:sample.Bag[newest];
                    baselineSeq=lastSeq=newest;
                    hasBag=true;
                }
                else
                {
                    foreach(var pair in sample.Bag)
                    {
                        if(pair.Key<=lastSeq)continue;
                        var old=new Dictionary<int,int>();
                        foreach(int id in previous)
                        {
                            int n;
                            old.TryGetValue(id,out n);old[id]=n+1;
                        }
                        foreach(int id in pair.Value)
                        {
                            int n;
                            if(old.TryGetValue(id,out n) && n>0)old[id]=n-1;
                            else Rewards.Add(new Reward{Id=id,Time=DateTime.Now,Sequence=pair.Key});
                        }
                        lastSeq=pair.Key;
                        previous=pair.Value;
                    }
                }
            }
            MatchReward();
            first=false;
        }

        // 仅留最近一次已结束的汇总，跨重启可查看。文件不含原始计数、按键内容、图像或已有背包。
        internal static string LastFile
        {
            get {return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WuwaChest","last-session.bin");}
        }
        const int Legacy=0x31534357,Version=0x32534357;
        internal bool Save(string file)
        {
            string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                if(Active || Rewards.Count>50000)return false;
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                using(var w=new BinaryWriter(new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
                {
                    w.Write(Version);w.Write(Start.Ticks);w.Write(End.Ticks);w.Write(Native);
                    w.Write(Increase??-1);w.Write(Partial);w.Write(Reset);w.Write(Gap);w.Write(KeyOK);w.Write(BagOK);
                    w.Write(Rewards.Count);
                    foreach(var reward in Rewards){w.Write(reward.Id);w.Write(reward.Time.Ticks);w.Write((byte)reward.Grade);}
                }
                if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
                return true;
            }
            catch(Exception){return false;}
            finally {try{if(File.Exists(tmp))File.Delete(tmp);}catch(Exception){}}
        }
        internal static HiddenSession Load(string file)
        {
            try
            {
                using(var reader=new BinaryReader(PetFiles.Open(file)))
                {
                    int version=reader.ReadInt32();
                    if(version!=Legacy && version!=Version)return null;
                    var s=new HiddenSession();
                    s.Start=new DateTime(reader.ReadInt64());s.End=new DateTime(reader.ReadInt64());s.Native=reader.ReadBoolean();
                    long total=reader.ReadInt64();
                    if(total>=0)s.Increase=total;
                    s.Partial=reader.ReadBoolean();s.Reset=reader.ReadBoolean();s.Gap=reader.ReadBoolean();s.KeyOK=reader.ReadBoolean();s.BagOK=reader.ReadBoolean();
                    int n=reader.ReadInt32();
                    if(n<0 || n>50000 || reader.BaseStream.Length-reader.BaseStream.Position!=(version==Legacy?12L:13L)*n)return null;
                    for(int i=0;i<n;i++)
                    {
                        int id=reader.ReadInt32();
                        if(id<=0)return null;
                        var reward=new Reward{Id=id,Time=new DateTime(reader.ReadInt64())};
                        if(version==Version)
                        {
                            byte grade=reader.ReadByte();
                            if(grade>(byte)Quality.Epic)return null;
                            reward.Grade=(Quality)grade;
                        }
                        s.Rewards.Add(reward);
                    }
                    return s;
                }
            }
            catch(Exception){return null;}
        }
    }
}
