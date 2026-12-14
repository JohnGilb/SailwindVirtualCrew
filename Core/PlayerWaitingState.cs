using UnityEngine;

namespace SailwindVirtualCrew
{
    internal static class PlayerWaitingState
    {
        // Half the game's sleep rate (16x, 10x step): the 0.22 s physics step at 16x made the boat misbehave.
        // Halving the step multiplier too keeps the same physics steps per real second (16/10 = 8/5).
        private const float WaitTimeScale = 8f;
        private const float WaitFixedDeltaMultiplier = 5f;
        private const float MaxWaterLevel = 0.1f;

        // Fraction of incoming water that still reaches the hull while waiting (see WaitingWaterIntakePatches).
        internal const float WaterIntakeMultiplier = 0.1f;

        // Real seconds at normal speed after the game's menu closes before the wait speeds time up again: the boat gets
        // its velocity back and the water heights catch up in the first moments, which the long step can't absorb.
        private const float ResumeSettleSeconds = 2f;

        private static object owner;
        private static bool suspended;
        private static float settleLeft;
        private static bool wakePending;
        private static float previousTimeScale = 1f;
        private static float previousFixedDeltaTime = 0.02222f;

        internal static bool IsActive => owner != null;

        internal static bool Begin(object newOwner)
        {
            if (newOwner == null || IsActive)
                return false;

            owner = newOwner;
            previousFixedDeltaTime = Time.fixedDeltaTime;
            if (PlayClock.Paused)
            {
                // The menu is open: it owns the time scale, so speed up only after it closes.
                previousTimeScale = 1f;
                suspended = true;
                settleLeft = ResumeSettleSeconds;
                return true;
            }
            previousTimeScale = Time.timeScale;
            SpeedUp();
            return true;
        }

        /// <summary>
        /// The game's menu is about to pause: back to normal time and physics step first, so the menu remembers (and
        /// later restores) the normal speed whatever happens to the wait meanwhile. <see cref="Tick"/> resumes the wait.
        /// </summary>
        internal static void SuspendForMenu()
        {
            if (owner == null)
                return;
            if (!suspended)
                RestoreTime();
            suspended = true;
            settleLeft = ResumeSettleSeconds;
        }

        internal static bool IsOwner(object candidate)
        {
            return owner != null && ReferenceEquals(owner, candidate);
        }

        internal static void End(object candidate)
        {
            if (IsOwner(candidate))
                Release();
        }

        /// <summary>Restores time scale and physics step if a wait is running (mod teardown).</summary>
        internal static void ForceEnd()
        {
            wakePending = false;
            if (owner != null)
                Release();
        }

        internal static void Interrupt(string reason)
        {
            wakePending |= GameState.sleeping;
            TryWake();

            if (owner != null)
                Release();

            if (!string.IsNullOrEmpty(reason))
                CrewDebugLog.Debug("PlayerWait", "Interrupted waiting state: " + reason);
        }

        internal static void Tick()
        {
            // Keys pressed in the menu are not the player getting up.
            if (PlayClock.Paused)
                return;

            TryWake();

            if (owner == null)
                return;

            if (HasMotionInput())
                Interrupt("player motion");
            else if (IsShipFlooding())
                Interrupt("ship taking on water");
            else if (GameState.recovering)
                Release(); // chosen in the menu; the recovery runs its own time
            else if (suspended)
            {
                settleLeft -= Time.unscaledDeltaTime;
                if (settleLeft > 0f)
                    return;
                suspended = false;
                SpeedUp();
            }
        }

        // Wakes the player if something asked for it, as soon as they can be woken. Not behind the game's menu: waking sets
        // the time scale, which would run the game behind it. And not until their eyes have closed: the game refuses
        // while they are still falling asleep (3 s), so a call that came then would be slept through.
        private static void TryWake()
        {
            if (!wakePending || PlayClock.Paused)
                return;
            if (GameState.sleeping && Sleep.instance != null)
            {
                if (!GameState.eyesFullyClosed)
                    return;
                Sleep.instance.WakeUp();
            }
            wakePending = false;
        }

        private static bool IsShipFlooding()
        {
            var topBoat = CrewBoatContextResolver.GetActiveTopBoat();
            var damage = topBoat ? topBoat.GetComponent<BoatDamage>() : null;
            return damage != null && damage.waterLevel > MaxWaterLevel;
        }

        internal static bool HasMotionInput()
        {
            return Input.GetKey(KeyCode.W)
                || Input.GetKey(KeyCode.A)
                || Input.GetKey(KeyCode.S)
                || Input.GetKey(KeyCode.D)
                || Input.GetKey(KeyCode.Space);
        }

        private static void Release()
        {
            // While suspended the time is already normal, or the menu's.
            if (!suspended)
                RestoreTime();
            suspended = false;
            owner = null;
        }

        private static void SpeedUp()
        {
            Time.timeScale = WaitTimeScale;
            Time.fixedDeltaTime = previousFixedDeltaTime * WaitFixedDeltaMultiplier;
        }

        private static void RestoreTime()
        {
            if (!PlayClock.Paused)
                Time.timeScale = previousTimeScale;
            Time.fixedDeltaTime = previousFixedDeltaTime;
        }
    }
}
