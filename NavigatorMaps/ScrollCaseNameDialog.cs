using BepInEx.Configuration;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Naming a scroll case (docs/NavigatorMaps.md 13.2): looking at one with empty hands offers the Rename key (U), which
    /// opens a text field. No crewman is needed. The look text and key are in Patches/ScrollCasePatches.cs.
    /// </summary>
    internal sealed class ScrollCaseNameDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "ScrollCase";
        private const string InputContext = "ScrollCaseNameDialog";

        private static ScrollCaseNameDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._open;

        private bool _open, _leaveNext, _focusField;
        private ScrollCaseItem _case;
        private string _typed = "";
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private KitField _field;
        private int _shape;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, InputContext, this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        private static KeyboardShortcut Key => Plugin.RenameScrollCaseKey != null ? Plugin.RenameScrollCaseKey.Value : new KeyboardShortcut(KeyCode.U);
        /// <summary>The key to show in the hint, or null when it is unbound.</summary>
        internal static string KeyName => Key.MainKey == KeyCode.None ? null : Key.MainKey.ToString();
        internal static bool KeyDown => Key.MainKey != KeyCode.None && Key.IsDown();

        internal static bool OpenFor(ScrollCaseItem box) => _instance != null && _instance.Open(box);

        private bool Open(ScrollCaseItem box)
        {
            if (!box || box.Record == null || _open || !ConversationRules.CanOffer(VirtualCrewManager.Instance))
                return false;
            _case = box;
            _typed = ScrollCaseRules.CaseName(box.Record);
            _open = true;
            _leaveNext = false;
            _controls.Take();
            TextInputHotkeySuppressor.SetActive(InputContext, true);
            _shape++;
            _window.Show();
            return true;
        }

        private void Update()
        {
            if (!_open)
                return;
            if (_leaveNext || ConversationRules.MustEnd || ConversationRules.Leaving || !_case || _case.Record == null)
            {
                Close();
                return;
            }
            bool typing = _field != null && _field.IsFocused;
            if (_field != null) _typed = _field.Text;
            if (ConversationRules.Answering(typing: true))
                Record();
            else if (ConversationRules.GoingBack(typing))
                _leaveNext = true; // not now: with the controls back, the same click would open the case
        }

        private void Record()
        {
            if (_case && _case.Record != null)
                _case.Rename(_typed);
            Close();
        }

        private void Close()
        {
            _controls.GiveBack();
            TextInputHotkeySuppressor.SetActive(InputContext, false);
            TextInputHotkeySuppressor.SetTyping(InputContext, false);
            _open = false;
            _case = null;
            _field = null;
            if (_window) _window.Hide();
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => "Scroll Case";
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 540f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => "Type any name · Enter to keep it · leave it empty for \"" + ScrollCaseRules.DefaultName + "\" · right-click or Esc to cancel";

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _field = null;
            if (!_open)
                return;
            window.Question(body, "Name this scroll case:");
            _field = window.TextField(body, _typed ?? "", v => _typed = v);
            _field.Input.characterLimit = IslandNames.MaxGivenNameLength * 2;
            _field.Input.textComponent.fontSize = ConversationWindow.QuestionFontSize;
            _field.Size(height: 32f);
            _focusField = true;
            var row = body.Row();
            window.Option(row, "Rename", Record);
            window.Option(row, "Cancel", Close);
        }

        void IConversationView.Refresh(ConversationWindow window)
        {
            // Focused (all of it selected, so typing replaces it) once the field is up.
            if (_focusField && _field != null && _field.Go.activeInHierarchy)
            {
                _focusField = false;
                _field.Input.Select();
                _field.Input.ActivateInputField();
            }
        }

        void IConversationView.CloseClicked() => Close();
    }
}
