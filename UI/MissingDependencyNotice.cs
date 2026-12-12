using BepInEx.Bootstrap;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Shown instead of the mod when ModSaveBackups is missing: Virtual Crew stores its save through it, so without
    /// it the crew would be lost on every load. The plugin patches nothing and starts no runtime; this window tells
    /// the player why, with the link to get ModSaveBackups, until they dismiss it.
    /// </summary>
    internal class MissingDependencyNotice : MonoBehaviour
    {
        // The GUID changed between releases (1.1.x: raddude82, 1.2.x: raddude); both order the load.
        internal const string ModSaveBackupsGuid = "com.raddude.modsavebackups";
        internal const string ModSaveBackupsLegacyGuid = "com.raddude82.modsavebackups";
        private const string ModSaveBackupsName = "ModSaveBackups";
        internal const string ModSaveBackupsUrl = "https://github.com/bryon82/ModSaveBackups";

        private const int WindowId = 0x56430D01;
        private const float Width = 520f;
        private const float Height = 175f;

        private Rect _rect;
        private string _url = ModSaveBackupsUrl;
        private bool _copied;
        private GUIStyle _body;

        /// <summary>
        /// Whether BepInEx loaded ModSaveBackups: by either known GUID, or by plugin name in case the GUID changes
        /// again. Touches no ModSaveBackups type, so it is safe when the assembly is absent.
        /// </summary>
        internal static bool ModSaveBackupsPresent()
        {
            var plugins = Chainloader.PluginInfos;
            if (plugins.ContainsKey(ModSaveBackupsGuid) || plugins.ContainsKey(ModSaveBackupsLegacyGuid))
                return true;
            foreach (var info in plugins.Values)
                if (info?.Metadata != null && info.Metadata.Name == ModSaveBackupsName)
                    return true;
            return false;
        }

        private void Awake()
        {
            _rect = new Rect((Screen.width - Width) / 2f, (Screen.height - Height) / 2f, Width, Height);
        }

        private void OnGUI()
        {
            if (_body == null)
                _body = new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = 14 };
            GUI.depth = -1000;
            _rect = GUILayout.Window(WindowId, _rect, DrawWindow, "Virtual Crew is disabled");
            // Other mods open windows at the start menu too (the update checker); keep this one readable above them.
            GUI.BringWindowToFront(WindowId);
        }

        private void DrawWindow(int id)
        {
            // The default window skin is see-through; back the text so whatever is behind cannot show through it.
            // Below the title bar, which keeps its own style.
            var backdrop = new Rect(2, 20, _rect.width - 4, _rect.height - 22);
            Color previous = GUI.color;
            GUI.color = new Color(0.12f, 0.12f, 0.12f, 1f);
            GUI.DrawTexture(backdrop, Texture2D.whiteTexture);
            GUI.color = previous;

            GUILayout.Space(6);
            GUILayout.Label(
                "Virtual Crew needs the ModSaveBackups mod to save your crew, and it is not installed. "
                + "To keep your game safe, Virtual Crew has turned itself off for this session.\n\n"
                + "Install ModSaveBackups, then restart the game:", _body);

            // A text field, so the link can be selected and copied; edits are put back each frame.
            GUILayout.TextField(_url);
            _url = ModSaveBackupsUrl;

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open link"))
                Application.OpenURL(ModSaveBackupsUrl);
            if (GUILayout.Button(_copied ? "Copied" : "Copy link"))
            {
                GUIUtility.systemCopyBuffer = ModSaveBackupsUrl;
                _copied = true;
            }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Dismiss", GUILayout.Width(100)))
                Destroy(this);
            GUILayout.EndHorizontal();

            GUI.DragWindow();
        }
    }
}
