using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SailwindVirtualCrew.UI
{
    /// <summary>What a conversation shows in its <see cref="ConversationWindow"/>; the dialog that holds it implements it.</summary>
    internal interface IConversationView
    {
        /// <summary>The header: who speaks and which conversation ("Ana, the Navigator · Island Log").</summary>
        string Title { get; }
        /// <summary>Changes whenever the conversation moves on (another question, another list); rebuilds the widgets.</summary>
        int Shape { get; }
        float Width { get; }
        /// <summary>True to sit in the middle of the screen (a big picture) rather than low, under the speaker.</summary>
        bool Centered { get; }
        /// <summary>The keys, in the footer.</summary>
        string Help { get; }
        void Build(ConversationWindow window, KitPanel body);
        /// <summary>Every frame while shown: the keyboard's choice, values that change.</summary>
        void Refresh(ConversationWindow window);
        /// <summary>The header's close box: leave the conversation.</summary>
        void CloseClicked();
    }

    /// <summary>
    /// A conversation with a crewman (a chart, a destination, the Island Log, naming land), drawn as a kit window so it
    /// looks like the mod's other windows: the speaker in the header, the question and its answers in the body, the
    /// keys in a footer. It is placed by the conversation (low and centred, under the speaker), fits its height to
    /// what it shows, shows whatever the window layer (B) does, and is never saved. The dialog keeps the logic and
    /// the keys (<see cref="ConversationRules"/>); the wheel is the dialog's (it moves the choice), not the body's.
    /// </summary>
    internal sealed class ConversationWindow : KitWindow
    {
        internal const float OptionHeight = 30f;
        internal const int QuestionFontSize = 17;
        internal const int OptionFontSize = 16;
        private const float BottomGap = 60f;

        private static string _nextKey;
        private string _key = "Conversation";
        private IConversationView _view;
        private KitLabel _help;

        /// <summary>
        /// A conversation window for <paramref name="view"/>, on its own object under <paramref name="owner"/> (not
        /// the host's, whose windows the launcher lists and the save keeps).
        /// </summary>
        internal static ConversationWindow Create(Component owner, string key, IConversationView view)
        {
            var go = new GameObject("VC_" + key);
            go.transform.SetParent(owner.transform, false);
            _nextKey = key;
            var window = go.AddComponent<ConversationWindow>();
            window._view = view;
            return window;
        }

        protected override void Awake()
        {
            if (_nextKey != null)
            {
                _key = _nextKey;
                _nextKey = null;
            }
            base.Awake();
        }

        public override string WindowKey => _key;
        protected override string Title => _view?.Title ?? "";
        protected override Rect DefaultRect => new Rect(0f, 0f, _view?.Width ?? 520f, 160f);
        protected override int StructureVersion => _view?.Shape ?? 0;
        protected override float RefreshSeconds => 0f;
        protected override KitResize Resizable => KitResize.None;
        protected override bool OnWindowLayer => false;
        protected override float ScrollSensitivity => 0f;
        protected override bool FitHeightToContent => true;
        protected override float MaxHeight => Screen.height * (_view != null && _view.Centered ? 0.92f : 0.7f);
        protected override float MinHeight => 60f;
        protected override float MinWidth => 240f;
        protected override float FooterHeight => 34f;

        protected override Vector2? FixedPosition(Vector2 size) => new Vector2(
            (Screen.width - size.x) * 0.5f,
            _view != null && _view.Centered ? (Screen.height - size.y) * 0.5f : Screen.height - size.y - BottomGap);

        protected override void OnCloseClicked() => _view?.CloseClicked();

        protected override void BuildFooter(KitPanel footer) =>
            _help = footer.Label("", KitTextStyle.Small, TextAnchor.UpperCenter);

        protected override void Build(KitPanel body) => _view?.Build(this, body);

        protected override void Refresh()
        {
            // A clicked button stays selected, and Enter or Space would click it again under the dialog's own keys.
            var events = EventSystem.current;
            var selected = events != null ? events.currentSelectedGameObject : null;
            if (selected != null && selected.GetComponent<Button>() != null)
                events.SetSelectedGameObject(null);
            _help?.Set(_view?.Help);
            _view?.Refresh(this);
        }

        /// <summary>Shows the conversation as it is now (rebuilt).</summary>
        internal void Show()
        {
            if (!IsVisible)
                CrewSpeech.NewTitle();
            RequestRebuild();
            if (!IsVisible)
                SetVisible(true);
        }

        internal void Hide()
        {
            if (IsVisible)
                SetVisible(false);
        }

        // ------------------------------------------------------------------ for the views

        /// <summary>What the speaker asks or says, in plain text on the window.</summary>
        internal KitLabel Question(KitPanel body, string text)
        {
            var label = body.Label(text, KitTextStyle.Plain, TextAnchor.UpperLeft);
            label.Text.fontSize = QuestionFontSize;
            return label;
        }

        /// <summary>A heading band (what the conversation is about now: an island).</summary>
        internal KitLabel Subject(KitPanel body, string text) => body.Label(text, KitTextStyle.Body);

        /// <summary>The answers, one button each; <paramref name="answer"/> gets the index clicked.</summary>
        internal List<KitButton> Options(KitPanel body, IList<string> options, Action<int> answer)
        {
            var buttons = new List<KitButton>(options.Count);
            for (int i = 0; i < options.Count; i++)
            {
                int index = i;
                buttons.Add(Option(body, options[i], () => answer(index)));
            }
            return buttons;
        }

        /// <summary>One answer button, a little larger than a window's.</summary>
        internal KitButton Option(KitPanel panel, string text, Action onClick)
        {
            var button = panel.Button(text, onClick);
            button.Text.fontSize = OptionFontSize;
            button.Go.GetComponent<LayoutElement>().minHeight = OptionHeight;
            return button;
        }

        /// <summary>Marks the keyboard's choice (the theme's selected colour) and scrolls it into view.</summary>
        internal void Choose(IList<KitButton> buttons, int choice)
        {
            if (buttons == null)
                return;
            for (int i = 0; i < buttons.Count; i++)
                buttons[i].Selected = i == choice;
            if (choice >= 0 && choice < buttons.Count)
                ScrollIntoView(buttons[choice].Rect);
        }

        /// <summary>Scrolls the body so a widget is in view.</summary>
        internal void Reveal(KitElement element)
        {
            if (element != null)
                ScrollIntoView(element.Rect);
        }

        /// <summary>A text field; while it has focus the mod's hotkeys stay quiet.</summary>
        internal KitField TextField(KitPanel panel, string text, Action<string> changed, string placeholder = null) => Field(panel, text, changed, placeholder);
    }
}
