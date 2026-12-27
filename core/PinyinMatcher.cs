using System;
using System.Collections.Generic;
using System.Text;

namespace SwearTracker.Core
{
    public static class PinyinMatcher
    {
        // Standard Mandarin Pinyin syllable inventory (including common v for ü)
        private static readonly HashSet<string> ValidSyllables = BuildSyllableSet();

        private static HashSet<string> BuildSyllableSet()
        {
            string all =
                "a ai an ang ao " +
                "ba bai ban bang bao bei ben beng bi bian biao bie bin bing bo bu " +
                "ca cai can cang cao ce cen ceng cha chai chan chang chao che chen cheng chi chong chou chu chua chuai chuan chuang chui chun chuo ci cong cou cu cuan cui cun cuo " +
                "da dai dan dang dao de dei den deng di dia dian diao die ding diu dong dou du duan dui dun duo " +
                "e ei en eng er " +
                "fa fan fang fei fen feng fo fou fu " +
                "ga gai gan gang gao ge gei gen geng gong gou gu gua guai guan guang gui gun guo " +
                "ha hai han hang hao he hei hen heng hong hou hu hua huai huan huang hui hun huo " +
                "ji jia jian jiang jiao jie jin jing jiong jiu ju juan jue jun " +
                "ka kai kan kang kao ke kei ken keng kong kou ku kua kuai kuan kuang kui kun kuo " +
                "la lai lan lang lao le lei leng li lia lian liang liao lie lin ling liu lo long lou lu luan lue lun luo lv lve " +
                "ma mai man mang mao me mei men meng mi mian miao mie min ming miu mo mou mu " +
                "na nai nan nang nao ne nei nen neng ni nian niang niao nie nin ning niu nong nou nu nuan nue nun nuo nv nve " +
                "o ou " +
                "pa pai pan pang pao pei pen peng pi pian piao pie pin ping po pou pu " +
                "qi qia qian qiang qiao qie qin qing qiong qiu qu quan que qun " +
                "ran rang rao re ren reng ri rong rou ru rua ruan rui run ruo " +
                "sa sai san sang sao se sen seng sha shai shan shang shao she shei shen sheng shi shou shu shua shuai shuan shuang shui shun shuo si song sou su suan sui sun suo " +
                "ta tai tan tang tao te tei teng ti tian tiao tie ting tong tou tu tuan tui tun tuo " +
                "wa wai wan wang wei wen weng wo wu " +
                "xi xia xian xiang xiao xie xin xing xiong xiu xu xuan xue xun " +
                "ya yan yang yao ye yi yin ying yo yong you yu yuan yue yun " +
                "za zai zan zang zao ze zei zen zeng zha zhai zhan zhang zhao zhe zhei zhen zheng zhi zhong zhou zhu zhua zhuai zhuan zhuang zhui zhun zhuo zi zong zou zu zuan zui zun zuo";

            HashSet<string> set = new HashSet<string>(StringComparer.Ordinal);
            string[] parts = all.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                set.Add(parts[i]);
            }
            return set;
        }

        public static string ApplyBackspaces(string rawKeys)
        {
            if (string.IsNullOrEmpty(rawKeys)) return string.Empty;
            StringBuilder sb = new StringBuilder(rawKeys.Length);
            for (int i = 0; i < rawKeys.Length; i++)
            {
                char c = rawKeys[i];
                if (c == '\b')
                {
                    if (sb.Length > 0)
                    {
                        sb.Length = sb.Length - 1;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// Greedy longest-match Mandarin Pinyin syllable segmentation on a lowercase alphabetic run.
        /// Guarantees jibai -> ["ji","bai"], zhuangbiao -> ["zhuang","biao"], caodang -> ["cao","dang"].
        /// </summary>
        public static List<string> SegmentSyllables(string alphaLower)
        {
            List<string> syllables = new List<string>();
            if (string.IsNullOrEmpty(alphaLower)) return syllables;

            int i = 0;
            while (i < alphaLower.Length)
            {
                int maxLen = Math.Min(6, alphaLower.Length - i);
                int matchedLen = 0;
                for (int len = maxLen; len >= 1; len--)
                {
                    string sub = alphaLower.Substring(i, len);
                    if (ValidSyllables.Contains(sub))
                    {
                        matchedLen = len;
                        break;
                    }
                }

                if (matchedLen > 0)
                {
                    syllables.Add(alphaLower.Substring(i, matchedLen));
                    i += matchedLen;
                }
                else
                {
                    // Unknown single char breaks syllable continuity
                    syllables.Add(alphaLower.Substring(i, 1));
                    i += 1;
                }
            }
            return syllables;
        }

        /// <summary>
        /// Matches raw ASCII keyboard buffer for UIA-unreadable apps (e.g. Weixin / WXWork).
        /// 1. Applies backspaces.
        /// 2. Matches English lexicon entries first and marks their spans consumed.
        /// 3. If EnablePinyinFallback is true, segments remaining alphabetic runs into Mandarin syllables
        ///    and matches high-confidence multi-syllable Pinyin rules strictly at syllable boundaries.
        /// </summary>
        public static MatchResult MatchRawBuffer(string rawBuffer, RulesConfig rules, TrackerSettings settings)
        {
            MatchResult result = new MatchResult();
            if (string.IsNullOrEmpty(rawBuffer) || rules == null)
            {
                return result;
            }

            TrackerSettings cfg = settings ?? new TrackerSettings();
            string cleaned = ApplyBackspaces(rawBuffer);
            if (string.IsNullOrEmpty(cleaned))
            {
                return result;
            }

            // Step 1: Match English entries via SwearMatcher (which already respects boundaries & everyday toggle)
            MatchResult enResult = SwearMatcher.Match(cleaned, rules, cfg, null, "raw_en");
            bool[] consumed = new bool[cleaned.Length];
            for (int i = 0; i < enResult.hits.Count; i++)
            {
                MatchHit h = enResult.hits[i];
                if (string.Equals(h.lang, "en", StringComparison.OrdinalIgnoreCase))
                {
                    result.hits.Add(h);
                    for (int k = h.startIndex; k < h.startIndex + h.length && k < consumed.Length; k++)
                    {
                        consumed[k] = true;
                    }
                }
            }

            // Step 2: Syllable-segmented Pinyin fallback (if enabled)
            if (cfg.enablePinyinFallback && rules.pinyinRules != null && rules.pinyinRules.Count > 0)
            {
                Dictionary<string, LexiconEntry> lexByWord = new Dictionary<string, LexiconEntry>(StringComparer.Ordinal);
                if (rules.lexicon != null)
                {
                    for (int i = 0; i < rules.lexicon.Count; i++)
                    {
                        LexiconEntry le = rules.lexicon[i];
                        if (le != null && !string.IsNullOrEmpty(le.word) && !lexByWord.ContainsKey(le.word))
                        {
                            lexByWord[le.word] = le;
                        }
                    }
                }

                List<PinyinRule> sortedRules = new List<PinyinRule>();
                for (int i = 0; i < rules.pinyinRules.Count; i++)
                {
                    PinyinRule pr = rules.pinyinRules[i];
                    if (pr == null || pr.syllables == null || pr.syllables.Count < 2) continue;
                    if (pr.targetWord == "牛逼" && !cfg.includeNiubi) continue;
                    sortedRules.Add(pr);
                }

                // Longest syllable sequence first
                sortedRules.Sort(delegate(PinyinRule a, PinyinRule b)
                {
                    return b.syllables.Count.CompareTo(a.syllables.Count);
                });

                // Extract contiguous unconsumed ASCII letter runs
                int pos = 0;
                while (pos < cleaned.Length)
                {
                    while (pos < cleaned.Length && (consumed[pos] || !SwearMatcher.IsAsciiLetter(cleaned[pos])))
                    {
                        pos++;
                    }
                    if (pos >= cleaned.Length) break;

                    int runStart = pos;
                    while (pos < cleaned.Length && !consumed[pos] && SwearMatcher.IsAsciiLetter(cleaned[pos]))
                    {
                        pos++;
                    }
                    int runLen = pos - runStart;
                    if (runLen < 4) continue;

                    string runLower = cleaned.Substring(runStart, runLen).ToLowerInvariant();
                    List<string> syllables = SegmentSyllables(runLower);
                    if (syllables.Count < 2) continue;

                    bool[] sylConsumed = new bool[syllables.Count];

                    // Track char offsets for each syllable
                    int[] sylStartOffsets = new int[syllables.Count];
                    int offset = runStart;
                    for (int s = 0; s < syllables.Count; s++)
                    {
                        sylStartOffsets[s] = offset;
                        offset += syllables[s].Length;
                    }

                    for (int r = 0; r < sortedRules.Count; r++)
                    {
                        PinyinRule rule = sortedRules[r];
                        int need = rule.syllables.Count;
                        if (need > syllables.Count) continue;

                        for (int s = 0; s <= syllables.Count - need; s++)
                        {
                            bool free = true;
                            for (int k = 0; k < need; k++)
                            {
                                if (sylConsumed[s + k] || !string.Equals(syllables[s + k], rule.syllables[k], StringComparison.Ordinal))
                                {
                                    free = false;
                                    break;
                                }
                            }
                            if (!free) continue;

                            // Check excludeNextSyllables (e.g. wocao + zuo/xin)
                            if (rule.excludeNextSyllables != null && rule.excludeNextSyllables.Count > 0 && (s + need) < syllables.Count)
                            {
                                string nextSyl = syllables[s + need];
                                bool excluded = false;
                                for (int ex = 0; ex < rule.excludeNextSyllables.Count; ex++)
                                {
                                    if (string.Equals(nextSyl, rule.excludeNextSyllables[ex], StringComparison.Ordinal))
                                    {
                                        excluded = true;
                                        break;
                                    }
                                }
                                if (excluded) continue;
                            }

                            int matchedCharLen = 0;
                            for (int k = 0; k < need; k++)
                            {
                                sylConsumed[s + k] = true;
                                matchedCharLen += syllables[s + k].Length;
                            }

                            LexiconEntry target;
                            if (lexByWord.TryGetValue(rule.targetWord, out target))
                            {
                                MatchHit hit = new MatchHit();
                                hit.word = target.word;
                                hit.canonicalWord = target.EffectiveCanonicalWord();
                                hit.matchedText = runLower.Substring(sylStartOffsets[s] - runStart, matchedCharLen);
                                hit.level = target.level;
                                hit.lang = "zh";
                                hit.anatomy = target.anatomy;
                                hit.points = rules.GetPointsForLevel(target.level);
                                hit.startIndex = sylStartOffsets[s];
                                hit.length = matchedCharLen;
                                hit.source = "raw_pinyin";
                                result.hits.Add(hit);
                            }
                        }
                    }
                }
            }

            result.hits.Sort(delegate(MatchHit a, MatchHit b) { return a.startIndex.CompareTo(b.startIndex); });
            int total = 0;
            for (int i = 0; i < result.hits.Count; i++)
            {
                total += result.hits[i].points;
            }
            result.totalPassion = total;
            return result;
        }
    }
}
