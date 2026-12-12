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

        private static object owner;
        private static float previousTimeScale = 1f;
        private static float previousFixedDeltaTime = 0.02222f;

        internal static bool IsActive => owner != null;

        internal static bool Begin(object newOwner)
        {
            if (newOwner == null || IsActive)
                return false;

            owner = newOwner;
            previousTimeScale = Time.timeScale;
            previousFixedDeltaTime = Time.fixedDeltaTime;
            Time.timeScale = WaitTimeScale;
            Time.fixedDeltaTime = previousFixedDeltaTime * WaitFixedDeltaMultiplier;
            return true;
        }

        internal static bool IsOwner(object candidate)
        {
            return owner != null && ReferenceEquals(owner, candidate);
        }

        internal static void End(object candidate)
        {
            if (!IsOwner(candidate))
                return;

            RestoreTime();
            owner = null;
        }

        /// <summary>Restores time scale and physics step if a wait is running (mod teardown).</summary>
        internal static void ForceEnd()
        {
            if (owner == null)
                return;
            RestoreTime();
            owner = null;
        }

        internal static void Interrupt(string reason)
        {
            if (GameState.sleeping && Sleep.instance != null)
                Sleep.instance.WakeUp();

            if (owner != null)
            {
                RestoreTime();
                owner = null;
            }

            if (!string.IsNullOrEmpty(reason))
                CrewDebugLog.Debug("PlayerWait", "Interrupted waiting state: " + reason);
        }

        internal static void Tick()
        {
            if (owner == null)
                return;

            if (HasMotionInput())
                Interrupt("player motion");
            else if (IsShipFlooding())
                Interrupt("ship taking on water");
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

        private static void RestoreTime()
        {
            Time.timeScale = previousTimeScale;
            Time.fixedDeltaTime = previousFixedDeltaTime;
        }
    }
}
