using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace WhiteCastle
{
    [Serializable] public sealed class Frame { public string label; public State state; }
    [Serializable] public sealed class Match
    {
        public int version=1;
        public string id=Guid.NewGuid().ToString("N");
        public string createdUtc=DateTime.UtcNow.ToString("o");
        public bool complete;
        public List<Frame> frames=new List<Frame>();
    }
    public static class History
    {
        public static string OverrideDirectory;
        public static string DirectoryPath { get { return OverrideDirectory??Path.Combine(Application.persistentDataPath,"WhiteCastleMatches"); } }
        public static string Error { get; private set; }
        public static void Append(Match match,State state,string label)
        { match.frames.Add(new Frame {state=state.Copy(),label=label});match.complete=state.phase==Phase.Finished; }
        public static bool Save(Match match,bool autosave=true)
        {
            try
            {
                Check(match);Directory.CreateDirectory(DirectoryPath);
                var path=Path.Combine(DirectoryPath,autosave?"autosave.json":match.id+".json");
                var temp=path+".tmp";byte[] bytes=Encoding.UTF8.GetBytes(JsonUtility.ToJson(match));
                using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
                { stream.Write(bytes,0,bytes.Length);stream.Flush(true); }
                // Mono on Windows can fail to replace an existing backup during rapid saves.
                // Rename fully flushed files and retain/restore the previous valid snapshot.
                var backup=path+".bak";
                if(File.Exists(path))
                {
                    if(File.Exists(backup)) File.Delete(backup);
                    File.Move(path,backup);
                }
                try {File.Move(temp,path);}
                catch {if(!File.Exists(path) && File.Exists(backup)) File.Move(backup,path);throw;}
                Error=null;return true;
            }
            catch(Exception e) { Error="保存失败："+e.Message;Debug.LogWarning(Error);return false; }
        }
        public static Match Load(string path)
        {
            foreach(var candidate in new[]{path,path+".bak"})
            {
                try
                {
                    if(!File.Exists(candidate)) continue;
                    if(new FileInfo(candidate).Length>64*1024*1024) throw new InvalidDataException("存档过大");
                    var match=JsonUtility.FromJson<Match>(File.ReadAllText(candidate,Encoding.UTF8));
                    Check(match);
                    RestoreLegacyState(match);
                    Error=null;return match;
                }
                catch(Exception e) { Error="无法读取存档："+e.Message;Debug.LogWarning(Error); }
            }
            return null;
        }
        public static Match Autosave() { return Load(Path.Combine(DirectoryPath,"autosave.json")); }
        static void RestoreLegacyState(Match match)
        {
            State previous = null;
            int previousDomainMask = 0;
            int placedDomainBit = 0;
            foreach (var frame in match.frames)
            {
                var state = frame.state;
                if (previous == null || !UndoPolicy.SameTurn(previous, state))
                    placedDomainBit = 0;
                else if (state.version < 4 && state.phase == Phase.Playing && !previous.placed && state.placed)
                {
                    // Some older rules recorded the physical die, others only recorded icon rewards.
                    var placement = state.spaces.FirstOrDefault(space =>
                        space.owner == state.active && space.dice.Count > previous.spaces[space.id].dice.Count);
                    if (placement != null)
                        placedDomainBit = (1 << placement.dice.Last().color) & state.domainMask & ~previousDomainMask;
                }
                previousDomainMask = state.domainMask;
                state.RestoreLegacyDomainBonus(placedDomainBit);
                if (state.version < 3 && previous != null && state.round == previous.round)
                {
                    state.rightBridgeMask = previous.rightBridgeMask;
                    for (int color = 0; color < 3; color++)
                        state.UpdateBridgeSide(previous.bridge, color);
                }
                previous = state;
            }
        }
        public static List<Match> All()
        {
            if(!Directory.Exists(DirectoryPath)) return new List<Match>();
            return Directory.GetFiles(DirectoryPath,"*.json")
                .Concat(Directory.GetFiles(DirectoryPath,"*.json.bak").Select(x=>x.Substring(0,x.Length-4)))
                .Distinct(StringComparer.OrdinalIgnoreCase).Where(x=>Path.GetFileName(x)!="autosave.json")
                .Select(Load).Where(x=>x!=null && x.complete).OrderByDescending(x=>x.createdUtc).ToList();
        }
        public static void Check(Match match)
        {
            Guid id;
            if(match==null || match.version!=1 || !Guid.TryParseExact(match.id,"N",out id) || match.frames==null || match.frames.Count==0 || match.frames.Count>10000)
                throw new InvalidDataException("存档结构无效");
            DateTimeOffset created;
            if(!DateTimeOffset.TryParse(match.createdUtc,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out created))
                throw new InvalidDataException("存档时间无效");
            int count=match.frames[0].state.players.Length;
            foreach(var frame in match.frames) { Rules.Validate(frame.state);if(frame.state.players.Length!=count) throw new InvalidDataException("存档人数不一致"); }
            if(match.complete!=(match.frames[match.frames.Count-1].state.phase==Phase.Finished)) throw new InvalidDataException("存档结束标记不一致");
        }
    }
}
