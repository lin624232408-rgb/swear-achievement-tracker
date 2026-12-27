using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using SwearTracker.Core;

namespace SwearTracker.Helper
{
    public sealed class TopWordItem
    {
        public string word { get; set; }
        public int count { get; set; }
    }

    public sealed class StatsDto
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
        public Dictionary<string, int> lvCounts { get; set; }
        public Dictionary<string, int> wordCounts { get; set; }
        public Dictionary<string, int> canonicalCountsLower { get; set; }
        public List<string> activeGrandSlamLv3 { get; set; }
        public int unlockedGrandSlamCount { get; set; }
        public int[] hourlyCounts { get; set; }
        public List<TopWordItem> topWords { get; set; }
        public int unlockedAchievements { get; set; }
        public int totalAchievements { get; set; }

        public StatsDto()
        {
            lvCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            lvCounts["1"] = 0;
            lvCounts["2"] = 0;
            lvCounts["3"] = 0;
            wordCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            canonicalCountsLower = new Dictionary<string, int>(StringComparer.Ordinal);
            activeGrandSlamLv3 = new List<string>();
            hourlyCounts = new int[24];
            topWords = new List<TopWordItem>();
        }
    }

    public sealed class RecordOutcome
    {
        public SwearLogEntry log { get; set; }
        public List<AchievementRecord> newlyUnlocked { get; set; }
        public StatsDto stats { get; set; }

        public RecordOutcome()
        {
            newlyUnlocked = new List<AchievementRecord>();
        }
    }

    public static class StartupRegistry
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "SwearAchievementTracker";

        public static bool SetEnabled(bool enabled, string exePath)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return false;
                    if (enabled)
                    {
                        if (string.IsNullOrEmpty(exePath)) return false;
                        key.SetValue(ValueName, "\"" + exePath + "\"", RegistryValueKind.String);
                    }
                    else
                    {
                        if (key.GetValue(ValueName) != null)
                        {
                            key.DeleteValue(ValueName, false);
                        }
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }
    }

    public sealed class StateStore
    {
        private const int MaxLogEntries = 20000;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private readonly object _sync = new object();
        private readonly RulesConfig _rules;
        private readonly string _dataDir;
        private readonly string _statePath;
        private readonly string _backupPath;
        private TrackerState _state;

        public string DataDir { get { return _dataDir; } }
        public RulesConfig Rules { get { return _rules; } }

        public StateStore(RulesConfig rules, string dataDir)
        {
            if (rules == null) throw new ArgumentNullException("rules");
            _rules = rules;
            if (string.IsNullOrWhiteSpace(dataDir))
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                _dataDir = Path.Combine(localAppData, "SwearAchievementTracker");
            }
            else
            {
                _dataDir = dataDir;
            }
            _statePath = Path.Combine(_dataDir, "state.json");
            _backupPath = Path.Combine(_dataDir, "state.json.bak");
            _state = LoadOrCreate();
        }

        public static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 32 * 1024 * 1024;
            return ser;
        }

        private TrackerState LoadOrCreate()
        {
            TrackerState loaded = TryLoadFile(_statePath);
            if (loaded == null)
            {
                loaded = TryLoadFile(_backupPath);
            }
            if (loaded == null)
            {
                loaded = AchievementEngine.CreateInitialState(_rules);
                NormalizeState(loaded);
                try
                {
                    SaveInternal(loaded);
                }
                catch
                {
                }
                return loaded;
            }

            NormalizeState(loaded);
            return loaded;
        }

        private TrackerState TryLoadFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) return null;
                TrackerState st = CreateSerializer().Deserialize<TrackerState>(json);
                return st;
            }
            catch
            {
                return null;
            }
        }

        private void NormalizeState(TrackerState st)
        {
            if (st.schemaVersion <= 0) st.schemaVersion = 1;
            if (st.settings == null) st.settings = new TrackerSettings();
            if (st.settings.customQuotes == null) st.settings.customQuotes = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(st.settings.quoteStyle)) st.settings.quoteStyle = "sarcastic";
            if (st.settings.allowedApps == null)
            {
                st.settings.allowedApps = TrackerSettings.CreateDefaultAllowedApps();
            }
            else
            {
                st.settings.allowedApps = NormalizeAppList(st.settings.allowedApps);
            }
            if (st.settings.hotkeyToggleMonitor == null) st.settings.hotkeyToggleMonitor = "Ctrl+Alt+P";
            if (st.settings.hotkeyOpenDashboard == null) st.settings.hotkeyOpenDashboard = "Ctrl+Alt+O";
            if (st.settings.hotkeyTestToast == null) st.settings.hotkeyTestToast = string.Empty;

            if (st.logs == null) st.logs = new List<SwearLogEntry>();
            if (st.achievements == null) st.achievements = new List<AchievementRecord>();
            if (st.customLexicon == null) st.customLexicon = new List<LexiconEntry>();

            AchievementEngine.SyncAchievementQuotes(st, _rules);
        }

        public static List<string> NormalizeAppList(IEnumerable<string> apps)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> result = new List<string>();
            if (apps == null) return result;
            foreach (string raw in apps)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string clean = raw.Trim().ToLowerInvariant();
                if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    clean = clean.Substring(0, clean.Length - 4);
                }
                if (clean.Length > 0 && seen.Add(clean))
                {
                    result.Add(clean);
                }
            }
            return result;
        }

        private void SaveInternal(TrackerState stateToSave)
        {
            if (!Directory.Exists(_dataDir))
            {
                Directory.CreateDirectory(_dataDir);
            }

            string json = CreateSerializer().Serialize(stateToSave);
            byte[] bytes = Utf8NoBom.GetBytes(json);
            string tmpPath = Path.Combine(_dataDir, "state.json.tmp." + Guid.NewGuid().ToString("N"));

            try
            {
                using (FileStream fs = new FileStream(
                    tmpPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    4096,
                    FileOptions.WriteThrough))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(_statePath))
                {
                    File.Replace(tmpPath, _statePath, _backupPath, true);
                }
                else
                {
                    File.Move(tmpPath, _statePath);
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch
                {
                }
            }
        }

        public void Flush()
        {
            lock (_sync)
            {
                SaveInternal(_state);
            }
        }

        public TrackerSettings GetSettingsSnapshot()
        {
            lock (_sync)
            {
                string json = CreateSerializer().Serialize(_state.settings);
                return CreateSerializer().Deserialize<TrackerSettings>(json);
            }
        }

        public List<LexiconEntry> GetCustomLexiconSnapshot()
        {
            lock (_sync)
            {
                return new List<LexiconEntry>(_state.customLexicon);
            }
        }

        public Dictionary<string, object> GetBootstrapPayload(object statusObj)
        {
            lock (_sync)
            {
                long nowMs = AchievementEngine.ToUnixMs(DateTime.UtcNow);
                Dictionary<string, object> res = new Dictionary<string, object>(StringComparer.Ordinal);
                res["state"] = _state;
                res["stats"] = BuildStatsDtoLocked(nowMs);
                res["rules"] = _rules;
                res["status"] = statusObj;
                return res;
            }
        }

        public StatsDto GetStatsSnapshot()
        {
            lock (_sync)
            {
                return BuildStatsDtoLocked(AchievementEngine.ToUnixMs(DateTime.UtcNow));
            }
        }

        private StatsDto BuildStatsDtoLocked(long referenceUtcMs)
        {
            ComputedStats raw = AchievementEngine.ComputeStats(_state, _rules, referenceUtcMs);
            StatsDto dto = new StatsDto();
            dto.todayKey = raw.todayKey;
            dto.totalHits = raw.totalHits;
            dto.todayHits = raw.todayHits;
            dto.totalPassion = raw.totalPassion;
            dto.enHits = raw.enHits;
            dto.zhHits = raw.zhHits;
            dto.fuckHits = raw.fuckHits;
            dto.zhAnatomyHits = raw.zhAnatomyHits;
            dto.todayAnatomyHits = raw.todayAnatomyHits;
            dto.todayLv3Hits = raw.todayLv3Hits;
            dto.caodanHits = raw.caodanHits;
            dto.wordCounts = raw.wordCounts;
            dto.canonicalCountsLower = raw.canonicalCountsLower;
            dto.activeGrandSlamLv3 = raw.activeGrandSlamLv3;
            dto.unlockedGrandSlamCount = raw.unlockedGrandSlamCount;

            int v1 = 0, v2 = 0, v3 = 0;
            raw.lvCounts.TryGetValue(1, out v1);
            raw.lvCounts.TryGetValue(2, out v2);
            raw.lvCounts.TryGetValue(3, out v3);
            dto.lvCounts["1"] = v1;
            dto.lvCounts["2"] = v2;
            dto.lvCounts["3"] = v3;

            int[] hourly = new int[24];
            if (_state.logs != null)
            {
                for (int i = 0; i < _state.logs.Count; i++)
                {
                    SwearLogEntry log = _state.logs[i];
                    if (log == null || log.hits == null || log.hits.Count == 0) continue;
                    DateTime localDt = AchievementEngine.FromUnixMsToLocal(log.timestampUtcMs);
                    if (localDt.Hour >= 0 && localDt.Hour < 24)
                    {
                        hourly[localDt.Hour] += log.hits.Count;
                    }
                }
            }
            dto.hourlyCounts = hourly;

            List<TopWordItem> top = new List<TopWordItem>();
            foreach (KeyValuePair<string, int> kv in raw.wordCounts)
            {
                TopWordItem item = new TopWordItem();
                item.word = kv.Key;
                item.count = kv.Value;
                top.Add(item);
            }
            top.Sort(delegate(TopWordItem a, TopWordItem b)
            {
                int cmp = b.count.CompareTo(a.count);
                if (cmp != 0) return cmp;
                return string.CompareOrdinal(a.word, b.word);
            });
            if (top.Count > 10)
            {
                top.RemoveRange(10, top.Count - 10);
            }
            dto.topWords = top;

            int unlocked = 0;
            int totalAch = _state.achievements != null ? _state.achievements.Count : 0;
            if (_state.achievements != null)
            {
                for (int i = 0; i < _state.achievements.Count; i++)
                {
                    if (_state.achievements[i].unlocked) unlocked++;
                }
            }
            dto.unlockedAchievements = unlocked;
            dto.totalAchievements = totalAch;
            return dto;
        }

        public RecordOutcome ProcessManualInput(string text, string source)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            lock (_sync)
            {
                MatchResult match = SwearMatcher.Match(
                    text,
                    _rules,
                    _state.settings,
                    _state.customLexicon,
                    string.IsNullOrEmpty(source) ? "web_typing" : source);
                return RecordMatchLocked(match, text, "web", "web", string.IsNullOrEmpty(source) ? "web_typing" : source);
            }
        }

        public RecordOutcome RecordMatchResult(
            MatchResult match,
            string rawTextSnippet,
            string appName,
            string windowKey,
            string source)
        {
            if (match == null || match.hits == null || match.hits.Count == 0) return null;
            lock (_sync)
            {
                return RecordMatchLocked(match, rawTextSnippet, appName, windowKey, source);
            }
        }

        private RecordOutcome RecordMatchLocked(
            MatchResult match,
            string rawTextSnippet,
            string appName,
            string windowKey,
            string source)
        {
            if (match == null || match.hits == null || match.hits.Count == 0) return null;

            long nowMs = AchievementEngine.ToUnixMs(DateTime.UtcNow);
            SwearLogEntry entry = new SwearLogEntry();
            entry.id = Guid.NewGuid().ToString("N");
            entry.timestampUtcMs = nowMs;
            entry.appName = string.IsNullOrEmpty(appName) ? "unknown" : appName;
            entry.windowKey = string.IsNullOrEmpty(windowKey) ? entry.appName : windowKey;
            entry.source = string.IsNullOrEmpty(source) ? "uia" : source;
            entry.hits = new List<MatchHit>(match.hits);
            entry.passion = match.totalPassion;

            if (_state.settings.privacyModeWordsOnly)
            {
                List<string> words = new List<string>(match.hits.Count);
                for (int i = 0; i < match.hits.Count; i++)
                {
                    words.Add(match.hits[i].word);
                }
                entry.text = string.Join(" / ", words.ToArray());
            }
            else
            {
                string trimmed = (rawTextSnippet ?? string.Empty).Trim();
                if (trimmed.Length > 64)
                {
                    trimmed = trimmed.Substring(0, 64);
                }
                entry.text = trimmed;
            }

            _state.logs.Add(entry);
            if (_state.logs.Count > MaxLogEntries)
            {
                _state.logs.RemoveRange(0, _state.logs.Count - MaxLogEntries);
            }

            List<AchievementRecord> newly = AchievementEngine.EvaluateAchievements(_state, _rules, entry);
            SaveInternal(_state);

            RecordOutcome outcome = new RecordOutcome();
            outcome.log = entry;
            outcome.newlyUnlocked = newly;
            outcome.stats = BuildStatsDtoLocked(nowMs);
            return outcome;
        }

        public TrackerSettings UpdateSettings(Dictionary<string, object> patch)
        {
            lock (_sync)
            {
                if (patch != null)
                {
                    TrackerSettings s = _state.settings;
                    bool bVal;
                    string strVal;

                    if (TryGetBool(patch, "includeNiubi", out bVal)) s.includeNiubi = bVal;
                    if (TryGetBool(patch, "includeEverydayEnglishWords", out bVal)) s.includeEverydayEnglishWords = bVal;
                    if (TryGetBool(patch, "soundEnabled", out bVal)) s.soundEnabled = bVal;
                    if (TryGetBool(patch, "enablePinyinFallback", out bVal)) s.enablePinyinFallback = bVal;
                    if (TryGetBool(patch, "privacyModeWordsOnly", out bVal)) s.privacyModeWordsOnly = bVal;
                    if (TryGetBool(patch, "monitoringEnabled", out bVal)) s.monitoringEnabled = bVal;
                    if (TryGetBool(patch, "monitorAllApps", out bVal)) s.monitorAllApps = bVal;
                    if (TryGetBool(patch, "desktopToastEnabled", out bVal)) s.desktopToastEnabled = bVal;
                    if (TryGetBool(patch, "launchAtStartup", out bVal)) s.launchAtStartup = bVal;

                    if (TryGetString(patch, "quoteStyle", out strVal))
                    {
                        s.quoteStyle = string.Equals(strVal, "gentle", StringComparison.OrdinalIgnoreCase)
                            ? "gentle"
                            : "sarcastic";
                    }
                    if (TryGetString(patch, "hotkeyToggleMonitor", out strVal)) s.hotkeyToggleMonitor = strVal.Trim();
                    if (TryGetString(patch, "hotkeyOpenDashboard", out strVal)) s.hotkeyOpenDashboard = strVal.Trim();
                    if (TryGetString(patch, "hotkeyTestToast", out strVal)) s.hotkeyTestToast = strVal.Trim();

                    object appsObj;
                    if (patch.TryGetValue("allowedApps", out appsObj) && appsObj != null)
                    {
                        List<string> parsedApps = new List<string>();
                        object[] arr = appsObj as object[];
                        if (arr != null)
                        {
                            for (int i = 0; i < arr.Length; i++)
                            {
                                if (arr[i] != null) parsedApps.Add(arr[i].ToString());
                            }
                            s.allowedApps = NormalizeAppList(parsedApps);
                        }
                        else
                        {
                            System.Collections.ArrayList al = appsObj as System.Collections.ArrayList;
                            if (al != null)
                            {
                                for (int i = 0; i < al.Count; i++)
                                {
                                    if (al[i] != null) parsedApps.Add(al[i].ToString());
                                }
                                s.allowedApps = NormalizeAppList(parsedApps);
                            }
                        }
                    }

                    object quotesObj;
                    if (patch.TryGetValue("customQuotes", out quotesObj))
                    {
                        Dictionary<string, object> qDict = quotesObj as Dictionary<string, object>;
                        if (qDict != null)
                        {
                            Dictionary<string, string> nextQuotes = new Dictionary<string, string>(StringComparer.Ordinal);
                            foreach (KeyValuePair<string, object> kv in qDict)
                            {
                                if (kv.Value != null)
                                {
                                    string v = kv.Value.ToString().Trim();
                                    if (v.Length > 0) nextQuotes[kv.Key] = v;
                                }
                            }
                            s.customQuotes = nextQuotes;
                        }
                    }
                }

                AchievementEngine.SyncAchievementQuotes(_state, _rules);
                SaveInternal(_state);
                string copyJson = CreateSerializer().Serialize(_state.settings);
                return CreateSerializer().Deserialize<TrackerSettings>(copyJson);
            }
        }

        public bool ToggleMonitoring(bool? explicitState)
        {
            lock (_sync)
            {
                _state.settings.monitoringEnabled = explicitState.HasValue
                    ? explicitState.Value
                    : !_state.settings.monitoringEnabled;
                SaveInternal(_state);
                return _state.settings.monitoringEnabled;
            }
        }

        public List<LexiconEntry> AddCustomWord(string word, int level, string lang, bool anatomy)
        {
            if (string.IsNullOrWhiteSpace(word))
            {
                throw new ArgumentException("Word is required");
            }
            string cleanWord = word.Trim();
            if (level < 1) level = 1;
            if (level > 3) level = 3;
            string cleanLang = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "zh";

            lock (_sync)
            {
                for (int i = _state.customLexicon.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(_state.customLexicon[i].word, cleanWord, StringComparison.OrdinalIgnoreCase))
                    {
                        _state.customLexicon.RemoveAt(i);
                    }
                }

                LexiconEntry entry = new LexiconEntry();
                entry.word = cleanWord;
                entry.canonicalWord = cleanWord;
                entry.level = level;
                entry.lang = cleanLang;
                entry.anatomy = anatomy;
                entry.singleCharContext = (cleanLang == "zh" && cleanWord.Length == 1);
                entry.contextMode = string.Empty;
                entry.everydayAmbiguous = false;
                entry.grandSlam = false;
                _state.customLexicon.Add(entry);

                SaveInternal(_state);
                return new List<LexiconEntry>(_state.customLexicon);
            }
        }

        public List<LexiconEntry> DeleteCustomWord(string word)
        {
            lock (_sync)
            {
                if (!string.IsNullOrWhiteSpace(word))
                {
                    string clean = word.Trim();
                    for (int i = _state.customLexicon.Count - 1; i >= 0; i--)
                    {
                        if (string.Equals(_state.customLexicon[i].word, clean, StringComparison.OrdinalIgnoreCase))
                        {
                            _state.customLexicon.RemoveAt(i);
                        }
                    }
                    SaveInternal(_state);
                }
                return new List<LexiconEntry>(_state.customLexicon);
            }
        }

        public List<LexiconEntry> ResetCustomLexicon()
        {
            lock (_sync)
            {
                _state.customLexicon.Clear();
                SaveInternal(_state);
                return new List<LexiconEntry>();
            }
        }

        public List<AchievementRecord> UpdateQuote(string id, string quote, bool resetAll)
        {
            lock (_sync)
            {
                if (resetAll)
                {
                    _state.settings.customQuotes.Clear();
                }
                else if (!string.IsNullOrWhiteSpace(id))
                {
                    string cleanId = id.Trim();
                    string cleanQuote = (quote ?? string.Empty).Trim();
                    if (cleanQuote.Length == 0)
                    {
                        _state.settings.customQuotes.Remove(cleanId);
                    }
                    else
                    {
                        _state.settings.customQuotes[cleanId] = cleanQuote;
                    }
                }
                AchievementEngine.SyncAchievementQuotes(_state, _rules);
                SaveInternal(_state);
                return new List<AchievementRecord>(_state.achievements);
            }
        }

        public List<AchievementRecord> GetAchievementsSnapshot()
        {
            lock (_sync)
            {
                return new List<AchievementRecord>(_state.achievements);
            }
        }

        public string ExportJson()
        {
            lock (_sync)
            {
                return CreateSerializer().Serialize(_state);
            }
        }

        public void ImportJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new ArgumentException("Empty JSON backup");
            }
            TrackerState imported = CreateSerializer().Deserialize<TrackerState>(json);
            if (imported == null)
            {
                throw new InvalidOperationException("Invalid backup format");
            }
            lock (_sync)
            {
                NormalizeState(imported);
                _state = imported;
                SaveInternal(_state);
            }
        }

        public void ResetData(string scope)
        {
            lock (_sync)
            {
                if (string.Equals(scope, "today", StringComparison.OrdinalIgnoreCase))
                {
                    string todayKey = AchievementEngine.GetLocalDateKey(AchievementEngine.ToUnixMs(DateTime.UtcNow));
                    List<SwearLogEntry> kept = new List<SwearLogEntry>();
                    for (int i = 0; i < _state.logs.Count; i++)
                    {
                        SwearLogEntry e = _state.logs[i];
                        if (e != null && AchievementEngine.GetLocalDateKey(e.timestampUtcMs) != todayKey)
                        {
                            kept.Add(e);
                        }
                    }
                    _state.logs = kept;
                }
                else
                {
                    _state.logs.Clear();
                    _state.achievements.Clear();
                    AchievementEngine.SyncAchievementQuotes(_state, _rules);
                }
                SaveInternal(_state);
            }
        }

        private static bool TryGetBool(Dictionary<string, object> dict, string key, out bool value)
        {
            object raw;
            if (dict.TryGetValue(key, out raw) && raw is bool)
            {
                value = (bool)raw;
                return true;
            }
            value = false;
            return false;
        }

        private static bool TryGetString(Dictionary<string, object> dict, string key, out string value)
        {
            object raw;
            if (dict.TryGetValue(key, out raw) && raw != null)
            {
                value = raw.ToString();
                return true;
            }
            value = string.Empty;
            return false;
        }
    }
}
