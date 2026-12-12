using UnityEngine;

namespace SailwindVirtualCrew
{
    public class PilotController
    {
        public float? TargetHeading { get; private set; }

        public float Kp = 0.1f;
        public float Ki = 0.0f;
        public float Kd = 0.05f;

        // Temporary multipliers on Kp and Kd (a drowsy pilot jolted awake over-corrects); 1 = normal steering.
        public float GainScaleP = 1f;
        public float GainScaleD = 1f;

        private float integral  = 0f;
        private float lastError = 0f;
        private bool  hasLastError = false;
        private float oppositeHeadingSign = 0f;
        public  float Output    { get; private set; }

        // 10 s of history at one sample per 0.1 s = 100 slots.
        public const int   MaxSamples     = 100;
        public const float SampleInterval = 0.1f;

        // Sternway: going astern the rudder's turning moment reverses (Rudder.FixedUpdate flips its torque with the
        // sign of shipForwardVelocity), so the pilot puts the wheel the other way. The band keeps the helm from
        // flipping back and forth while the ship hangs dead in the water.
        public const float AsternEnterSpeed   = -0.1f;
        public const float AsternReleaseSpeed =  0.1f;

        /// <summary>True while the ship makes sternway and the pilot steers with the wheel reversed.</summary>
        public bool Astern { get; private set; }

        /// <summary>
        /// Feeds the ship's speed through the water along her bow (m/s, negative = going astern). Returns true when
        /// this changes <see cref="Astern"/>.
        /// </summary>
        public bool UpdateSternway(float forwardSpeed)
        {
            bool astern = Astern ? forwardSpeed < AsternReleaseSpeed : forwardSpeed < AsternEnterSpeed;
            if (astern == Astern) return false;
            Astern = astern;
            return true;
        }

        private const float OppositeHeadingEnterDeg   = 179f;
        private const float OppositeHeadingReleaseDeg = 170f;

        private float sampleTimer = 0f;

        public readonly float[] GoalHistory    = new float[MaxSamples];
        public readonly float[] CurrentHistory = new float[MaxSamples];
        public readonly float[] OutputHistory  = new float[MaxSamples];

        public int SampleCount { get; private set; }
        public int SampleHead  { get; private set; }

        public void SetTarget(float heading)
        {
            TargetHeading = Normalize(heading);
            integral      = 0f;
            lastError     = 0f;
            ResetDerivativeHistory();
        }

        public void UpdateTarget(float heading)
        {
            float target = Normalize(heading);
            if (TargetHeading.HasValue && Mathf.Abs(Mathf.DeltaAngle(TargetHeading.Value, target)) > 5f)
                ResetDerivativeHistory();
            TargetHeading = target;
        }

        public void ClearTarget()
        {
            TargetHeading = null;
            Output        = 0f;
            integral      = 0f;
            lastError     = 0f;
            ResetDerivativeHistory();
        }

        public void AdjustTarget(float delta)
        {
            if (TargetHeading == null) return;
            TargetHeading = Normalize(TargetHeading.Value + delta);
            if (Mathf.Abs(delta) > 5f)
                ResetDerivativeHistory();
        }

        // Call every frame. Positive output = steer port (Sailwind wheel convention) when going ahead; reversed astern.
        // headingRate (deg/s, positive = heading increasing), when given, replaces the differenced derivative.
        public float Tick(float currentHeading, float deltaTime, float? headingRate = null)
        {
            if (TargetHeading == null) { Output = 0f; return 0f; }

            float current = Normalize(currentHeading);
            // Mathf.DeltaAngle(target, current) = shortest path from target to current.
            // Positive = current is clockwise of target → steer port to correct.
            float error = Mathf.DeltaAngle(TargetHeading.Value, current);
            error = StabilizeOppositeHeadingError(error);

            integral  += error * deltaTime;
            float deriv = headingRate ?? (hasLastError && deltaTime > 0f ? (error - lastError) / deltaTime : 0f);
            lastError   = error;
            hasLastError = true;

            Output = Kp * GainScaleP * error + Ki * integral + Kd * GainScaleD * deriv;
            // Astern the same wheel turns her the other way, so the whole correction is reversed.
            if (Astern) Output = -Output;

            sampleTimer += deltaTime;
            if (sampleTimer >= SampleInterval)
            {
                sampleTimer -= SampleInterval;
                GoalHistory   [SampleHead] = TargetHeading.Value;
                CurrentHistory[SampleHead] = current;
                OutputHistory [SampleHead] = Output;
                SampleHead = (SampleHead + 1) % MaxSamples;
                if (SampleCount < MaxSamples) SampleCount++;
            }

            return Output;
        }

        // Wraps any heading to [0, 360).
        public static float Normalize(float h)
        {
            h %= 360f;
            return h < 0f ? h + 360f : h;
        }

        private float StabilizeOppositeHeadingError(float error)
        {
            float absError = Mathf.Abs(error);
            if (absError >= OppositeHeadingEnterDeg)
            {
                if (oppositeHeadingSign == 0f)
                {
                    oppositeHeadingSign = hasLastError ? Mathf.Sign(lastError) : Mathf.Sign(error);
                    if (oppositeHeadingSign == 0f)
                        oppositeHeadingSign = 1f;
                }

                return absError * oppositeHeadingSign;
            }

            if (oppositeHeadingSign == 0f)
                return error;

            if (absError <= OppositeHeadingReleaseDeg)
            {
                oppositeHeadingSign = 0f;
                return error;
            }

            return absError * oppositeHeadingSign;
        }

        private void ResetDerivativeHistory()
        {
            hasLastError = false;
            oppositeHeadingSign = 0f;
        }
    }
}
