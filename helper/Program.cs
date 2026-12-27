using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("SwearTrackerHelper")]
[assembly: AssemblyDescription("Local Swear Achievement Tracker Windows Tray Helper (Raw Input + MTA UIA + Local HTTP/SSE)")]
[assembly: AssemblyCompany("Local Dev")]
[assembly: AssemblyProduct("Local Swear Achievement Tracker")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace SwearTracker.Helper
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = "Local\\SwearAchievementTrackerHelper_SingleInstance_v1";

        [STAThread]
        private static int Main(string[] args)
        {
            EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            int port = 18427;
            string dataDir = null;
            bool selfTest = false;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase))
                {
                    selfTest = true;
                }
                else if (string.Equals(a, "--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int p;
                    if (int.TryParse(args[++i], out p) && p >= 1024 && p <= 65535)
                    {
                        port = p;
                    }
                }
                else if (string.Equals(a, "--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    dataDir = args[++i];
                }
            }

            string projectRoot = ResolveProjectRoot();
            if (string.IsNullOrEmpty(projectRoot))
            {
                if (!selfTest)
                {
                    MessageBox.Show(
                        "未找到 core\\rules.json，请将 SwearTrackerHelper.exe 放在项目根目录或 helper 子目录中运行。",
                        "脏话成就系统",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
                return 2;
            }

            if (selfTest)
            {
                return RunSelfTest(projectRoot, port, dataDir);
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    try
                    {
                        Process.Start("http://127.0.0.1:" + port.ToString() + "/");
                    }
                    catch
                    {
                    }
                    return 0;
                }

                try
                {
                    using (HelperAppContext ctx = new HelperAppContext(projectRoot, port, dataDir, true))
                    {
                        Application.Run(ctx);
                    }
                    return 0;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        "SwearTrackerHelper 启动失败：\n" + ex.Message,
                        "脏话成就系统",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                    return 1;
                }
            }
        }

        private static int RunSelfTest(string projectRoot, int port, string dataDir)
        {
            int exitCode = 1;
            try
            {
                using (HelperAppContext ctx = new HelperAppContext(projectRoot, port, dataDir, false))
                {
                    System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
                    t.Interval = 400;
                    t.Tick += delegate
                    {
                        t.Stop();
                        t.Dispose();
                        try
                        {
                            // Render a brief non-focus-stealing Steam toast (no sound in automated self-test)
                            SwearTracker.Core.AchievementRecord demo = new SwearTracker.Core.AchievementRecord();
                            demo.id = "self_test";
                            demo.name = "自检通过";
                            demo.roast_quote = "SwearTrackerHelper 自检正常";
                            ctx.Toasts.ShowAchievement(demo, false);

                            // Verify local HTTP /api/status with session token
                            bool httpOk = ProbeLocalStatus(port, ctx.Server.AuthToken);
                            byte[] wav = SoundSynthesizer.BuildUnlockChimeWav();
                            bool wavOk = wav != null && wav.Length > 44;

                            exitCode = (httpOk && wavOk) ? 0 : 1;
                        }
                        catch
                        {
                            exitCode = 1;
                        }
                        finally
                        {
                            System.Windows.Forms.Timer exitTimer = new System.Windows.Forms.Timer();
                            exitTimer.Interval = 350;
                            exitTimer.Tick += delegate
                            {
                                exitTimer.Stop();
                                exitTimer.Dispose();
                                ctx.ExitApplication();
                            };
                            exitTimer.Start();
                        }
                    };
                    t.Start();
                    Application.Run(ctx);
                }
            }
            catch
            {
                exitCode = 1;
            }
            return exitCode;
        }

        private static bool ProbeLocalStatus(int port, string token)
        {
            using (TcpClient client = new TcpClient())
            {
                client.Connect("127.0.0.1", port);
                using (NetworkStream ns = client.GetStream())
                {
                    ns.ReadTimeout = 3000;
                    ns.WriteTimeout = 3000;
                    string req =
                        "GET /api/status HTTP/1.1\r\n" +
                        "Host: 127.0.0.1:" + port.ToString() + "\r\n" +
                        "X-Auth-Token: " + token + "\r\n" +
                        "Connection: close\r\n\r\n";
                    byte[] reqBytes = Encoding.ASCII.GetBytes(req);
                    ns.Write(reqBytes, 0, reqBytes.Length);
                    ns.Flush();

                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[4096];
                        int n;
                        while ((n = ns.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, n);
                        }
                        string resp = Encoding.UTF8.GetString(ms.ToArray());
                        return resp.StartsWith("HTTP/1.1 200 OK", StringComparison.Ordinal)
                            && resp.IndexOf("\"monitoringEnabled\"", StringComparison.Ordinal) >= 0;
                    }
                }
            }
        }

        private static string ResolveProjectRoot()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (File.Exists(Path.Combine(baseDir, "core", "rules.json")))
            {
                return baseDir;
            }
            DirectoryInfo parent = Directory.GetParent(baseDir.TrimEnd('\\', '/'));
            if (parent != null && File.Exists(Path.Combine(parent.FullName, "core", "rules.json")))
            {
                return parent.FullName;
            }
            return string.Empty;
        }

        private static void EnableDpiAwareness()
        {
            try
            {
                NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            }
            catch
            {
                try { NativeMethods.SetProcessDPIAware(); } catch { }
            }
        }
    }
}
