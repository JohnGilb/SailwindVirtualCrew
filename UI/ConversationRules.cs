using System;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The rules every conversation with a crewman keeps (a chart, a destination, the Island Log, naming land), so
    /// they open, answer and end alike:
    /// <list type="bullet">
    /// <item>A look offers one only when nothing else has the Captain: playing, no game menu, awake, no other
    /// conversation, no text being typed (<see cref="CanOffer"/>).</item>
    /// <item>Open, it frees the cursor and holds the Captain still (<see cref="Controls"/>).</item>
    /// <item>The wheel, the arrows or W/S move the choice; Enter, Space or a click answers; Backspace or a right-click
    /// goes back a step (leaving from the first); Escape, or anything that pauses the game, leaves with a word from
    /// the crewman; a game menu taking the cursor back ends it at once (<see cref="MustEnd"/>).</item>
    /// <item>While a text field has the keys, only Enter, Escape and the right button are the conversation's.</item>
    /// </list>
    /// </summary>
    internal static class ConversationRules
    {
        internal const string ChooseHelp = "Wheel or arrows to choose · Enter or click to answer · Backspace or right-click to go back · Esc to leave";

        /// <summary>A conversation is open.</summary>
        internal static bool AnyOpen =>
            NavigatorMapDialog.IsOpen || FirstOfficerDestinationDialog.IsOpen || FirstOfficerPoliciesDialog.IsOpen
            || IslandLogDialog.IsOpen || NameIslandDialog.IsOpen || ScrollCaseNameDialog.IsOpen || StewardOrderDialog.IsOpen || StewardPoliciesDialog.IsOpen
            || QuartermasterSupplyDialog.IsOpen || QuartermasterPoliciesDialog.IsOpen
            || SupercargoPoliciesDialog.IsOpen || SupercargoTradeDialog.IsOpen || PilotPoliciesDialog.IsOpen || LookoutPoliciesDialog.IsOpen
            || NavigatorPoliciesDialog.IsOpen || HiringDialog.IsOpen || DispatchDialog.IsOpen || CrewSearchDialog.IsOpen || BedReservationDialog.IsOpen;

        /// <summary>A look at a crewman may offer a conversation now.</summary>
        internal static bool CanOffer(VirtualCrewManager mgr) =>
            mgr != null && GameState.playing && !GameState.inCursorMenu && !GameState.sleeping && !AnyOpen
            && !TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys;

        /// <summary>The conversation may begin (a key or the harness asked): nothing else has the Captain.</summary>
        internal static bool CanBegin => GameState.playing && !GameState.inCursorMenu && !AnyOpen;

        /// <summary>A game menu took the cursor back, or the game stopped: the conversation ends without a word.</summary>
        internal static bool MustEnd => Cursor.lockState == CursorLockMode.Locked || !GameState.playing;

        /// <summary>Escape, or the game paused (its menu opened): the conversation ends with a word from the crewman.</summary>
        internal static bool Leaving => Input.GetKeyDown(KeyCode.Escape) || Time.timeScale == 0f;

        /// <summary>-1 to move the choice up, 1 down, 0 to stay.</summary>
        internal static int Step(bool typing = false)
        {
            float wheel = Input.mouseScrollDelta.y;
            if (wheel > 0.01f || Input.GetKeyDown(KeyCode.UpArrow) || !typing && Input.GetKeyDown(KeyCode.W))
                return -1;
            if (wheel < -0.01f || Input.GetKeyDown(KeyCode.DownArrow) || !typing && Input.GetKeyDown(KeyCode.S))
                return 1;
            return 0;
        }

        /// <summary>Moves a choice among <paramref name="count"/> by <see cref="Step"/>, wrapping round.</summary>
        internal static int Moved(int choice, int count, bool typing = false)
        {
            if (count <= 0)
                return choice;
            int step = Step(typing);
            return step == 0 ? choice : ((choice + step) % count + count) % count;
        }

        internal static bool Answering(bool typing = false) =>
            Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || !typing && Input.GetKeyDown(KeyCode.Space);

        internal static bool GoingBack(bool typing = false) =>
            !typing && Input.GetKeyDown(KeyCode.Backspace) || Input.GetMouseButtonDown(1);

        /// <summary>The "Name, the Role · Conversation" header.</summary>
        internal static string Title(Crewman crew, string role, string conversation) =>
            (crew?.Name ?? role) + ", the " + role + (string.IsNullOrEmpty(conversation) ? "" : " · " + conversation);

        /// <summary>Frees the cursor and holds the Captain still while a conversation is open, the way the game's menus do.</summary>
        internal sealed class Controls
        {
            private readonly string _phase;
            private bool _taken;

            internal Controls(string phase) { _phase = phase; }

            internal void Take()
            {
                if (_taken)
                    return;
                _taken = true;
                MouseLook.ToggleMouseLookAndCursor(newState: false);
                Refs.SetPlayerControl(state: false);
            }

            internal void GiveBack()
            {
                if (!_taken)
                    return;
                _taken = false;
                try
                {
                    Refs.SetPlayerControl(state: true);
                    // Opened from a window with the mouse free: it stays free until the windows are hidden.
                    if (FreeMouseMode.ResumeAfterConversation())
                        return;
                    if (Cursor.lockState != CursorLockMode.Locked)
                        MouseLook.ToggleMouseLookAndCursor(newState: true);
                }
                catch (Exception e)
                {
                    CrewDebugLog.Warn(_phase, "Couldn't give the Captain the controls back: " + e.Message);
                }
            }
        }
    }
}
