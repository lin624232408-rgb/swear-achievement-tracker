using System;
using System.Collections.Generic;
using System.IO;
using SwearTracker.Core;

namespace SwearTracker.Tests
{
    internal static class CoreTests
    {
        private static int _passed;
        private static int _failed;

        private static void Assert(bool condition, string message)
        {
            if (condition)
            {
                _passed++;
            }
            else
            {
                _failed++;
                Console.WriteLine("[FAIL] " + message);
            }
        }

        private static void AssertEqual<T>(T actual, T expected, string message)
        {
            if (EqualityComparer<T>.Default.Equals(actual, expected))
            {
                _passed++;
            }
            else
            {
                _failed++;
                Console.WriteLine(string.Format("[FAIL] {0} | expected={1}, actual={2}", message, expected, actual));
            }
        }

        private static List<AchievementRecord> PushLog(
            TrackerState state,
            RulesConfig rules,
            string text,
            DateTime localTime,
            string windowKey)
        {
            MatchResult r = SwearMatcher.Match(text, rules, state.settings);
            SwearLogEntry entry = new SwearLogEntry();
            entry.id = Guid.NewGuid().ToString("N");
            entry.timestampUtcMs = AchievementEngine.ToUnixMs(localTime);
            entry.windowKey = windowKey;
            entry.source = "uia";
            entry.hits = r.hits;
            entry.passion = r.totalPassion;
            entry.text = state.settings.privacyModeWordsOnly ? null : text;
            state.logs.Insert(0, entry);
            return AchievementEngine.EvaluateAchievements(state, rules, entry);
        }

        private static bool IsUnlocked(TrackerState state, string id)
        {
            for (int i = 0; i < state.achievements.Count; i++)
            {
                if (state.achievements[i].id == id) return state.achievements[i].unlocked;
            }
            return false;
        }

        private static int Main()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string rulesPath = Path.Combine(baseDir, "rules.json");
            RulesConfig rules = RulesLoader.LoadFromFile(rulesPath);

            // 1. Rules integrity
            AssertEqual(rules.achievements.Count, 19, "rules.json must contain 19 achievements");
            AssertEqual(AchievementEngine.GetActiveGrandSlamLv3Words(rules, new TrackerSettings()).Count, 21, "Grand slam Lv.3 count must be 21");

            TrackerSettings defaultCfg = new TrackerSettings();

            // 2. Whitelist & False-Positive Traps (MUST all be 0 hits)
            string[] zeroCases = new string[]
            {
                "草图",
                "草稿",
                "靠近",
                "可靠",
                "逼近",
                "逼真",
                "我操作了一下",
                "我操心死了",
                "我去开会了",
                "我去吃饭",
                "青草地依靠强逼",
                "troubleshooting scrap peacock predict",
                "shoot balls cock dick",
                "几把椅子",
                "你妹妹"
            };
            for (int i = 0; i < zeroCases.Length; i++)
            {
                MatchResult r = SwearMatcher.Match(zeroCases[i], rules, defaultCfg);
                AssertEqual(r.hits.Count, 0, "False-positive trap should be 0 hits: " + zeroCases[i]);
            }

            // Everyday English toggle ON
            TrackerSettings everydayOn = new TrackerSettings();
            everydayOn.includeEverydayEnglishWords = true;
            AssertEqual(SwearMatcher.Match("shoot balls cock dick", rules, everydayOn).hits.Count, 4, "Everyday English toggle ON should hit 4");

            // 3. Global Longest-Match-First: 我操你妈 -> ONLY 1 hit (操你妈 Lv.3)
            {
                MatchResult r = SwearMatcher.Match("我操你妈", rules, defaultCfg);
                AssertEqual(r.hits.Count, 1, "我操你妈 must be exactly 1 hit");
                AssertEqual(r.hits[0].word, "操你妈", "我操你妈 must match 操你妈, not 我操");
                AssertEqual(r.hits[0].level, 3, "我操你妈 must be Lv.3");
                AssertEqual(r.totalPassion, 5, "我操你妈 passion must be 5");
            }
            {
                MatchResult r = SwearMatcher.Match("我操你妈逼", rules, defaultCfg);
                AssertEqual(r.hits.Count, 1, "我操你妈逼 must be exactly 1 hit");
                AssertEqual(r.hits[0].word, "操你妈逼", "我操你妈逼 must match 操你妈逼");
                AssertEqual(r.hits[0].level, 3, "我操你妈逼 must be Lv.3");
            }
            {
                MatchResult r = SwearMatcher.Match("操你妈逼", rules, defaultCfg);
                AssertEqual(r.hits.Count, 1, "操你妈逼 must be exactly 1 hit");
                AssertEqual(r.hits[0].word, "操你妈逼", "操你妈逼 exact word");
            }
            {
                MatchResult r = SwearMatcher.Match("piece of shit motherfucker bullshit dickhead cocksucker", rules, defaultCfg);
                AssertEqual(r.hits.Count, 5, "Multi-word English phrases should not sub-match");
                AssertEqual(r.hits[0].word, "piece of shit", "hit 0");
                AssertEqual(r.hits[1].word, "motherfucker", "hit 1");
                AssertEqual(r.hits[2].word, "bullshit", "hit 2");
                AssertEqual(r.hits[3].word, "dickhead", "hit 3");
                AssertEqual(r.hits[4].word, "cocksucker", "hit 4");
            }
            {
                MatchResult r = SwearMatcher.Match("what the fucking hell, it is so shitty and fucked", rules, defaultCfg);
                AssertEqual(r.hits.Count, 3, "English inflections + phrase should match 3");
                AssertEqual(r.hits[0].word, "fucking hell", "inflection test 0");
                AssertEqual(r.hits[1].word, "shitty", "inflection test 1");
                AssertEqual(r.hits[2].word, "fucked", "inflection test 2");
                AssertEqual(r.hits[2].canonicalWord, "fuck", "fucked canonical should be fuck");
            }

            // 4. Single-char & contextMode positive cases
            AssertEqual(SwearMatcher.Match("草！", rules, defaultCfg).hits.Count, 1, "草！ should hit");
            AssertEqual(SwearMatcher.Match("，靠，", rules, defaultCfg).hits.Count, 1, "，靠， should hit");
            AssertEqual(SwearMatcher.Match("我去！", rules, defaultCfg).hits.Count, 1, "我去！ should hit");
            AssertEqual(SwearMatcher.Match("我去", rules, defaultCfg).hits.Count, 1, "我去 standalone should hit");

            // 5. 牛逼 emotion switch (ON vs OFF, never falling back to 逼)
            {
                MatchResult rOn = SwearMatcher.Match("这代码真牛逼", rules, defaultCfg);
                AssertEqual(rOn.hits.Count, 1, "牛逼 ON should hit 1");
                AssertEqual(rOn.hits[0].word, "牛逼", "牛逼 ON word");

                TrackerSettings niubiOff = new TrackerSettings();
                niubiOff.includeNiubi = false;
                MatchResult rOff = SwearMatcher.Match("这代码真牛逼", rules, niubiOff);
                AssertEqual(rOff.hits.Count, 0, "牛逼 OFF must NOT fall back to 逼");
                AssertEqual(SwearMatcher.Match("这代码真牛批真牛掰", rules, niubiOff).hits.Count, 0, "牛批/牛掰 OFF must also be 0");
                AssertEqual(SwearMatcher.Match("这代码真牛批", rules, defaultCfg).hits[0].canonicalWord, "牛逼", "牛批 ON maps to 牛逼");
            }

            // 5b. Homophones & IME variants
            AssertEqual(SwearMatcher.Match("真煞笔", rules, defaultCfg).hits[0].canonicalWord, "傻逼", "Homophone 煞笔 -> 傻逼");
            AssertEqual(SwearMatcher.Match("我擦这也行", rules, defaultCfg).hits[0].canonicalWord, "卧槽", "Homophone 我擦 -> 卧槽");
            AssertEqual(SwearMatcher.Match("特么的", rules, defaultCfg).hits[0].canonicalWord, "他妈的", "Homophone 特么的 -> 他妈的");
            AssertEqual(SwearMatcher.Match("tmd cnm mmp fxxk", rules, defaultCfg).hits.Count, 4, "Abbreviation/variant hits 4");
            AssertEqual(SwearMatcher.Match("草你妈", rules, defaultCfg).hits[0].canonicalWord, "操你妈", "Homophone 草你妈 -> 操你妈");
            AssertEqual(SwearMatcher.Match("沙雕", rules, defaultCfg).hits[0].canonicalWord, "傻屌", "Homophone 沙雕 -> 傻屌");
            AssertEqual(SwearMatcher.Match("什么几把玩意", rules, defaultCfg).hits[0].canonicalWord, "鸡巴", "Homophone 几把 -> 鸡巴");
            AssertEqual(SwearMatcher.Match("脱裤子放屁", rules, defaultCfg).hits[0].word, "放屁", "放屁 hit");
            AssertEqual(SwearMatcher.Match("你妹！", rules, defaultCfg).hits[0].word, "你妹", "你妹 with punct hit");

            // 6. Syllable-segmented Pinyin fallback tests (Weixin / WXWork)
            string[] pinyinZeroCases = new string[]
            {
                "jibai",
                "jiban",
                "zhuangbiao",
                "caodang",
                "wocaozuo",
                "wocaoxin",
                "qusichuan",
                "goushiyong",
                "wokaolv",
                "nimashang",
                "wocazhuo"
            };
            for (int i = 0; i < pinyinZeroCases.Length; i++)
            {
                MatchResult r = PinyinMatcher.MatchRawBuffer(pinyinZeroCases[i], rules, defaultCfg);
                AssertEqual(r.hits.Count, 0, "Pinyin false-positive trap should be 0: " + pinyinZeroCases[i]);
            }

            AssertEqual(PinyinMatcher.MatchRawBuffer("zheshizenmehuishiwocao", rules, defaultCfg).hits[0].word, "卧槽", "Continuous Pinyin wocao");
            AssertEqual(PinyinMatcher.MatchRawBuffer("caonima", rules, defaultCfg).hits[0].word, "操你妈", "Pinyin caonima");
            AssertEqual(PinyinMatcher.MatchRawBuffer("caonimabi", rules, defaultCfg).hits[0].word, "操你妈逼", "Pinyin caonimabi");
            AssertEqual(PinyinMatcher.MatchRawBuffer("zhenshishabi", rules, defaultCfg).hits[0].word, "傻逼", "Pinyin zhenshishabi");
            AssertEqual(PinyinMatcher.MatchRawBuffer("caodan", rules, defaultCfg).hits[0].word, "操蛋", "Pinyin caodan");
            AssertEqual(PinyinMatcher.MatchRawBuffer("rilegou", rules, defaultCfg).hits[0].word, "日了狗", "Pinyin rilegou");
            AssertEqual(PinyinMatcher.MatchRawBuffer("goushi", rules, defaultCfg).hits[0].word, "狗屎", "Pinyin goushi");
            AssertEqual(PinyinMatcher.MatchRawBuffer("chedan", rules, defaultCfg).hits[0].word, "扯淡", "Pinyin chedan");
            AssertEqual(PinyinMatcher.MatchRawBuffer("zhenlipu", rules, defaultCfg).hits[0].word, "离谱", "Pinyin lipu");
            AssertEqual(PinyinMatcher.MatchRawBuffer("jiba", rules, defaultCfg).hits[0].word, "鸡巴", "Pinyin jiba");
            AssertEqual(PinyinMatcher.MatchRawBuffer("what the fuck", rules, defaultCfg).hits[0].word, "fuck", "Raw buffer English fuck");
            AssertEqual(PinyinMatcher.MatchRawBuffer("wocaoz\b", rules, defaultCfg).hits[0].word, "卧槽", "Backspace editing wocao");
            AssertEqual(PinyinMatcher.MatchRawBuffer("fucx\bk", rules, defaultCfg).hits[0].word, "fuck", "Backspace editing fuck");

            {
                TrackerSettings niubiOff = new TrackerSettings();
                niubiOff.includeNiubi = false;
                AssertEqual(PinyinMatcher.MatchRawBuffer("niubi", rules, niubiOff).hits.Count, 0, "Pinyin niubi OFF must be 0");
                AssertEqual(PinyinMatcher.MatchRawBuffer("niubi", rules, defaultCfg).hits[0].word, "牛逼", "Pinyin niubi ON");
            }

            // 7. All 19 Achievements + 10s same-window bilingual + 5m anatomy + local midnight + non-revocation
            TrackerState state = AchievementEngine.CreateInitialState(rules);
            DateTime monMorning = new DateTime(2026, 12, 28, 8, 30, 0, DateTimeKind.Local); // Monday 08:30

            // Separate zh and en hits 5 seconds apart in same window -> unlocks bilingual_master + full_combo_meal + first_blood + morning_greeting
            PushLog(state, rules, "操蛋", monMorning, "Weixin");
            Assert(IsUnlocked(state, "first_blood"), "first_blood");
            Assert(IsUnlocked(state, "morning_greeting"), "morning_greeting");
            Assert(!IsUnlocked(state, "bilingual_master"), "bilingual_master should not unlock yet");

            PushLog(state, rules, "dickhead", monMorning.AddSeconds(5), "Weixin");
            Assert(IsUnlocked(state, "bilingual_master"), "bilingual_master via 10s same-window");
            Assert(IsUnlocked(state, "full_combo_meal"), "full_combo_meal via 5m anatomy");

            // Combo maniac (5 hits within 60s)
            PushLog(state, rules, "卧槽 卧槽 卧槽", monMorning.AddSeconds(20), "Weixin");
            Assert(IsUnlocked(state, "combo_maniac"), "combo_maniac");

            // Late night grudge + nuclear launch (5 Lv.3 on same Monday)
            DateTime monNight = new DateTime(2026, 12, 28, 22, 30, 0, DateTimeKind.Local);
            PushLog(state, rules, "操你妈 操你妈 操你妈 操你妈 操你妈", monNight, "Edge");
            Assert(IsUnlocked(state, "late_night_grudge"), "late_night_grudge");
            Assert(IsUnlocked(state, "nuclear_launch"), "nuclear_launch");
            Assert(IsUnlocked(state, "fragrant_mouth"), "fragrant_mouth (10 hits)");

            // Straight shooter (10 anatomy today), monday_syndrome (20 hits Monday), shitty_day (15 操蛋/蛋疼), anatomy_aesthete (20 zh anatomy)
            for (int i = 0; i < 19; i++)
            {
                PushLog(state, rules, "操蛋", monNight.AddSeconds(i + 1), "Edge");
            }
            Assert(IsUnlocked(state, "straight_shooter"), "straight_shooter");
            Assert(IsUnlocked(state, "monday_syndrome"), "monday_syndrome");
            Assert(IsUnlocked(state, "shitty_day"), "shitty_day");
            Assert(IsUnlocked(state, "anatomy_aesthete"), "anatomy_aesthete");

            // Global vision (10 en) & fuck_expert (50 fuck-series including inflections) & emotionally_stable (50) & keyboard_warrior (100)
            for (int i = 0; i < 25; i++)
            {
                PushLog(state, rules, "fucking fucked", monNight.AddMinutes(2).AddSeconds(i), "Edge");
            }
            Assert(IsUnlocked(state, "global_vision"), "global_vision");
            Assert(IsUnlocked(state, "fuck_expert"), "fuck_expert with inflections");
            Assert(IsUnlocked(state, "emotionally_stable"), "emotionally_stable");

            // Bilingual grand slam (all 21 Lv.3 words)
            List<string> gsWords = AchievementEngine.GetActiveGrandSlamLv3Words(rules, state.settings);
            PushLog(state, rules, string.Join(" , ", gsWords.ToArray()), monNight.AddMinutes(5), "Edge");
            Assert(IsUnlocked(state, "bilingual_grand_slam"), "bilingual_grand_slam");
            Assert(IsUnlocked(state, "keyboard_warrior"), "keyboard_warrior");

            // Verify non-revocation when settings change
            state.settings.includeNiubi = false;
            AchievementEngine.EvaluateAchievements(state, rules, null);
            Assert(IsUnlocked(state, "bilingual_grand_slam"), "Unlocked achievement must NEVER be revoked");

            // Quote style switch & custom quote override
            state.settings.quoteStyle = "gentle";
            Assert(AchievementEngine.GetRoastQuote("first_blood", rules, state.settings).IndexOf("辛苦啦", StringComparison.Ordinal) >= 0, "gentle quote style");
            state.settings.customQuotes["first_blood"] = "自定义评语测试";
            AssertEqual(AchievementEngine.GetRoastQuote("first_blood", rules, state.settings), "自定义评语测试", "custom quote override");

            // High-volume milestones (500 & 1000)
            SwearLogEntry bulk = new SwearLogEntry();
            bulk.id = "bulk";
            bulk.timestampUtcMs = AchievementEngine.ToUnixMs(monNight.AddMinutes(10));
            bulk.windowKey = "Edge";
            bulk.source = "uia";
            for (int i = 0; i < 920; i++)
            {
                MatchHit h = new MatchHit();
                h.word = "卧槽";
                h.canonicalWord = "卧槽";
                h.level = 1;
                h.lang = "zh";
                h.points = 1;
                bulk.hits.Add(h);
            }
            state.logs.Insert(0, bulk);
            AchievementEngine.EvaluateAchievements(state, rules, bulk);
            Assert(IsUnlocked(state, "zaun_scholar"), "zaun_scholar (500)");
            Assert(IsUnlocked(state, "thousand_cuts"), "thousand_cuts (1000)");

            int totalUnlocked = 0;
            for (int i = 0; i < state.achievements.Count; i++)
            {
                if (state.achievements[i].unlocked) totalUnlocked++;
            }
            AssertEqual(totalUnlocked, 19, "All 19 achievements unlocked in test");

            Console.WriteLine(string.Format("STAGE 2 TESTS SUMMARY: Passed={0}, Failed={1}", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }
    }
}
