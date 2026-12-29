using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Swab the decks: the deckhand roams the deck with a broom in five-second cycles, cleaning a little each cycle,
    /// until the deck is under 1% dirt (raw, see <see cref="GetDirtiness"/>). A board task (architecture step 4).
    /// </summary>
    public sealed class SwabDecksTask : CrewTask
    {
        internal const int PrioritySwabDecks = 10;
        private const float CycleDuration = 5f;
        private const float CleanAmount = 0.01f;
        private const float DoneThreshold = 0.01f;

        private readonly CleanableObject cleanable;
        private float cycleStart;
        private int _doneFrame = -1;
        private bool _done;

        public SwabDecksTask(CleanableObject cleanable)
        {
            this.cleanable = cleanable;
        }

        public override string Label => "Swab Decks";
        public override int Priority => PrioritySwabDecks;
        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;

        public override double? Progress =>
            Status == CrewTaskStatus.Working ? Mathf.Clamp01((Time.time - cycleStart) / CycleDuration) : (double?)null;

        public override bool AlreadyDone => IsDone();

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && VirtualCrewManager.IsDeckhand(c);

        // Swabbing has no fixed place, so distance doesn't discriminate.
        public override double EstimateCost(ICrewMember member) => 0;

        /// <summary>Under 1% dirt. Reading the dirt texture is not cheap, so this is worked out once per frame.</summary>
        public bool IsDone()
        {
            if (_doneFrame != Time.frameCount)
            {
                _doneFrame = Time.frameCount;
                _done = cleanable == null || GetDirtiness(cleanable) < DoneThreshold;
            }
            return _done;
        }

        protected override void OnBegin()
        {
            StartWorking();
            StartCycle();
            // Swept around the deck while walking; it goes when the task does.
            CrewNavigationCoordinator.Instance.HoldTemporaryItem(AssignedCrewman, this, CrewTemporaryItems.FindBroomPrefab(), "broom");
        }

        protected override void OnTick(double dtSeconds)
        {
            if (Status != CrewTaskStatus.Working)
                return;

            if (IsDone())
            {
                Complete();
                return;
            }

            if (Time.time < cycleStart + CycleDuration)
                return;

            ImproveCleanliness(cleanable, CleanAmount);
            _doneFrame = -1;
            if (IsDone())
                Complete();
            else
                StartCycle();
        }

        protected override void OnFinished()
        {
            // Stops the deck walk and puts the broom away, however the task ended.
            CrewNavigationCoordinator.Instance.Cancel(this);
        }

        private void StartCycle()
        {
            cycleStart = Time.time;
            CrewNavigationCoordinator.Instance.TryBeginRandomDeckMovement(this, AssignedCrewman, "swab decks");
        }

        public static CleanableObject GetCurrentShipCleanable()
        {
            var topBoat = CrewBoatContextResolver.GetActiveTopBoat();
            var saveable = topBoat ? topBoat.GetComponent<SaveableObject>() : null;
            return saveable ? saveable.GetCleanable() : null;
        }

        // More coats than any hull needs to stop getting dirtier (the medium dhow levels off by 160).
        private const int CoatsToFull = 256;
        private static readonly System.Reflection.FieldInfo DirtCoatField = AccessTools.Field(typeof(CleanableObject), "dirtCoat");
        private static readonly System.Reflection.FieldInfo CoatMaterialField = AccessTools.Field(typeof(MasterPainter), "coatMaterial");
        // The dirtiest a hull can get, by its dirt coat's instance id.
        private static readonly Dictionary<int, float> MaxDirtiness = new Dictionary<int, float>();

        /// <summary>
        /// The raw dirtiness as a share (0 to 1) of the dirtiest this hull can get. This is the figure to show: the game
        /// only dirties patches of the hull's texture, so the raw average tops out far below 1 (0.13 on the medium dhow).
        /// </summary>
        public static float ShareOfMaxDirtiness(CleanableObject cleanable, float dirtiness)
        {
            float max = GetMaxDirtiness(cleanable);
            return max > 0f ? Mathf.Clamp01(dirtiness / max) : dirtiness;
        }

        // Paints the game's daily coat on a clean scratch texture until it can't get dirtier; 0 when it can't be worked out.
        private static float GetMaxDirtiness(CleanableObject cleanable)
        {
            var coat = cleanable ? DirtCoatField?.GetValue(cleanable) as Texture : null;
            var painter = MasterPainter.instance;
            var material = painter ? CoatMaterialField?.GetValue(painter) as Material : null;
            if (!coat || !material)
                return 0f;
            if (MaxDirtiness.TryGetValue(coat.GetInstanceID(), out float max))
                return max;

            // The same size and format as MasterPainter's own canvas.
            const int size = 128;
            var previous = RenderTexture.active;
            var canvas = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var snapshot = new Texture2D(size, size, TextureFormat.ARGB32, false);
            try
            {
                RenderTexture.active = canvas;
                GL.Clear(true, true, Color.clear);
                for (int i = 0; i < CoatsToFull; i++)
                    Graphics.Blit(coat, canvas, material);
                RenderTexture.active = canvas;
                snapshot.ReadPixels(new Rect(0f, 0f, size, size), 0, 0);
                max = AverageAlpha(snapshot.GetPixels());
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(canvas);
                Object.Destroy(snapshot);
            }
            MaxDirtiness[coat.GetInstanceID()] = max;
            return max;
        }

        private static float AverageAlpha(Color[] pixels)
        {
            float total = 0f;
            for (int i = 0; i < pixels.Length; i++)
                total += pixels[i].a;
            return Mathf.Clamp01(total / pixels.Length);
        }

        /// <summary>The raw dirtiness: the average over the whole dirt texture, patches that never get dirty included.</summary>
        public static float GetDirtiness(CleanableObject cleanable)
        {
            var texture = cleanable != null ? cleanable.GetCurrentDirtTex() as Texture2D : null;
            if (texture == null)
                return 0f;

            Color[] pixels;
            try
            {
                pixels = texture.GetPixels();
            }
            catch (UnityException)
            {
                return 0f;
            }

            if (pixels.Length == 0)
                return 0f;

            return AverageAlpha(pixels);
        }

        private static bool ImproveCleanliness(CleanableObject cleanable, float amount)
        {
            var texture = cleanable != null ? cleanable.GetCurrentDirtTex() as Texture2D : null;
            if (texture == null || amount <= 0f)
                return false;

            Color[] pixels;
            try
            {
                pixels = texture.GetPixels();
            }
            catch (UnityException)
            {
                return false;
            }

            if (pixels.Length == 0)
                return false;

            float total = 0f;
            for (int i = 0; i < pixels.Length; i++)
                total += pixels[i].a;

            float current = total / pixels.Length;
            if (current <= 0f)
                return false;

            float target = Mathf.Max(0f, current - amount);
            float factor = target / current;
            for (int i = 0; i < pixels.Length; i++)
                pixels[i].a *= factor;

            texture.SetPixels(pixels);
            texture.Apply();
            return true;
        }
    }
}
