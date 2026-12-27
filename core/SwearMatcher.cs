using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace SwearTracker.Core
{
    public static class SwearMatcher
    {
        private const string ModalOrPunctChars =
            "，。！？、；：“”‘’（）()【】[]《》<>…—-~·,.!?;:'\"/\\|@#%^&*+= \t\r\n" +
            "啊呀哎唉诶哦喔哈呵哇嗯呐嘛吧呢了";

        public static bool IsAsciiLetter(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
        }

        public static bool IsBoundaryOrModal(char c)
        {
            if (char.IsWhiteSpace(c) || char.IsPunctuation(c))
            {
                return true;
            }
            return ModalOrPunctChars.IndexOf(c) >= 0;
        }

        public static bool IsEnglishEntry(LexiconEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.word)) return false;
            if (string.Equals(entry.lang, "en", StringComparison.OrdinalIgnoreCase)) return true;
            for (int i = 0; i < entry.word.Length; i++)
            {
                char c = entry.word[i];
                if (c > 127) return false;
            }
            return true;
        }

        /// <summary>
        /// 3-Pass Matcher:
        ///   Pass 1: Whitelist phrases (+ "牛逼" when IncludeNiubi == false) consume spans first.
        ///   Pass 2: Global Longest-Match-First for multi-char & English lexicon entries (len >= 2 or en).
        ///           Guarantees "我操你妈" matches "操你妈" (Lv.3, 1 hit) instead of "我操" (Lv.2).
        ///   Pass 3: Single-char Chinese entries with strict boundary/modal context checks.
        /// </summary>
        public static MatchResult Match(string text, RulesConfig rules, TrackerSettings settings)
        {
            return Match(text, rules, settings, null, "uia");
        }

        public static MatchResult Match(
            string text,
            RulesConfig rules,
            TrackerSettings settings,
            List<LexiconEntry> extraLexicon,
            string sourceTag)
        {
            MatchResult result = new MatchResult();
            if (string.IsNullOrEmpty(text) || rules == null)
            {
                return result;
            }

            TrackerSettings cfg = settings ?? new TrackerSettings();
            bool[] consumed = new bool[text.Length];

            // Pass 1: Whitelist phrases (longest first)
            List<string> whitelist = new List<string>();
            if (rules.whitelist != null)
            {
                for (int i = 0; i < rules.whitelist.Count; i++)
                {
                    string w = rules.whitelist[i];
                    if (!string.IsNullOrEmpty(w))
                    {
                        whitelist.Add(w);
                    }
                }
            }
            if (!cfg.includeNiubi)
            {
                whitelist.Add("牛逼");
                whitelist.Add("牛批");
                whitelist.Add("牛掰");
                whitelist.Add("牛比");
            }

            whitelist.Sort(delegate(string a, string b) { return b.Length.CompareTo(a.Length); });
            for (int i = 0; i < whitelist.Count; i++)
            {
                MarkAllOccurrences(text, whitelist[i], consumed);
            }

            // Build active lexicon list
            List<LexiconEntry> active = BuildActiveLexicon(rules, extraLexicon, cfg);

            // Split into Pass 2 (multi-char / English) and Pass 3 (single-char context Chinese)
            List<LexiconEntry> pass2 = new List<LexiconEntry>();
            List<LexiconEntry> pass3 = new List<LexiconEntry>();

            for (int i = 0; i < active.Count; i++)
            {
                LexiconEntry entry = active[i];
                bool isEn = IsEnglishEntry(entry);
                if (!isEn && (entry.singleCharContext || entry.word.Length == 1))
                {
                    pass3.Add(entry);
                }
                else
                {
                    pass2.Add(entry);
                }
            }

            // Sort Pass 2 globally by word length descending, then level descending
            pass2.Sort(delegate(LexiconEntry a, LexiconEntry b)
            {
                int cmp = b.word.Length.CompareTo(a.word.Length);
                if (cmp != 0) return cmp;
                return b.level.CompareTo(a.level);
            });

            // Pass 2: Global Longest-Match-First
            for (int i = 0; i < pass2.Count; i++)
            {
                LexiconEntry entry = pass2[i];
                if (IsEnglishEntry(entry))
                {
                    MatchEnglishEntry(text, entry, rules, consumed, result.hits, sourceTag);
                }
                else
                {
                    MatchChineseMultiEntry(text, entry, rules, consumed, result.hits, sourceTag);
                }
            }

            // Pass 3: Single-char Chinese with strict context check
            pass3.Sort(delegate(LexiconEntry a, LexiconEntry b) { return b.level.CompareTo(a.level); });
            for (int i = 0; i < pass3.Count; i++)
            {
                LexiconEntry entry = pass3[i];
                if (string.IsNullOrEmpty(entry.word)) continue;
                char targetChar = entry.word[0];
                for (int pos = 0; pos < text.Length; pos++)
                {
                    if (consumed[pos]) continue;
                    if (text[pos] != targetChar) continue;

                    bool leftOk = (pos == 0) || IsBoundaryOrModal(text[pos - 1]);
                    bool rightOk = (pos + 1 == text.Length) || IsBoundaryOrModal(text[pos + 1]);
                    if (!leftOk || !rightOk) continue;

                    consumed[pos] = true;
                    result.hits.Add(CreateHit(entry, text.Substring(pos, 1), pos, 1, rules, sourceTag));
                }
            }

            // Sort hits left-to-right
            result.hits.Sort(delegate(MatchHit a, MatchHit b) { return a.startIndex.CompareTo(b.startIndex); });
            int total = 0;
            for (int i = 0; i < result.hits.Count; i++)
            {
                total += result.hits[i].points;
            }
            result.totalPassion = total;
            return result;
        }

        public static List<LexiconEntry> BuildActiveLexicon(
            RulesConfig rules,
            List<LexiconEntry> extraLexicon,
            TrackerSettings cfg)
        {
            List<LexiconEntry> combined = new List<LexiconEntry>();
            if (rules != null && rules.lexicon != null)
            {
                combined.AddRange(rules.lexicon);
            }
            if (extraLexicon != null)
            {
                combined.AddRange(extraLexicon);
            }

            List<LexiconEntry> active = new List<LexiconEntry>();
            for (int i = 0; i < combined.Count; i++)
            {
                LexiconEntry e = combined[i];
                if (e == null || string.IsNullOrEmpty(e.word)) continue;
                if ((e.word == "牛逼" || e.EffectiveCanonicalWord() == "牛逼") && !cfg.includeNiubi) continue;
                if (e.everydayAmbiguous && !cfg.includeEverydayEnglishWords) continue;
                active.Add(e);
            }
            return active;
        }

        private static void MarkAllOccurrences(string text, string phrase, bool[] consumed)
        {
            int idx = 0;
            while (idx <= text.Length - phrase.Length)
            {
                int found = text.IndexOf(phrase, idx, StringComparison.Ordinal);
                if (found < 0) break;
                for (int k = found; k < found + phrase.Length; k++)
                {
                    consumed[k] = true;
                }
                idx = found + phrase.Length;
            }
        }

        private static bool IsSpanFree(bool[] consumed, int start, int length)
        {
            for (int k = start; k < start + length; k++)
            {
                if (consumed[k]) return false;
            }
            return true;
        }

        private static void MarkSpan(bool[] consumed, int start, int length)
        {
            for (int k = start; k < start + length; k++)
            {
                consumed[k] = true;
            }
        }

        private static void MatchChineseMultiEntry(
            string text,
            LexiconEntry entry,
            RulesConfig rules,
            bool[] consumed,
            List<MatchHit> hits,
            string sourceTag)
        {
            string word = entry.word;
            int idx = 0;
            while (idx <= text.Length - word.Length)
            {
                int found = text.IndexOf(word, idx, StringComparison.Ordinal);
                if (found < 0) break;

                if (IsSpanFree(consumed, found, word.Length))
                {
                    bool contextOk = true;
                    if (string.Equals(entry.contextMode, "end_or_punct", StringComparison.OrdinalIgnoreCase))
                    {
                        int after = found + word.Length;
                        contextOk = (after == text.Length) || IsBoundaryOrModal(text[after]);
                    }

                    if (contextOk)
                    {
                        MarkSpan(consumed, found, word.Length);
                        hits.Add(CreateHit(entry, word, found, word.Length, rules, sourceTag));
                    }
                }
                idx = found + 1;
            }
        }

        private static void MatchEnglishEntry(
            string text,
            LexiconEntry entry,
            RulesConfig rules,
            bool[] consumed,
            List<MatchHit> hits,
            string sourceTag)
        {
            string[] tokens = Regex.Split(entry.word.Trim(), "\\s+");
            for (int t = 0; t < tokens.Length; t++)
            {
                tokens[t] = Regex.Escape(tokens[t]);
            }
            string pattern = string.Join("\\s+", tokens);
            Regex rx = new Regex(pattern, RegexOptions.IgnoreCase);

            MatchCollection matches = rx.Matches(text);
            for (int i = 0; i < matches.Count; i++)
            {
                Match m = matches[i];
                if (!m.Success || m.Length == 0) continue;

                int start = m.Index;
                int end = start + m.Length;
                if (start > 0 && IsAsciiLetter(text[start - 1])) continue;
                if (end < text.Length && IsAsciiLetter(text[end])) continue;
                if (!IsSpanFree(consumed, start, m.Length)) continue;

                MarkSpan(consumed, start, m.Length);
                hits.Add(CreateHit(entry, m.Value, start, m.Length, rules, sourceTag));
            }
        }

        private static MatchHit CreateHit(
            LexiconEntry entry,
            string matchedText,
            int start,
            int length,
            RulesConfig rules,
            string sourceTag)
        {
            MatchHit hit = new MatchHit();
            hit.word = entry.word;
            hit.canonicalWord = entry.EffectiveCanonicalWord();
            hit.matchedText = matchedText;
            hit.level = entry.level;
            hit.lang = string.IsNullOrEmpty(entry.lang) ? "zh" : entry.lang;
            hit.anatomy = entry.anatomy;
            hit.points = rules.GetPointsForLevel(entry.level);
            hit.startIndex = start;
            hit.length = length;
            hit.source = sourceTag;
            return hit;
        }
    }
}
