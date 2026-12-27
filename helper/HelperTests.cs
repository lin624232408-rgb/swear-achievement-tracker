using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using SwearTracker.Core;
using SwearTracker.Helper;

namespace SwearTracker.Tests
{
    internal static class HelperTests
    {
        private static int _passed;
        private static int _failed;
        private static readonly List<string> Failures = new List<string>();

        private static void Check(string name, bool condition, string detail)
        {
            if (condition)
            {
                _passed++;
            }
            else
            {
                _failed++;
                Failures.Add(string.Format("[FAIL] {0}: {1}", name, detail));
            }
        }

        private static int Main(string[] args)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string projectRoot = Directory.GetParent(baseDir.TrimEnd('\\', '/')).FullName;
            string rulesPath = Path.Combine(projectRoot, "core", "rules.json");
            RulesConfig rules = RulesLoader.LoadFromFile(rulesPath);

            string tempDir = Path.Combine(Path.GetTempPath(), "swear_helper_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                TestStateStoreAndAtomicPersistence(rules, tempDir);
                TestInputMonitorPolicyAndDelta(rules);
                TestHotkeyParser();
                TestSoundSynthesizer();
                TestLocalHttpServerAndSse(rules, projectRoot, tempDir);
            }
            catch (Exception ex)
            {
                _failed++;
                Failures.Add("[CRASH] Unhandled test exception: " + ex.ToString());
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir))
                    {
                        Directory.Delete(tempDir, true);
                    }
                }
                catch
                {
                }
            }

            for (int i = 0; i < Failures.Count; i++)
            {
                Console.WriteLine(Failures[i]);
            }
            Console.WriteLine("HelperTests Summary: Passed={0}, Failed={1}", _passed, _failed);
            return _failed == 0 ? 0 : 1;
        }

        private static void TestStateStoreAndAtomicPersistence(RulesConfig rules, string tempDir)
        {
            string storeDir = Path.Combine(tempDir, "store1");
            StateStore store = new StateStore(rules, storeDir);

            // 1. Privacy mode words-only check: raw surrounding text must NOT be persisted to disk
            RecordOutcome res = store.ProcessManualInput("我的敏感账号密码是123456 这玩意真他妈的离谱", "web_typing");
            Check("StateStore.RecordMatch", res != null && res.log != null && res.log.hits.Count == 2,
                res == null ? "null outcome" : "hits=" + res.log.hits.Count.ToString());
            Check("StateStore.PrivacyWordsOnly", res != null && res.log.text == "他妈的 / 离谱",
                res == null ? "null" : "text=" + res.log.text);

            string statePath = Path.Combine(storeDir, "state.json");
            Check("StateStore.FileCreated", File.Exists(statePath), "state.json missing");
            string diskText = File.ReadAllText(statePath, Encoding.UTF8);
            Check("StateStore.NoSensitiveLeakOnDisk", diskText.IndexOf("123456", StringComparison.Ordinal) < 0,
                "Raw sensitive context leaked to state.json");

            // 2. StatsDto JSON serialization (no Dictionary<int,int> crash)
            string statsJson = StateStore.CreateSerializer().Serialize(res.stats);
            Check("StateStore.StatsDtoSerializable",
                statsJson.IndexOf("\"lvCounts\"", StringComparison.Ordinal) >= 0 &&
                statsJson.IndexOf("\"hourlyCounts\"", StringComparison.Ordinal) >= 0 &&
                statsJson.IndexOf("\"topWords\"", StringComparison.Ordinal) >= 0,
                "StatsDto JSON missing expected fields");

            // 3. Second write creates .bak, then corrupt state.json -> reload recovers from .bak
            store.ProcessManualInput("what the fuck", "web_typing");
            string bakPath = Path.Combine(storeDir, "state.json.bak");
            Check("StateStore.BakCreated", File.Exists(bakPath), "state.json.bak missing after second save");

            // Write a third update so .bak has 2 logs, then corrupt primary state.json
            store.ProcessManualInput("shit", "web_typing");
            File.WriteAllText(statePath, "{corrupt json!!!", Encoding.UTF8);

            StateStore recovered = new StateStore(rules, storeDir);
            StatsDto recStats = recovered.GetStatsSnapshot();
            Check("StateStore.RecoverFromBak", recStats.totalHits >= 3,
                "Expected >=3 hits recovered from .bak, got " + recStats.totalHits.ToString());
        }

        private static void TestInputMonitorPolicyAndDelta(RulesConfig rules)
        {
            List<string> allowed = TrackerSettings.CreateDefaultAllowedApps();
            // Even if someone forces powershell / keepassxc into allowedApps, permanent blocklist MUST win
            List<string> poisonedAllowed = new List<string>(allowed);
            poisonedAllowed.Add("powershell");
            poisonedAllowed.Add("cmd");
            poisonedAllowed.Add("windowsterminal");
            poisonedAllowed.Add("keepassxc");
            poisonedAllowed.Add("1password");
            poisonedAllowed.Add("bitwarden");

            Check("Policy.BlockPowershell",
                InputMonitor.EvaluateProcessPolicy("powershell", "Windows PowerShell", poisonedAllowed) == ProcessPolicyResult.BlockedPermanent,
                "powershell must be permanently blocked");
            Check("Policy.BlockCmd",
                InputMonitor.EvaluateProcessPolicy("CMD.exe", "Command Prompt", poisonedAllowed) == ProcessPolicyResult.BlockedPermanent,
                "cmd must be permanently blocked");
            Check("Policy.BlockWindowsTerminal",
                InputMonitor.EvaluateProcessPolicy("WindowsTerminal", "Terminal", poisonedAllowed) == ProcessPolicyResult.BlockedPermanent,
                "windowsterminal must be permanently blocked");
            Check("Policy.BlockKeePassXC",
                InputMonitor.EvaluateProcessPolicy("KeePassXC", "Vault", poisonedAllowed) == ProcessPolicyResult.BlockedPermanent,
                "keepassxc must be permanently blocked");
            Check("Policy.Block1Password",
                InputMonitor.EvaluateProcessPolicy("1Password", "1Password", poisonedAllowed) == ProcessPolicyResult.BlockedPermanent,
                "1password must be permanently blocked");
            Check("Policy.BlockBitwarden",
                InputMonitor.EvaluateProcessPolicy("Bitwarden", "Bitwarden", poisonedAllowed) == ProcessPolicyResult.BlockedPermanent,
                "bitwarden must be permanently blocked");

            Check("Policy.BlockUnknownEmpty",
                InputMonitor.EvaluateProcessPolicy("", "Elevated", poisonedAllowed) == ProcessPolicyResult.BlockedUnknown,
                "empty/inaccessible proc must fail-closed");
            Check("Policy.BlockSelfDashboard",
                InputMonitor.EvaluateProcessPolicy("chrome", "激情工作 · 脏话成就系统 - Google Chrome", allowed) == ProcessPolicyResult.BlockedSelf,
                "self dashboard tab must be skipped");
            Check("Policy.AllowWhitelisted",
                InputMonitor.EvaluateProcessPolicy("weixin", "微信", allowed) == ProcessPolicyResult.Allowed,
                "weixin should be allowed");
            Check("Policy.RejectNonWhitelisted",
                InputMonitor.EvaluateProcessPolicy("randomapp", "Some Window", allowed) == ProcessPolicyResult.NotWhitelisted,
                "non-whitelisted app should be rejected");
            Check("Policy.MonitorAllAppsAllowsNormal",
                InputMonitor.EvaluateProcessPolicy("antigravity", "Antigravity Chat", allowed, true) == ProcessPolicyResult.Allowed,
                "monitorAllApps=true should allow normal desktop apps");
            Check("Policy.MonitorAllAppsStillBlocksTerminal",
                InputMonitor.EvaluateProcessPolicy("powershell", "Windows PowerShell", allowed, true) == ProcessPolicyResult.BlockedPermanent,
                "monitorAllApps=true must still block terminals");
            Check("Policy.MonitorAllAppsStillBlocksPasswordMgr",
                InputMonitor.EvaluateProcessPolicy("keepassxc", "KeePassXC", allowed, true) == ProcessPolicyResult.BlockedPermanent,
                "monitorAllApps=true must still block password managers");
            Check("Policy.MonitorAllAppsStillBlocksSelf",
                InputMonitor.EvaluateProcessPolicy("msedge", "激情工作 · 脏话成就系统 - Edge", allowed, true) == ProcessPolicyResult.BlockedSelf,
                "monitorAllApps=true must still skip self dashboard");

            // Legacy JSON without monitorAllApps field must default to true
            TrackerSettings legacyCfg = StateStore.CreateSerializer().Deserialize<TrackerSettings>("{\"monitoringEnabled\":true}");
            Check("Settings.LegacyDefaultsMonitorAllApps", legacyCfg != null && legacyCfg.monitorAllApps,
                "Old state.json without monitorAllApps should default to true");

            // Enter-clears-box race fallback gate
            Check("EnterFallback.AllowsWhenUiaEmptyAndSafe",
                InputMonitor.ShouldFallbackRawAfterEmptyEnter(FocusMode.UiaReadable, true, false, true),
                "Enter with empty UIA delta on verified safe HWND should allow Raw fallback");
            Check("EnterFallback.BlocksWhenUiaMatched",
                !InputMonitor.ShouldFallbackRawAfterEmptyEnter(FocusMode.UiaReadable, true, true, true),
                "Enter when UIA already matched must NOT fall back (zero double count)");
            Check("EnterFallback.BlocksWhenNotVerifiedSafe",
                !InputMonitor.ShouldFallbackRawAfterEmptyEnter(FocusMode.UiaReadable, true, false, false),
                "Enter without verified non-password HWND must fail-closed");
            Check("EnterFallback.BlocksPasswordMode",
                !InputMonitor.ShouldFallbackRawAfterEmptyEnter(FocusMode.BlockedPassword, true, false, true),
                "Password mode must never fall back to Raw");

            // FocusMode Raw-buffer gate: UIA-readable MUST disable Raw counting; password/unknown MUST fail-closed
            Check("RawGate.UiaReadableDisabled", !InputMonitor.ShouldAcceptRawBufferForMode(FocusMode.UiaReadable),
                "UiaReadable must disable Raw buffer");
            Check("RawGate.PasswordDisabled", !InputMonitor.ShouldAcceptRawBufferForMode(FocusMode.BlockedPassword),
                "BlockedPassword must disable Raw buffer");
            Check("RawGate.UnknownUnsafeDisabled", !InputMonitor.ShouldAcceptRawBufferForMode(FocusMode.UnknownUnsafe),
                "UnknownUnsafe must disable Raw buffer");
            Check("RawGate.UiaUnreadableSafeEnabled", InputMonitor.ShouldAcceptRawBufferForMode(FocusMode.UiaUnreadableSafe),
                "UiaUnreadableSafe should enable Raw buffer");

            // UIA Delta extraction & boundary-spanning without double-counting
            TrackerSettings cfg = new TrackerSettings();
            string ctxWin;
            int prefLen;

            // Normal append
            bool hasDelta1 = InputMonitor.ExtractDeltaWithContext("今天真", "今天真卧槽", out ctxWin, out prefLen);
            MatchResult hits1 = InputMonitor.FilterNewHits(SwearMatcher.Match(ctxWin, rules, cfg), prefLen);
            Check("Delta.NormalAppend", hasDelta1 && hits1.hits.Count == 1 && hits1.hits[0].word == "卧槽",
                "Expected 1 hit '卧槽'");

            // Follow-up text after already-counted swear -> 0 duplicate hits!
            bool hasDelta2 = InputMonitor.ExtractDeltaWithContext("今天真卧槽", "今天真卧槽啊今天加班", out ctxWin, out prefLen);
            MatchResult hits2 = InputMonitor.FilterNewHits(SwearMatcher.Match(ctxWin, rules, cfg), prefLen);
            Check("Delta.NoDuplicateOnFollowup", hasDelta2 && hits2.hits.Count == 0,
                "Expected 0 duplicate hits, got " + hits2.hits.Count.ToString());

            // Boundary-spanning split commit: "我" committed first, then "操"
            bool hasDelta3 = InputMonitor.ExtractDeltaWithContext("这图纸我", "这图纸我操", out ctxWin, out prefLen);
            MatchResult hits3 = InputMonitor.FilterNewHits(SwearMatcher.Match(ctxWin, rules, cfg), prefLen);
            Check("Delta.SplitCommit", hasDelta3 && hits3.hits.Count == 1 && hits3.hits[0].word == "我操",
                "Expected split commit '我操' to match");

            // Deletion / backspace -> 0 hits
            bool hasDelta4 = InputMonitor.ExtractDeltaWithContext("今天真卧槽", "今天真卧", out ctxWin, out prefLen);
            Check("Delta.DeletionIgnored", !hasDelta4, "Deletion must return false");

            // Sliding >64-char window overlap
            string prev64 = new string('a', 60) + "测试文本";
            string curr64 = new string('a', 57) + "测试文本卧槽！";
            bool hasDelta5 = InputMonitor.ExtractDeltaWithContext(prev64, curr64, out ctxWin, out prefLen);
            MatchResult hits5 = InputMonitor.FilterNewHits(SwearMatcher.Match(ctxWin, rules, cfg), prefLen);
            Check("Delta.SlidingWindow64", hasDelta5 && hits5.hits.Count == 1 && hits5.hits[0].word == "卧槽",
                "Sliding window delta failed");

            // Box cleared then new message
            bool hasDelta6 = InputMonitor.ExtractDeltaWithContext("", "what the fuck", out ctxWin, out prefLen);
            MatchResult hits6 = InputMonitor.FilterNewHits(SwearMatcher.Match(ctxWin, rules, cfg), prefLen);
            Check("Delta.ClearedBoxNewMsg", hasDelta6 && hits6.hits.Count == 1 && hits6.hits[0].word == "fuck",
                "Cleared box new message failed");
        }

        private static void TestHotkeyParser()
        {
            uint mods;
            uint vk;
            string norm;

            Check("Hotkey.CtrlAltP",
                HotkeyParser.TryParse("Ctrl+Alt+P", out mods, out vk, out norm)
                && vk == (uint)'P'
                && (mods & NativeMethods.MOD_CONTROL) != 0
                && (mods & NativeMethods.MOD_ALT) != 0
                && norm == "Ctrl+Alt+P",
                "Ctrl+Alt+P parse failed");

            Check("Hotkey.CtrlShiftF9",
                HotkeyParser.TryParse("ctrl + shift + f9", out mods, out vk, out norm)
                && vk == 0x78
                && norm == "Ctrl+Shift+F9",
                "Ctrl+Shift+F9 parse failed");

            Check("Hotkey.EmptyDisabled",
                HotkeyParser.TryParse("", out mods, out vk, out norm) && vk == 0 && mods == 0,
                "Empty hotkey should parse as disabled");

            Check("Hotkey.BareKeyRejected",
                !HotkeyParser.TryParse("P", out mods, out vk, out norm),
                "Bare key without modifier must be rejected");

            Check("Hotkey.InvalidKeyRejected",
                !HotkeyParser.TryParse("Ctrl+Alt+UNKNOWNKEY", out mods, out vk, out norm),
                "Unknown key must be rejected");
        }

        private static void TestSoundSynthesizer()
        {
            byte[] wav = SoundSynthesizer.BuildUnlockChimeWav();
            Check("Sound.WavLength", wav != null && wav.Length > 44000, "WAV too short");
            string riff = Encoding.ASCII.GetString(wav, 0, 4);
            string wave = Encoding.ASCII.GetString(wav, 8, 4);
            string fmt = Encoding.ASCII.GetString(wav, 12, 4);
            string data = Encoding.ASCII.GetString(wav, 36, 4);
            Check("Sound.WavHeader", riff == "RIFF" && wave == "WAVE" && fmt == "fmt " && data == "data",
                string.Format("Bad WAV header: {0}/{1}/{2}/{3}", riff, wave, fmt, data));
        }

        private static void TestLocalHttpServerAndSse(RulesConfig rules, string projectRoot, string tempDir)
        {
            const int testPort = 18527;
            string storeDir = Path.Combine(tempDir, "http_store");
            StateStore store = new StateStore(rules, storeDir);

            using (LocalHttpServer server = new LocalHttpServer(testPort, projectRoot, store))
            {
                server.GetStatusProvider = delegate
                {
                    Dictionary<string, object> s = new Dictionary<string, object>();
                    s["monitoringEnabled"] = store.GetSettingsSnapshot().monitoringEnabled;
                    s["port"] = testPort;
                    return s;
                };
                server.Start();
                Thread.Sleep(100);

                // 1. GET / returns 200, no-store, injected token meta
                string respIndex = SendRawHttp(testPort,
                    "GET / HTTP/1.1\r\n" +
                    "Host: 127.0.0.1:" + testPort + "\r\n" +
                    "Connection: close\r\n\r\n");
                Check("Http.Index200", respIndex.StartsWith("HTTP/1.1 200 OK", StringComparison.Ordinal), "Index not 200");
                Check("Http.IndexNoStore", respIndex.IndexOf("Cache-Control: no-store", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Index missing no-store");
                Check("Http.IndexInjectedToken",
                    respIndex.IndexOf("name=\"swear-tracker-token\" content=\"" + server.AuthToken + "\"", StringComparison.Ordinal) >= 0,
                    "Index missing injected auth token meta");

                // 2. /api/bootstrap without token -> 401
                string respNoTok = SendRawHttp(testPort,
                    "GET /api/bootstrap HTTP/1.1\r\n" +
                    "Host: 127.0.0.1:" + testPort + "\r\n" +
                    "Connection: close\r\n\r\n");
                Check("Http.NoToken401", respNoTok.StartsWith("HTTP/1.1 401", StringComparison.Ordinal), "Expected 401");

                // 3. Bad Origin -> 403
                string respBadOrigin = SendRawHttp(testPort,
                    "GET /api/bootstrap HTTP/1.1\r\n" +
                    "Host: 127.0.0.1:" + testPort + "\r\n" +
                    "Origin: https://evil.example\r\n" +
                    "X-Auth-Token: " + server.AuthToken + "\r\n" +
                    "Connection: close\r\n\r\n");
                Check("Http.BadOrigin403", respBadOrigin.StartsWith("HTTP/1.1 403", StringComparison.Ordinal), "Expected 403 for bad Origin");

                // 4. Bad Host -> 403
                string respBadHost = SendRawHttp(testPort,
                    "GET /api/bootstrap HTTP/1.1\r\n" +
                    "Host: evil.example\r\n" +
                    "X-Auth-Token: " + server.AuthToken + "\r\n" +
                    "Connection: close\r\n\r\n");
                Check("Http.BadHost403", respBadHost.StartsWith("HTTP/1.1 403", StringComparison.Ordinal), "Expected 403 for bad Host");

                // 5. Path traversal -> 403
                string respTrav = SendRawHttp(testPort,
                    "GET /../core/rules.json HTTP/1.1\r\n" +
                    "Host: 127.0.0.1:" + testPort + "\r\n" +
                    "Connection: close\r\n\r\n");
                Check("Http.PathTraversal403", respTrav.StartsWith("HTTP/1.1 403", StringComparison.Ordinal), "Expected 403 for path traversal");

                // 6. Valid /api/bootstrap -> 200 JSON
                string respBoot = SendRawHttp(testPort,
                    "GET /api/bootstrap HTTP/1.1\r\n" +
                    "Host: 127.0.0.1:" + testPort + "\r\n" +
                    "X-Auth-Token: " + server.AuthToken + "\r\n" +
                    "Connection: close\r\n\r\n");
                Check("Http.Bootstrap200",
                    respBoot.StartsWith("HTTP/1.1 200 OK", StringComparison.Ordinal) &&
                    respBoot.IndexOf("\"first_blood\"", StringComparison.Ordinal) >= 0,
                    "Bootstrap failed");

                // 7. Connect live SSE client and trigger POST /api/input
                StringBuilder sseReceived = new StringBuilder();
                ManualResetEventSlim sseConnected = new ManualResetEventSlim(false);
                ManualResetEventSlim sseGotSwear = new ManualResetEventSlim(false);

                using (TcpClient sseClient = new TcpClient())
                {
                    sseClient.Connect("127.0.0.1", testPort);
                    NetworkStream sseStream = sseClient.GetStream();
                    string sseReq =
                        "GET /events?token=" + server.AuthToken + " HTTP/1.1\r\n" +
                        "Host: 127.0.0.1:" + testPort + "\r\n\r\n";
                    byte[] sseReqBytes = Encoding.ASCII.GetBytes(sseReq);
                    sseStream.Write(sseReqBytes, 0, sseReqBytes.Length);
                    sseStream.Flush();

                    Thread sseReader = new Thread(new ThreadStart(delegate
                    {
                        try
                        {
                            byte[] buf = new byte[4096];
                            while (true)
                            {
                                int n = sseStream.Read(buf, 0, buf.Length);
                                if (n <= 0) break;
                                string chunk = Encoding.UTF8.GetString(buf, 0, n);
                                lock (sseReceived)
                                {
                                    sseReceived.Append(chunk);
                                    string all = sseReceived.ToString();
                                    if (all.IndexOf("event: connected", StringComparison.Ordinal) >= 0)
                                    {
                                        sseConnected.Set();
                                    }
                                    if (all.IndexOf("event: achievement_unlocked", StringComparison.Ordinal) >= 0)
                                    {
                                        sseGotSwear.Set();
                                        break;
                                    }
                                }
                            }
                        }
                        catch
                        {
                        }
                    }));
                    sseReader.IsBackground = true;
                    sseReader.Start();

                    Check("Http.SseConnected", sseConnected.Wait(2000), "SSE connected event timeout");

                    // POST /api/input with bilingual swear
                    string inputBody = "{\"text\":\"这图纸真他妈的离谱 what the fuck\",\"source\":\"web_typing\"}";
                    string respInput = SendJsonPost(testPort, "/api/input", server.AuthToken, inputBody);
                    Check("Http.PostInput200",
                        respInput.StartsWith("HTTP/1.1 200 OK", StringComparison.Ordinal) &&
                        respInput.IndexOf("\"bilingual_master\"", StringComparison.Ordinal) >= 0,
                        "POST /api/input failed: " + respInput);

                    Check("Http.SseReceivedAchievement", sseGotSwear.Wait(2000), "SSE did not receive achievement_unlocked");
                }

                // 8. POST /api/settings, lexicon add/delete, quotes update, export, reset
                string respSet = SendJsonPost(testPort, "/api/settings", server.AuthToken,
                    "{\"quoteStyle\":\"gentle\",\"includeNiubi\":false}");
                Check("Http.PostSettings200",
                    respSet.StartsWith("HTTP/1.1 200 OK", StringComparison.Ordinal) &&
                    respSet.IndexOf("\"gentle\"", StringComparison.Ordinal) >= 0,
                    "POST /api/settings failed");

                string respAddWord = SendJsonPost(testPort, "/api/lexicon/add", server.AuthToken,
                    "{\"word\":\"绝绝子\",\"level\":1,\"lang\":\"zh\",\"anatomy\":false}");
                Check("Http.LexiconAdd200",
                    respAddWord.StartsWith("HTTP/1.1 200 OK", StringComparison.Ordinal) &&
                    respAddWord.IndexOf("绝绝子", StringComparison.Ordinal) >= 0,
                    "POST /api/lexicon/add failed");

                string respDelWord = SendJsonPost(testPort, "/api/lexicon/delete", server.AuthToken,
                    "{\"word\":\"绝绝子\"}");
                Check("Http.LexiconDelete200",
                    respDelWord.StartsWith("HTTP/1.1 200 OK", StringComparison.Ordinal) &&
                    respDelWord.IndexOf("绝绝子", StringComparison.Ordinal) < 0,
                    "POST /api/lexicon/delete failed");

                string respQuote = SendJsonPost(testPort, "/api/quotes/update", server.AuthToken,
                    "{\"id\":\"first_blood\",\"quote\":\"自定义首杀评语\"}");
                Check("Http.QuoteUpdate200",
                    respQuote.StartsWith("HTTP/1.1 200 OK", StringComparison.Ordinal) &&
                    respQuote.IndexOf("自定义首杀评语", StringComparison.Ordinal) >= 0,
                    "POST /api/quotes/update failed");

                string respExport = SendRawHttp(testPort,
                    "GET /api/export HTTP/1.1\r\n" +
                    "Host: 127.0.0.1:" + testPort + "\r\n" +
                    "X-Auth-Token: " + server.AuthToken + "\r\n" +
                    "Connection: close\r\n\r\n");
                Check("Http.Export200",
                    respExport.StartsWith("HTTP/1.1 200 OK", StringComparison.Ordinal) &&
                    respExport.IndexOf("attachment; filename=\"swear-tracker-backup.json\"", StringComparison.Ordinal) >= 0,
                    "GET /api/export failed");

                string respReset = SendJsonPost(testPort, "/api/reset", server.AuthToken, "{\"scope\":\"all\"}");
                Check("Http.Reset200",
                    respReset.StartsWith("HTTP/1.1 200 OK", StringComparison.Ordinal) &&
                    respReset.IndexOf("\"totalHits\":0", StringComparison.Ordinal) >= 0,
                    "POST /api/reset failed");
            }
        }

        private static string SendJsonPost(int port, string path, string token, string jsonBody)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
            string hdr =
                "POST " + path + " HTTP/1.1\r\n" +
                "Host: 127.0.0.1:" + port + "\r\n" +
                "Origin: http://127.0.0.1:" + port + "\r\n" +
                "X-Auth-Token: " + token + "\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                "Content-Length: " + bodyBytes.Length.ToString() + "\r\n" +
                "Connection: close\r\n\r\n";

            using (TcpClient client = new TcpClient())
            {
                client.Connect("127.0.0.1", port);
                using (NetworkStream ns = client.GetStream())
                {
                    ns.ReadTimeout = 3000;
                    ns.WriteTimeout = 3000;
                    byte[] hBytes = Encoding.ASCII.GetBytes(hdr);
                    ns.Write(hBytes, 0, hBytes.Length);
                    ns.Write(bodyBytes, 0, bodyBytes.Length);
                    ns.Flush();
                    return ReadAllUtf8(ns);
                }
            }
        }

        private static string SendRawHttp(int port, string rawRequest)
        {
            using (TcpClient client = new TcpClient())
            {
                client.Connect("127.0.0.1", port);
                using (NetworkStream ns = client.GetStream())
                {
                    ns.ReadTimeout = 3000;
                    ns.WriteTimeout = 3000;
                    byte[] bytes = Encoding.ASCII.GetBytes(rawRequest);
                    ns.Write(bytes, 0, bytes.Length);
                    ns.Flush();
                    return ReadAllUtf8(ns);
                }
            }
        }

        private static string ReadAllUtf8(NetworkStream ns)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[4096];
                int n;
                while ((n = ns.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }
    }
}
