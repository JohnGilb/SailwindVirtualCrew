using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Swab the decks: the deckhand roams the deck with a broom in five-second cycles, cleaning a little each cycle,
    /// until the deck is under 1% dirt. A board task (architecture step 4).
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

            float total = 0f;
            for (int i = 0; i < pixels.Length; i++)
                total += pixels[i].a;

            return Mathf.Clamp01(total / pixels.Length);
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
