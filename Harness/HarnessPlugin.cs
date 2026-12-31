using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Dev-only validation harness for Virtual Crew (docs/ValidationTooling.md).
    /// Inert unless the game is launched with -vcHarness (normally by tools/harness/vc-harness.mjs).
    /// </summary>
    [BepInPlugin(PLUGIN_ID, PLUGIN_NAME, PLUGIN_VERSION)]
    public class HarnessPlugin : BaseUnityPlugin
    {
        public const string PLUGIN_ID = "com.zorkinian.virtualcrew.harness";
        public const string PLUGIN_NAME = "VirtualCrew Harness";
        public const string PLUGIN_VERSION = "0.1.0";

        internal static HarnessPlugin Instance { get; private set; }
        internal static HarnessOptions Options { get; private set; }
        internal static LogCapture Logs { get; private set; }
        internal static float SmoothedFps { get; private set; }
        internal static ManualLogSource Log => Instance.Logger;

        private ControlServer _server;
        private Harmony _harmony;
        private bool _active;
        private bool _sandboxVerified;
        private float _focusGuardUntil;
        private int _quitInFrames = -1;

        private void Awake()
        {
            Instance = this;
            try
            {
                Options = HarnessOptions.FromCommandLine();
            }
            catch (Exception e)
            {
                Logger.LogFatal(e.Message);
                Application.Quit();
                return;
            }

            if (!Options.Enabled)
            {
                Logger.LogInfo("Inactive (game not launched with -vcHarness).");
                enabled = false;
                return;
            }

            _active = true;
            Logs = new LogCapture();
            BepInEx.Logging.Logger.Listeners.Add(Logs);

            _harmony = new Harmony(PLUGIN_ID);
            try
            {
                SandboxRedirect.Apply(_harmony, Options.SandboxDir, Logger);
            }
            catch (Exception e)
            {
                Logger.LogFatal("Could not redirect persistentDataPath (" + e + "). Quitting to protect the real save folder.");
                Application.Quit();
                return;
            }
            if (!SandboxRedirect.VerifyOrAbort(Logger)) return;

            // The game applies its saved resolution (often borderless fullscreen) from Settings; keep the
            // harness window small and windowed instead. An interactive session keeps the player's settings.
            if (!Options.Interactive)
            {
                _harmony.Patch(AccessTools.Method(typeof(Settings), nameof(Settings.ApplyCurrentResolution)),
                    prefix: new HarmonyMethod(typeof(HarnessPlugin), nameof(ApplyResolutionPrefix)));
                ApplyHarnessResolution();
            }
            WorldControl.Apply(_harmony);
            VirtualInput.Apply(_harmony);

            Application.runInBackground = true;
            if (Options.TargetFps > 0)
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = Options.TargetFps;
            }
            if (Options.Mute) AudioListener.volume = 0f;

            if (!Options.Interactive)
            {
                _focusGuardUntil = Time.realtimeSinceStartup + 90f;
                GuardWindow();
            }

            _server = new ControlServer(Options.Port, Logger);
            _server.Start();
            Logger.LogInfo("Harness active. sandbox='" + Options.SandboxDir + "' output='" + Options.OutputDir + "' window="
                + (Options.Interactive ? "interactive" : Options.WindowMode));
        }

        private void Start()
        {
            if (!_active) return;
            if (!Options.Interactive) ApplyHarnessResolution();
            if (!Options.Interactive && !Options.ModUpdater) SwitchOffModUpdater();
            SandboxRedirect.FixUpCachedPaths(Logger);
            _sandboxVerified = SandboxRedirect.VerifyOrAbort(Logger);
        }

        // The Mod Update Checker scans, asks GitHub and opens its window from a coroutine that its Start begins and that
        // waits a frame first. All plugins are awake by our Start, so this stops it whichever Start comes first.
        private void SwitchOffModUpdater()
        {
            if (!Chainloader.PluginInfos.TryGetValue("sailwind.modupdater", out var info) || !info.Instance) return;
            info.Instance.StopAllCoroutines();
            info.Instance.enabled = false;
            Logger.LogInfo("Mod Update Checker switched off for this launch (-vcHarnessModUpdater keeps it).");
        }

        // From 1.0.3 the game sets the volume itself every frame. Found by name: older versions do not have it.
        private static void Mute()
        {
            AudioListener.volume = 0f;
            var master = AccessTools.TypeByName("AudioVolumeMaster");
            var one = master != null ? AccessTools.Field(master, "instance").GetValue(null) as MonoBehaviour : null;
            if (one) one.enabled = false;
        }

        private void Update()
        {
            if (!_active) return;
            LogCapture.CurrentFrame = Time.frameCount;
            float dt = Time.unscaledDeltaTime;
            if (dt > 0f) SmoothedFps = SmoothedFps <= 0f ? 1f / dt : Mathf.Lerp(SmoothedFps, 1f / dt, 0.05f);

            // Unity re-asserts some settings during startup; keep them pinned.
            if (Options.Mute && AudioListener.volume != 0f) Mute();
            if (Options.TargetFps > 0 && Application.targetFrameRate != Options.TargetFps) Application.targetFrameRate = Options.TargetFps;

            if (Time.realtimeSinceStartup < _focusGuardUntil) GuardWindow();

            if (_quitInFrames >= 0 && _quitInFrames-- == 0)
            {
                Logger.LogInfo("Quitting on harness request.");
                Application.Quit();
            }

            if (!_sandboxVerified) return;
            ControlServer.PendingRequest req;
            while ((req = _server.Dequeue()) != null)
                StartCoroutine(Run(req));
        }

        private void GuardWindow()
        {
            try
            {
                WindowGuard.GiveBackFocus(Options.RestoreFocusHwnd);
                if (WindowGuard.FindGameWindow() != IntPtr.Zero && (WindowGuard.Mode != Options.WindowMode || WindowGuard.IsForeground()))
                    WindowGuard.Apply(Options.WindowMode);
            }
            catch (Exception e)
            {
                Logger.LogWarning("Window guard failed: " + e.Message);
                _focusGuardUntil = 0f;
            }
        }

        internal void QuitSoon() => _quitInFrames = 2;

        private static bool ApplyResolutionPrefix()
        {
            ApplyHarnessResolution();
            return false;
        }

        private static void ApplyHarnessResolution()
        {
            if (Screen.width == Options.Width && Screen.height == Options.Height && Screen.fullScreenMode == FullScreenMode.Windowed) return;
            Screen.SetResolution(Options.Width, Options.Height, FullScreenMode.Windowed);
            Instance.Logger.LogInfo("Pinned harness resolution to " + Options.Width + "x" + Options.Height + " windowed.");
        }

        /// <summary>
        /// A game started with a hidden window stalls in the graphics driver for up to 20 ms a frame until its window
        /// changes size (docs/Performance.md). Two pixels less and back does it.
        /// </summary>
        internal IEnumerator RenewWindow()
        {
            if (Options.Interactive) yield break;
            Screen.SetResolution(Options.Width, Options.Height - 2, FullScreenMode.Windowed);
            for (int i = 0; i < 5; i++) yield return null;
            Screen.SetResolution(Options.Width, Options.Height, FullScreenMode.Windowed);
            for (int i = 0; i < 5; i++) yield return null;
        }

        private IEnumerator Run(ControlServer.PendingRequest req)
        {
            var reply = new Reply();
            CommandHandler handler;
            if (!Commands.All.TryGetValue(req.Cmd ?? "", out handler))
            {
                reply.Error = "unknown command '" + req.Cmd + "' (try 'help')";
            }
            else
            {
                IEnumerator routine = null;
                try { routine = handler(new Args(req.Args), reply); }
                catch (Exception e) { reply.Error = e.GetType().Name + ": " + e.Message; }

                // Nested IEnumerators (eval coroutines, game coroutines returned by 'call') are run inline
                // so their exceptions land in the reply instead of Unity's log.
                var stack = new Stack<IEnumerator>();
                if (routine != null) stack.Push(routine);
                while (stack.Count > 0 && !req.Abandoned)
                {
                    object current;
                    try
                    {
                        if (!stack.Peek().MoveNext()) { stack.Pop(); continue; }
                        current = stack.Peek().Current;
                    }
                    catch (Exception e)
                    {
                        Exception inner = e is System.Reflection.TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                        reply.Error = inner.GetType().Name + ": " + inner.Message;
                        Logger.LogWarning("Command '" + req.Cmd + "' threw: " + inner);
                        break;
                    }
                    if (current is IEnumerator nested) { stack.Push(nested); continue; }
                    yield return current;
                }
            }

            string json;
            try
            {
                json = MiniJson.Write(reply.Error != null
                    ? new Dictionary<string, object> { { "ok", false }, { "error", reply.Error } }
                    : new Dictionary<string, object> { { "ok", true }, { "result", reply.Result } });
            }
            catch (Exception e)
            {
                json = MiniJson.Write(new Dictionary<string, object> { { "ok", false }, { "error", "could not serialize result: " + e.Message } });
            }
            req.Complete(json);
        }

        private void OnDestroy()
        {
            if (!_active) return;
            _server?.Stop();
            if (Logs != null) BepInEx.Logging.Logger.Listeners.Remove(Logs);
        }
    }
}
