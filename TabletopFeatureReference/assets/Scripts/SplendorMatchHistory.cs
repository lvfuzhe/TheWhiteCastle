// Ported from AzulMatchHistory.cs: per-match JSON, flushed writes, backup recovery and independent ranking entries.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Splendor.History
{
    [Serializable] public sealed class SplendorHistoryPlayer
    {
        public string Name;
        public int Points;
        public int[] Tokens, Bonuses, Reserved, Purchased, Nobles;
    }

    [Serializable] public sealed class SplendorCardRow { public int[] Cards; }

    [Serializable] public sealed class SplendorHistoryState
    {
        public int CurrentPlayer, StartingPlayer, ConfirmedTurns;
        public bool GameOver, RoundEnding;
        public int LastRoundPlayer;
        public string WinnerText;
        public int[] Bank, PendingTake;
        public SplendorHistoryPlayer[] Players;
        public SplendorCardRow[] Decks, Market;
        public int[] VisibleNobles;
        public string[] EventLog;

        public void Validate()
        {
            if (Players == null || Players.Length < 2 || Players.Length > 4 || CurrentPlayer < 0 || CurrentPlayer >= Players.Length
                || StartingPlayer < 0 || StartingPlayer >= Players.Length || ConfirmedTurns < 0
                || Bank == null || Bank.Length != 6 || Bank.Any(n => n < 0 || n > 20)
                || PendingTake == null || PendingTake.Length != 5 || PendingTake.Any(n => n < 0 || n > 3)
                || VisibleNobles == null || VisibleNobles.Any(id => id < 1 || id > 12)
                || EventLog == null || Decks == null || Decks.Length != 3 || Market == null || Market.Length != 3)
                throw new FormatException("Invalid Splendor replay state.");
            foreach (var p in Players)
                if (p == null || string.IsNullOrWhiteSpace(p.Name) || p.Points < 0
                    || p.Tokens == null || p.Tokens.Length != 6 || p.Tokens.Any(n => n < 0 || n > 20)
                    || p.Bonuses == null || p.Bonuses.Length != 5 || p.Bonuses.Any(n => n < 0 || n > 90)
                    || !ValidCards(p.Reserved) || p.Reserved.Length > 3 || !ValidCards(p.Purchased)
                    || p.Nobles == null || p.Nobles.Any(id => id < 1 || id > 12))
                    throw new FormatException("Invalid replay player.");
            for (var level = 0; level < 3; level++)
                if (Decks[level] == null || !ValidCards(Decks[level].Cards) || Market[level] == null
                    || Market[level].Cards == null || Market[level].Cards.Length != 4
                    || Market[level].Cards.Any(id => id != -1 && (id < 1 || id > 90)))
                    throw new FormatException("Invalid replay deck or market.");
        }

        private static bool ValidCards(int[] ids) { return ids != null && ids.Length <= 90 && ids.All(id => id >= 1 && id <= 90); }

        public int[] GetWinners()
        {
            var score = Players.Max(p => p.Points);
            var fewest = Players.Where(p => p.Points == score).Min(p => p.Purchased.Length);
            return Enumerable.Range(0, Players.Length).Where(i => Players[i].Points == score && Players[i].Purchased.Length == fewest).ToArray();
        }
    }

    [Serializable] public sealed class SplendorReplayFrame
    {
        public string Action;
        public SplendorHistoryState State;
        public bool[] ReservedVisible;

        public void Validate()
        {
            if (State == null || string.IsNullOrWhiteSpace(Action) || ReservedVisible == null || ReservedVisible.Length != 4)
                throw new FormatException("Invalid replay frame.");
            State.Validate();
        }
    }

    [Serializable] public sealed class SplendorMatchRecord
    {
        public int Version = 1;
        public string Id, StartedUtc, SavedUtc;
        public int PlayerCount;
        public string[] Names;
        public int[] Scores, Winners, CardCounts;
        public List<SplendorReplayFrame> Frames = new List<SplendorReplayFrame>();

        public void Validate()
        {
            Guid parsed;
            DateTime started, saved;
            if (Version != 1 || !Guid.TryParseExact(Id, "N", out parsed) || !DateTime.TryParse(StartedUtc, out started)
                || !DateTime.TryParse(SavedUtc, out saved) || PlayerCount < 2 || PlayerCount > 4
                || Names == null || Names.Length != PlayerCount || Names.Any(string.IsNullOrWhiteSpace)
                || Scores == null || Scores.Length != PlayerCount || CardCounts == null || CardCounts.Length != PlayerCount
                || Winners == null || Frames == null || Frames.Count == 0)
                throw new FormatException("Invalid Splendor match record.");
            foreach (var frame in Frames)
            {
                if (frame == null) throw new FormatException("Missing replay frame.");
                frame.Validate();
                if (frame.State.Players.Length != PlayerCount) throw new FormatException("Mismatched player count.");
            }
            var final = Frames[Frames.Count - 1].State;
            if (!final.GameOver || !Winners.SequenceEqual(final.GetWinners())) throw new FormatException("Invalid match result.");
            for (var p = 0; p < PlayerCount; p++)
                if (Scores[p] != final.Players[p].Points || CardCounts[p] != final.Players[p].Purchased.Length)
                    throw new FormatException("Final results do not match the replay.");
        }
    }

    public sealed class SplendorRankingEntry
    {
        public SplendorMatchRecord Match;
        public int PlayerIndex;
        public string Name { get { return Match.Names[PlayerIndex]; } }
        public int Score { get { return Match.Scores[PlayerIndex]; } }
        public int CardCount { get { return Match.CardCounts[PlayerIndex]; } }
    }

    public sealed class SplendorHistoryStore
    {
        public string DirectoryPath { get; private set; }
        public SplendorHistoryStore(string directory) { DirectoryPath = Path.GetFullPath(directory); }

        public void Save(SplendorMatchRecord record)
        {
            record.Validate();
            Directory.CreateDirectory(DirectoryPath);
            var path = Path.Combine(DirectoryPath, record.Id + ".json");
            var pending = path + ".tmp";
            var backup = path + ".bak";
            var bytes = new UTF8Encoding(false).GetBytes(JsonUtility.ToJson(record));
            using (var stream = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            // Rename a fully flushed file; retain the previous copy on updates.
            if (File.Exists(path))
            {
                if (File.Exists(backup)) File.Delete(backup);
                File.Move(path, backup);
            }
            try { File.Move(pending, path); }
            catch
            {
                if (!File.Exists(path) && File.Exists(backup)) File.Move(backup, path);
                throw;
            }
        }

        public List<SplendorMatchRecord> Load(out int skipped)
        {
            skipped = 0;
            var records = new List<SplendorMatchRecord>();
            if (!Directory.Exists(DirectoryPath)) return records;
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in Directory.GetFiles(DirectoryPath, "*.json.bak")) paths.Add(path.Substring(0, path.Length - 4));
            foreach (var path in Directory.GetFiles(DirectoryPath, "*.json")) paths.Add(path);
            foreach (var path in paths)
            {
                SplendorMatchRecord record;
                if (TryLoad(path, out record) || TryLoad(path + ".bak", out record)) records.Add(record);
                else skipped++;
            }
            return records;
        }

        private static bool TryLoad(string path, out SplendorMatchRecord record)
        {
            record = null;
            if (!File.Exists(path)) return false;
            try
            {
                var parsed = JsonUtility.FromJson<SplendorMatchRecord>(File.ReadAllText(path, Encoding.UTF8));
                if (parsed == null) return false;
                parsed.Validate();
                var expected = parsed.Id + ".json" + (path.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ? ".bak" : "");
                if (!string.Equals(Path.GetFileName(path), expected, StringComparison.OrdinalIgnoreCase)) return false;
                record = parsed;
                return true;
            }
            catch (Exception error) when (error is IOException || error is ArgumentException || error is FormatException || error is UnauthorizedAccessException)
            { return false; }
        }

        public static List<SplendorRankingEntry> Rank(List<SplendorMatchRecord> records, int playerCount)
        {
            var entries = new List<SplendorRankingEntry>();
            foreach (var record in records)
                if (record.PlayerCount == playerCount)
                    for (var player = 0; player < record.PlayerCount; player++)
                        entries.Add(new SplendorRankingEntry { Match = record, PlayerIndex = player });
            entries.Sort((a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) :
                (a.CardCount != b.CardCount ? a.CardCount.CompareTo(b.CardCount) :
                (a.Match.SavedUtc != b.Match.SavedUtc ? string.CompareOrdinal(b.Match.SavedUtc, a.Match.SavedUtc) :
                    (a.Match.Id != b.Match.Id ? string.CompareOrdinal(a.Match.Id, b.Match.Id) : a.PlayerIndex.CompareTo(b.PlayerIndex)))));
            return entries;
        }
    }
}
