using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace SwearTracker.Core
{
    public sealed class RulesConfig
    {
        public int schemaVersion { get; set; }
        public Dictionary<string, int> levelPoints { get; set; }
        public List<string> whitelist { get; set; }
        public List<LexiconEntry> lexicon { get; set; }
        public List<PinyinRule> pinyinRules { get; set; }
        public List<AchievementDef> achievements { get; set; }

        public RulesConfig()
        {
            schemaVersion = 1;
            levelPoints = new Dictionary<string, int>();
            whitelist = new List<string>();
            lexicon = new List<LexiconEntry>();
            pinyinRules = new List<PinyinRule>();
            achievements = new List<AchievementDef>();
        }

        public int GetPointsForLevel(int level)
        {
            int pts;
            if (levelPoints != null && levelPoints.TryGetValue(level.ToString(), out pts))
            {
                return pts;
            }
            if (level == 3) return 5;
            if (level == 2) return 3;
            return 1;
        }
    }

    public sealed class LexiconEntry
    {
        public string word { get; set; }
        public string canonicalWord { get; set; }
        public int level { get; set; }
        public string lang { get; set; }
        public bool anatomy { get; set; }
        public bool singleCharContext { get; set; }
        public string contextMode { get; set; }
        public bool everydayAmbiguous { get; set; }
        public bool grandSlam { get; set; }

        public string EffectiveCanonicalWord()
        {
            return string.IsNullOrEmpty(canonicalWord) ? word : canonicalWord;
        }
    }

    public sealed class PinyinRule
    {
        public List<string> syllables { get; set; }
        public string targetWord { get; set; }
        public List<string> excludeNextSyllables { get; set; }

        public PinyinRule()
        {
            syllables = new List<string>();
            excludeNextSyllables = new List<string>();
        }
    }

    public sealed class AchievementDef
    {
        public string id { get; set; }
        public string category { get; set; }
        public string icon { get; set; }
        public string name { get; set; }
        public string desc { get; set; }
        public int target { get; set; }
        public string sarcasticQuote { get; set; }
        public string gentleQuote { get; set; }
    }

    public sealed class TrackerSettings
    {
        public bool includeNiubi { get; set; }
        public bool includeEverydayEnglishWords { get; set; }
        public bool soundEnabled { get; set; }
        public string quoteStyle { get; set; }
        public Dictionary<string, string> customQuotes { get; set; }
        public bool enablePinyinFallback { get; set; }
        public bool privacyModeWordsOnly { get; set; }
        public bool monitoringEnabled { get; set; }
        public bool monitorAllApps { get; set; }
        public bool desktopToastEnabled { get; set; }
        public bool launchAtStartup { get; set; }
        public List<string> allowedApps { get; set; }
        public string hotkeyToggleMonitor { get; set; }
        public string hotkeyOpenDashboard { get; set; }
        public string hotkeyTestToast { get; set; }

        public TrackerSettings()
        {
            includeNiubi = true;
            includeEverydayEnglishWords = false;
            soundEnabled = true;
            quoteStyle = "sarcastic";
            customQuotes = new Dictionary<string, string>();
            enablePinyinFallback = true;
            privacyModeWordsOnly = true;
            monitoringEnabled = true;
            monitorAllApps = true;
            desktopToastEnabled = true;
            launchAtStartup = false;
            allowedApps = CreateDefaultAllowedApps();
            hotkeyToggleMonitor = "Ctrl+Alt+P";
            hotkeyOpenDashboard = "Ctrl+Alt+O";
            hotkeyTestToast = string.Empty;
        }

        public static List<string> CreateDefaultAllowedApps()
        {
            return new List<string>(new string[]
            {
                "weixin", "wechat", "wechatappex", "wxwork", "dingtalk", "feishu", "lark",
                "qq", "qqnt", "tim", "slack", "teams", "ms-teams", "discord", "telegram",
                "chrome", "msedge", "msedgewebview2", "firefox", "brave", "opera",
                "antigravity", "cursor", "windsurf", "trae", "chatgpt", "claude", "doubao", "kimi", "yuanbao",
                "notepad", "notepad++", "code", "winword", "excel", "powerpnt", "outlook", "olk", "onenote",
                "wps", "obsidian", "notion", "typora", "sublime_text", "idea64", "pycharm64", "devenv"
            });
        }
    }

    public sealed class MatchHit
    {
        public string word { get; set; }
        public string canonicalWord { get; set; }
        public string matchedText { get; set; }
        public int level { get; set; }
        public string lang { get; set; }
        public bool anatomy { get; set; }
        public int points { get; set; }
        public int startIndex { get; set; }
        public int length { get; set; }
        public string source { get; set; }
    }

    public sealed class MatchResult
    {
        public List<MatchHit> hits { get; set; }
        public int totalPassion { get; set; }

        public MatchResult()
        {
            hits = new List<MatchHit>();
            totalPassion = 0;
        }
    }

    public sealed class SwearLogEntry
    {
        public string id { get; set; }
        public long timestampUtcMs { get; set; }
        public string appName { get; set; }
        public string windowKey { get; set; }
        public string source { get; set; }
        public List<MatchHit> hits { get; set; }
        public int passion { get; set; }
        public string text { get; set; }

        public SwearLogEntry()
        {
            hits = new List<MatchHit>();
        }
    }

    public sealed class AchievementRecord
    {
        public string id { get; set; }
        public string category { get; set; }
        public string name { get; set; }
        public string desc { get; set; }
        public string roast_quote { get; set; }
        public bool unlocked { get; set; }
        public string unlocked_at { get; set; }
    }

    public sealed class TrackerState
    {
        public int schemaVersion { get; set; }
        public TrackerSettings settings { get; set; }
        public List<SwearLogEntry> logs { get; set; }
        public List<AchievementRecord> achievements { get; set; }
        public List<LexiconEntry> customLexicon { get; set; }

        public TrackerState()
        {
            schemaVersion = 1;
            settings = new TrackerSettings();
            logs = new List<SwearLogEntry>();
            achievements = new List<AchievementRecord>();
            customLexicon = new List<LexiconEntry>();
        }
    }

    public static class RulesLoader
    {
        public static RulesConfig LoadFromFile(string path)
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = 10 * 1024 * 1024;
            RulesConfig cfg = serializer.Deserialize<RulesConfig>(json);
            if (cfg == null)
            {
                throw new InvalidOperationException("Failed to deserialize rules.json");
            }
            if (cfg.levelPoints == null) cfg.levelPoints = new Dictionary<string, int>();
            if (cfg.whitelist == null) cfg.whitelist = new List<string>();
            if (cfg.lexicon == null) cfg.lexicon = new List<LexiconEntry>();
            if (cfg.pinyinRules == null) cfg.pinyinRules = new List<PinyinRule>();
            if (cfg.achievements == null) cfg.achievements = new List<AchievementDef>();
            return cfg;
        }
    }
}
