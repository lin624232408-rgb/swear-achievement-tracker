using System;
using System.Collections.Generic;

namespace SwearTracker.Core
{
    public sealed class ComputedStats
    {
        public string todayKey { get; set; }
        public int totalHits { get; set; }
        public int todayHits { get; set; }
        public int totalPassion { get; set; }
        public int enHits { get; set; }
        public int zhHits { get; set; }
        public int fuckHits { get; set; }
        public int zhAnatomyHits { get; set; }
        public int todayAnatomyHits { get; set; }
        public int todayLv3Hits { get; set; }
        public int caodanHits { get; set; }
        public Dictionary<int, int> lvCounts { get; set; }
        public Dictionary<string, int> wordCounts { get; set; }
        public Dictionary<string, int> canonicalCountsLower { get; set; }
        public Dictionary<string, int> dayTotals { get; set; }
        public Dictionary<string, int> dayLv3 { get; set; }
        public Dictionary<string, int> dayAnatomy { get; set; }
        public List<string> activeGrandSlamLv3 { get; set; }
        public int unlockedGrandSlamCount { get; set; }

        public ComputedStats()
        {
            lvCounts = new Dictionary<int, int>();
            lvCounts[1] = 0;
            lvCounts[2] = 0;
            lvCounts[3] = 0;
            wordCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            canonicalCountsLower = new Dictionary<string, int>(StringComparer.Ordinal);
            dayTotals = new Dictionary<string, int>(StringComparer.Ordinal);
            dayLv3 = new Dictionary<string, int>(StringComparer.Ordinal);
            dayAnatomy = new Dictionary<string, int>(StringComparer.Ordinal);
            activeGrandSlamLv3 = new List<string>();
        }
    }

    public static class AchievementEngine
    {
        private static readonly DateTime UnixEpochUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static long ToUnixMs(DateTime dt)
        {
            DateTime utc = dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
            return (long)(utc - UnixEpochUtc).TotalMilliseconds;
        }

        public static DateTime FromUnixMsToLocal(long unixMs)
        {
            return UnixEpochUtc.AddMilliseconds(unixMs).ToLocalTime();
        }

        public static string GetLocalDateKey(long unixMs)
        {
            return FromUnixMsToLocal(unixMs).ToString("yyyy-MM-dd");
        }

        public static TrackerState CreateInitialState(RulesConfig rules)
        {
            TrackerState state = new TrackerState();
            SyncAchievementQuotes(state, rules);
            return state;
        }

        public static string GetRoastQuote(string achievementId, RulesConfig rules, TrackerSettings settings)
        {
            if (settings != null && settings.customQuotes != null)
            {
                string custom;
                if (settings.customQuotes.TryGetValue(achievementId, out custom) && !string.IsNullOrWhiteSpace(custom))
                {
                    return custom.Trim();
                }
            }

            if (rules != null && rules.achievements != null)
            {
                for (int i = 0; i < rules.achievements.Count; i++)
                {
                    AchievementDef def = rules.achievements[i];
                    if (def.id == achievementId)
                    {
                        bool gentle = settings != null && string.Equals(settings.quoteStyle, "gentle", StringComparison.OrdinalIgnoreCase);
                        return gentle && !string.IsNullOrEmpty(def.gentleQuote) ? def.gentleQuote : def.sarcasticQuote;
                    }
                }
            }
            return string.Empty;
        }

        public static void SyncAchievementQuotes(TrackerState state, RulesConfig rules)
        {
            Dictionary<string, AchievementRecord> existing = new Dictionary<string, AchievementRecord>(StringComparer.Ordinal);
            if (state.achievements != null)
            {
                for (int i = 0; i < state.achievements.Count; i++)
                {
                    AchievementRecord r = state.achievements[i];
                    if (r != null && !string.IsNullOrEmpty(r.id))
                    {
                        existing[r.id] = r;
                    }
                }
            }

            List<AchievementRecord> synced = new List<AchievementRecord>();
            if (rules != null && rules.achievements != null)
            {
                for (int i = 0; i < rules.achievements.Count; i++)
                {
                    AchievementDef def = rules.achievements[i];
                    AchievementRecord prev;
                    bool hadPrev = existing.TryGetValue(def.id, out prev);

                    AchievementRecord rec = new AchievementRecord();
                    rec.id = def.id;
                    rec.category = def.category;
                    rec.name = def.name;
                    rec.desc = def.desc;
                    rec.roast_quote = GetRoastQuote(def.id, rules, state.settings);
                    rec.unlocked = hadPrev && prev.unlocked;
                    rec.unlocked_at = hadPrev ? prev.unlocked_at : null;
                    synced.Add(rec);
                }
            }
            state.achievements = synced;
        }

        public static List<string> GetActiveGrandSlamLv3Words(RulesConfig rules, TrackerSettings settings)
        {
            bool includeNiubi = settings == null || settings.includeNiubi;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            List<string> list = new List<string>();
            if (rules != null && rules.lexicon != null)
            {
                for (int i = 0; i < rules.lexicon.Count; i++)
                {
                    LexiconEntry e = rules.lexicon[i];
                    if (e == null || !e.grandSlam || e.level != 3) continue;
                    if (e.word == "牛逼" && !includeNiubi) continue;
                    string key = e.EffectiveCanonicalWord().ToLowerInvariant();
                    if (seen.Add(key))
                    {
                        list.Add(key);
                    }
                }
            }
            return list;
        }

        public static ComputedStats ComputeStats(TrackerState state, RulesConfig rules, long referenceUtcMs)
        {
            ComputedStats stats = new ComputedStats();
            stats.todayKey = GetLocalDateKey(referenceUtcMs);

            if (state != null && state.logs != null)
            {
                for (int i = 0; i < state.logs.Count; i++)
                {
                    SwearLogEntry log = state.logs[i];
                    if (log == null || log.hits == null) continue;
                    string dayKey = GetLocalDateKey(log.timestampUtcMs);

                    for (int h = 0; h < log.hits.Count; h++)
                    {
                        MatchHit hit = log.hits[h];
                        if (hit == null) continue;

                        stats.totalHits++;
                        stats.totalPassion += hit.points > 0 ? hit.points : rules.GetPointsForLevel(hit.level);

                        int lvVal;
                        stats.lvCounts.TryGetValue(hit.level, out lvVal);
                        stats.lvCounts[hit.level] = lvVal + 1;

                        string canonical = string.IsNullOrEmpty(hit.canonicalWord) ? hit.word : hit.canonicalWord;
                        string canonicalLower = canonical.ToLowerInvariant();

                        int wCnt;
                        stats.wordCounts.TryGetValue(hit.word, out wCnt);
                        stats.wordCounts[hit.word] = wCnt + 1;

                        int cCnt;
                        stats.canonicalCountsLower.TryGetValue(canonicalLower, out cCnt);
                        stats.canonicalCountsLower[canonicalLower] = cCnt + 1;

                        IncrementMap(stats.dayTotals, dayKey);
                        if (hit.level == 3) IncrementMap(stats.dayLv3, dayKey);
                        if (hit.anatomy) IncrementMap(stats.dayAnatomy, dayKey);

                        if (dayKey == stats.todayKey)
                        {
                            stats.todayHits++;
                            if (hit.level == 3) stats.todayLv3Hits++;
                            if (hit.anatomy) stats.todayAnatomyHits++;
                        }

                        if (string.Equals(hit.lang, "en", StringComparison.OrdinalIgnoreCase))
                        {
                            stats.enHits++;
                        }
                        else
                        {
                            stats.zhHits++;
                        }

                        if (canonicalLower.IndexOf("fuck", StringComparison.Ordinal) >= 0 ||
                            (hit.word != null && hit.word.ToLowerInvariant().IndexOf("fuck", StringComparison.Ordinal) >= 0))
                        {
                            stats.fuckHits++;
                        }

                        if (!string.Equals(hit.lang, "en", StringComparison.OrdinalIgnoreCase) && hit.anatomy)
                        {
                            stats.zhAnatomyHits++;
                        }

                        if (canonical == "操蛋" || canonical == "蛋疼")
                        {
                            stats.caodanHits++;
                        }
                    }
                }
            }

            stats.activeGrandSlamLv3 = GetActiveGrandSlamLv3Words(rules, state != null ? state.settings : null);
            int gsCount = 0;
            for (int i = 0; i < stats.activeGrandSlamLv3.Count; i++)
            {
                int cnt;
                if (stats.canonicalCountsLower.TryGetValue(stats.activeGrandSlamLv3[i], out cnt) && cnt > 0)
                {
                    gsCount++;
                }
            }
            stats.unlockedGrandSlamCount = gsCount;
            return stats;
        }

        /// <summary>
        /// Evaluates all 19 achievements after `newLog` has been added to `state.logs`.
        /// Once unlocked, achievements are NEVER revoked.
        /// </summary>
        public static List<AchievementRecord> EvaluateAchievements(
            TrackerState state,
            RulesConfig rules,
            SwearLogEntry newLog)
        {
            SyncAchievementQuotes(state, rules);

            long ts = newLog != null ? newLog.timestampUtcMs : ToUnixMs(DateTime.UtcNow);
            ComputedStats stats = ComputeStats(state, rules, ts);
            DateTime localDt = FromUnixMsToLocal(ts);
            string currentDayKey = localDt.ToString("yyyy-MM-dd");
            bool isMonday = localDt.DayOfWeek == DayOfWeek.Monday;

            // Rolling 60s window hits for combo_maniac
            long oneMinAgo = ts - 60000L;
            int hitsInLastMinute = 0;

            // Rolling 10s same-window bilingual check for bilingual_master
            long tenSecAgo = ts - 10000L;
            string curWin = newLog != null ? (newLog.windowKey ?? string.Empty) : string.Empty;
            bool hasZh10sSameWin = false;
            bool hasEn10sSameWin = false;

            // Rolling 5m anatomy bilingual check for full_combo_meal
            long fiveMinAgo = ts - 300000L;
            bool hasZhAnatomy5m = false;
            bool hasEnAnatomy5m = false;

            if (state.logs != null)
            {
                for (int i = 0; i < state.logs.Count; i++)
                {
                    SwearLogEntry log = state.logs[i];
                    if (log == null || log.hits == null) continue;
                    if (log.timestampUtcMs > ts) continue;

                    if (log.timestampUtcMs >= oneMinAgo)
                    {
                        hitsInLastMinute += log.hits.Count;
                    }

                    if (log.timestampUtcMs >= tenSecAgo && string.Equals(log.windowKey ?? string.Empty, curWin, StringComparison.Ordinal))
                    {
                        for (int h = 0; h < log.hits.Count; h++)
                        {
                            if (string.Equals(log.hits[h].lang, "en", StringComparison.OrdinalIgnoreCase)) hasEn10sSameWin = true;
                            else hasZh10sSameWin = true;
                        }
                    }

                    if (log.timestampUtcMs >= fiveMinAgo)
                    {
                        for (int h = 0; h < log.hits.Count; h++)
                        {
                            MatchHit hit = log.hits[h];
                            if (!hit.anatomy) continue;
                            if (string.Equals(hit.lang, "en", StringComparison.OrdinalIgnoreCase)) hasEnAnatomy5m = true;
                            else hasZhAnatomy5m = true;
                        }
                    }
                }
            }

            bool hasCurrentHits = newLog != null && newLog.hits != null && newLog.hits.Count > 0;
            bool hasZhCurrent = false;
            bool hasEnCurrent = false;
            if (hasCurrentHits)
            {
                for (int h = 0; h < newLog.hits.Count; h++)
                {
                    if (string.Equals(newLog.hits[h].lang, "en", StringComparison.OrdinalIgnoreCase)) hasEnCurrent = true;
                    else hasZhCurrent = true;
                }
            }

            int dayTotal;
            stats.dayTotals.TryGetValue(currentDayKey, out dayTotal);
            int dayLv3;
            stats.dayLv3.TryGetValue(currentDayKey, out dayLv3);
            int dayAnat;
            stats.dayAnatomy.TryGetValue(currentDayKey, out dayAnat);

            Dictionary<string, bool> cond = new Dictionary<string, bool>(StringComparer.Ordinal);
            cond["first_blood"] = stats.totalHits >= 1;
            cond["fragrant_mouth"] = stats.totalHits >= 10;
            cond["emotionally_stable"] = stats.totalHits >= 50;
            cond["keyboard_warrior"] = stats.totalHits >= 100;
            cond["zaun_scholar"] = stats.totalHits >= 500;
            cond["thousand_cuts"] = stats.totalHits >= 1000;
            cond["global_vision"] = stats.enHits >= 10;
            cond["bilingual_master"] = (hasZhCurrent && hasEnCurrent) || (hasZh10sSameWin && hasEn10sSameWin);
            cond["fuck_expert"] = stats.fuckHits >= 50;
            cond["combo_maniac"] = hitsInLastMinute >= 5;
            cond["nuclear_launch"] = dayLv3 >= 5;
            cond["morning_greeting"] = hasCurrentHits && localDt.Hour < 9;
            cond["late_night_grudge"] = hasCurrentHits && localDt.Hour >= 22;
            cond["monday_syndrome"] = isMonday && dayTotal >= 20;
            cond["anatomy_aesthete"] = stats.zhAnatomyHits >= 20;
            cond["straight_shooter"] = dayAnat >= 10;
            cond["full_combo_meal"] = hasZhAnatomy5m && hasEnAnatomy5m;
            cond["shitty_day"] = stats.caodanHits >= 15;
            cond["bilingual_grand_slam"] =
                stats.activeGrandSlamLv3.Count > 0 &&
                stats.unlockedGrandSlamCount >= stats.activeGrandSlamLv3.Count;

            List<AchievementRecord> newlyUnlocked = new List<AchievementRecord>();
            string isoTime = UnixEpochUtc.AddMilliseconds(ts).ToString("o");

            for (int i = 0; i < state.achievements.Count; i++)
            {
                AchievementRecord ach = state.achievements[i];
                bool met;
                if (!ach.unlocked && cond.TryGetValue(ach.id, out met) && met)
                {
                    ach.unlocked = true;
                    ach.unlocked_at = isoTime;
                    ach.roast_quote = GetRoastQuote(ach.id, rules, state.settings);

                    AchievementRecord copy = new AchievementRecord();
                    copy.id = ach.id;
                    copy.category = ach.category;
                    copy.name = ach.name;
                    copy.desc = ach.desc;
                    copy.roast_quote = ach.roast_quote;
                    copy.unlocked = true;
                    copy.unlocked_at = ach.unlocked_at;
                    newlyUnlocked.Add(copy);
                }
            }

            return newlyUnlocked;
        }

        private static void IncrementMap(Dictionary<string, int> map, string key)
        {
            int cur;
            map.TryGetValue(key, out cur);
            map[key] = cur + 1;
        }
    }
}
