using System;
using System.Globalization;
using System.IO;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Harness settings, read from the game's command line. The harness does nothing at all unless
    /// <c>-vcHarness</c> is present, so a normal Steam launch with the DLL installed is unaffected.
    /// </summary>
    internal sealed class HarnessOptions
    {
        public const int DefaultPort = 47811;

        public bool Enabled;
        public int Port = DefaultPort;
        public string SandboxDir;
        public string OutputDir;
        public long RestoreFocusHwnd;
        public string CscPath;
        /// <summary>The repository root, for reading checked-in data such as performance baselines.</summary>
        public string RepoDir;
        public string WindowMode = "minimized";
        public int TargetFps = 30;
        public bool Mute = true;
        public int Width = 1280;
        public int Height = 720;
        /// <summary>
        /// A person is playing (vc-harness play): keep the game's own resolution and window, never guard focus.
        /// The control server, sandbox redirect and log capture still run so Claude can inspect the session.
        /// </summary>
        public bool Interactive;
        /// <summary>
        /// Let the Mod Update Checker run. Off by default: its window opens at startup and covers screenshots. An
        /// interactive session always keeps it.
        /// </summary>
        public bool ModUpdater;

        public static HarnessOptions FromCommandLine()
        {
            return Parse(Environment.GetCommandLineArgs());
        }

        public static HarnessOptions Parse(string[] args)
        {
            var o = new HarnessOptions();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string next = i + 1 < args.Length ? args[i + 1] : null;
                switch (a.ToLowerInvariant())
                {
                    case "-vcharness": o.Enabled = true; break;
                    case "-vcharnessport": o.Port = ParseInt(next, o.Port); i++; break;
                    case "-vcharnesssandbox": o.SandboxDir = next; i++; break;
                    case "-vcharnessoutput": o.OutputDir = next; i++; break;
                    case "-vcharnesscsc": o.CscPath = next; i++; break;
                    case "-vcharnessrepo": o.RepoDir = next; i++; break;
                    case "-vcharnessrestorefocus": o.RestoreFocusHwnd = ParseLong(next, 0); i++; break;
                    case "-vcharnesswindow": o.WindowMode = (next ?? o.WindowMode).ToLowerInvariant(); i++; break;
                    case "-vcharnessfps": o.TargetFps = ParseInt(next, o.TargetFps); i++; break;
                    case "-vcharnessinteractive": o.Interactive = true; break;
                    case "-vcharnessmodupdater": o.ModUpdater = true; break;
                    case "-vcharnessmute": o.Mute = next != "0" && !string.Equals(next, "false", StringComparison.OrdinalIgnoreCase); i++; break;
                    // Unity's own window flags; the game re-applies its saved resolution, so the harness re-pins these.
                    case "-screen-width": o.Width = ParseInt(next, o.Width); i++; break;
                    case "-screen-height": o.Height = ParseInt(next, o.Height); i++; break;
                }
            }

            if (o.Enabled)
            {
                if (string.IsNullOrEmpty(o.SandboxDir))
                    throw new InvalidOperationException("-vcHarness requires -vcHarnessSandbox <dir>; refusing to run against the real save folder.");
                o.SandboxDir = Path.GetFullPath(o.SandboxDir);
                if (string.IsNullOrEmpty(o.OutputDir))
                    o.OutputDir = Path.Combine(o.SandboxDir, "output");
                o.OutputDir = Path.GetFullPath(o.OutputDir);
            }
            return o;
        }

        private static int ParseInt(string s, int fallback)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        private static long ParseLong(string s, long fallback)
        {
            long v;
            return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }
    }
}
