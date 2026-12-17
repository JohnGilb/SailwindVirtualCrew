using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Goods kept the ways other mods add (both optional), used a piece at a time as from an opened crate:
    ///
    /// * Dizzy Bundle Up ties food, firewood, candles and more into bundles: one item that counts as several. The crew
    ///   take one piece off and leave the rest. A piece of food comes from the mod's public BundleApi; for the rest this
    ///   does what that does, through its internals (by reflection). Where those can't be found, a bundle counts as
    ///   nothing to use, rather than being carried off whole.
    /// * Dizzy Clothesline strings lines between lamp hooks to hang things on. What hangs there (or on a lamp hook, as in
    ///   the game itself) is let go of before it is carried, and hung back up if it isn't used.
    /// </summary>
    internal static class StoredGoods
    {
        private const string Phase = "StoredGoods";
        private const string BundleGuid = "com.dizzy.sailwind.firewoodbundle";
        private const string LineGuid = "com.dizzy.sailwind.clothesline";
        private const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        // How far below something hanging to look for the deck it hangs over.
        private const float DeckSearchDepth = 4f;

        /// <summary>Where something was taken from, to put it back: off a bundle, or down from a hook or line.</summary>
        internal sealed class Place
        {
            internal ShipItem Bundle;
            internal Collider Hook;
            // The clothes line, and where along it (in its own frame).
            internal Component Line;
            internal Vector3 LinePoint;
        }

        private static readonly AccessTools.FieldRef<HangableItem, Collider> CurrentHook =
            AccessTools.FieldRefAccess<HangableItem, Collider>("currentHook");
        private static readonly AccessTools.FieldRef<ShipItemLampHook, bool> Occupied =
            AccessTools.FieldRefAccess<ShipItemLampHook, bool>("occupied");

        private static bool looked;
        private static Func<ShipItem, int> countOf, hooksOnLine;
        private static Func<ShipItem, bool> isHungBundle, heldByOther;
        private static Func<ShipItemFood, ShipItemFood> takeFood;
        private static Func<ShipItem, ShipItem> spawnSingle;
        private static Action<ShipItem, int> writeCount;
        private static Action<ShipItem, ShipItem, int, int> mergeFood;
        private static Action<ShipItem> redraw, restoreSingle, unhang, consume;
        private static Action<SaveablePrefab> spawned;
        private static Type lineAnchor;
        private static FieldInfo anchorLine;
        private static MethodInfo hangOnLine;

        private static void Look()
        {
            if (looked)
                return;
            looked = true;

            if (Chainloader.PluginInfos.ContainsKey(BundleGuid))
            {
                var pieces = AccessTools.TypeByName("Dizzy.FirewoodBundle.FirewoodPieces");
                var builder = AccessTools.TypeByName("Dizzy.FirewoodBundle.FirewoodBundleBuilder");
                var coop = AccessTools.TypeByName("Dizzy.FirewoodBundle.CoopBridge");
                countOf = Bind<Func<ShipItem, int>>(pieces, "CountOf");
                isHungBundle = Bind<Func<ShipItem, bool>>(pieces, "IsHungBundle");
                spawnSingle = Bind<Func<ShipItem, ShipItem>>(pieces, "SpawnSingle");
                writeCount = Bind<Action<ShipItem, int>>(pieces, "WriteCount");
                consume = Bind<Action<ShipItem>>(pieces, "Consume");
                redraw = Bind<Action<ShipItem>>(builder, "Apply");
                restoreSingle = Bind<Action<ShipItem>>(builder, "RestoreSingle");
                unhang = Bind<Action<ShipItem>>(builder, "Unhang");
                heldByOther = Bind<Func<ShipItem, bool>>(coop, "HeldByOther");
                spawned = Bind<Action<SaveablePrefab>>(coop, "Spawned");
                takeFood = Bind<Func<ShipItemFood, ShipItemFood>>(AccessTools.TypeByName("Dizzy.FirewoodBundle.BundleApi"), "TakeOneFood");
                mergeFood = Bind<Action<ShipItem, ShipItem, int, int>>(AccessTools.TypeByName("Dizzy.FirewoodBundle.SausageStacks"), "MergeFood");
                hooksOnLine = Bind<Func<ShipItem, int>>(AccessTools.TypeByName("Dizzy.FirewoodBundle.HookLinePieces"), "CountOf");
                CrewDebugLog.Info(Phase, "Bundle Up found: bundles of food " + (countOf != null && (takeFood != null || CanSplitAny) ? "are" : "can't be")
                    + " used, of firewood and candles " + (countOf != null && CanSplitAny ? "are" : "can't be") + ".");
            }

            if (Chainloader.PluginInfos.ContainsKey(LineGuid))
            {
                lineAnchor = AccessTools.TypeByName("Dizzy.Clothesline.LineAnchor");
                anchorLine = lineAnchor != null ? AccessTools.Field(lineAnchor, "Line") : null;
                if (anchorLine != null)
                    hangOnLine = AccessTools.TypeByName("Dizzy.Clothesline.Lines")?.GetMethod("HangByPlayer", Statics, null,
                        new[] { anchorLine.FieldType, typeof(PickupableItem), typeof(Vector3) }, null);
                CrewDebugLog.Info(Phase, "Clothesline found: things are taken off its lines" + (hangOnLine != null ? " and hung back." : ", but can't be hung back."));
            }
        }

        private static T Bind<T>(Type type, string name) where T : Delegate
        {
            var invoke = typeof(T).GetMethod("Invoke");
            var method = type?.GetMethod(name, Statics, null, invoke.GetParameters().Select(p => p.ParameterType).ToArray(), null);
            if (method != null && invoke.ReturnType == method.ReturnType)
                return (T)Delegate.CreateDelegate(typeof(T), method);
            CrewDebugLog.Warn(Phase, "Bundle Up has no " + name + " as expected.");
            return null;
        }

        // The steps the mod takes a piece of anything off a bundle with.
        private static bool CanSplitAny => spawnSingle != null && writeCount != null && redraw != null && restoreSingle != null;

        private static bool IsHangingBundle(ShipItem item) => isHungBundle != null && isHungBundle(item);

        // ---------------------------------------------------------------- looking

        /// <summary>
        /// How many the crew can use of what this item is: 1 for a single thing, the number in a bundle, 0 for a bundle
        /// nothing can be taken from.
        /// </summary>
        internal static int Pieces(ShipItem item)
        {
            Look();
            if (!item || countOf == null)
                return 1;
            int count = countOf(item);
            if (count <= 1)
                return IsHangingBundle(item) && unhang == null ? 0 : 1;
            if (heldByOther != null && heldByOther(item))
                return 0;
            return CanSplitAny || (takeFood != null && item is ShipItemFood) ? count : 0;
        }

        /// <summary>How many fishing hooks this is: a bundle of them is strung on a line.</summary>
        internal static int HooksIn(ShipItemFishingHook hook)
        {
            Look();
            return hooksOnLine != null ? Mathf.Max(1, hooksOnLine(hook)) : 1;
        }

        /// <summary>Each item as many times as it has pieces to use.</summary>
        internal static IEnumerable<T> EachPiece<T>(IEnumerable<T> items) where T : ShipItem =>
            items.SelectMany(item => Enumerable.Repeat(item, Pieces(item)));

        internal static bool IsHanging(ShipItem item)
        {
            var hang = item ? item.GetComponent<HangableItem>() : null;
            return hang && hang.IsHanging();
        }

        /// <summary>
        /// The deck below something hanging (world): where to stand to reach it. Its own height may be nearer the deck
        /// above. The item's own place when there's no deck in reach.
        /// </summary>
        internal static Vector3 DeckBelow(ShipItem item)
        {
            Vector3 world = item.transform.position;
            var context = CrewBoatContextResolver.Resolve();
            if (context == null || !context.WalkCol || !context.WorldBoat)
                return world;

            Vector3 local = context.WorldBoat.InverseTransformPoint(world);
            float nearest = float.MaxValue;
            foreach (var hit in Physics.RaycastAll(context.WalkCol.TransformPoint(local), -context.WalkCol.up, DeckSearchDepth,
                         Physics.AllLayers, QueryTriggerInteraction.Ignore))
                if (hit.distance < nearest && CargoAreaPainter.IsStructure(context.WalkCol, hit.collider))
                    nearest = hit.distance;
            return nearest < float.MaxValue ? context.WorldBoat.TransformPoint(local + Vector3.down * nearest) : world;
        }

        // ---------------------------------------------------------------- taking

        /// <summary>
        /// Readies <paramref name="item"/> to be carried off: one piece off a bundle (the rest stays), or the item itself,
        /// let go of by its hook or line. Null if nothing can be taken. <paramref name="from"/> is set when it has a place
        /// to go back to (<see cref="PutBack"/>).
        /// </summary>
        internal static T Take<T>(T item, out Place from) where T : ShipItem
        {
            from = null;
            Look();
            if (!item)
                return null;

            if (countOf != null && countOf(item) > 1)
            {
                try
                {
                    var piece = TakePiece(item) as T;
                    if (piece)
                        from = new Place { Bundle = item };
                    else
                        CrewDebugLog.Warn(Phase, "Could not take one off '" + item.name + "'.");
                    return piece;
                }
                catch (Exception ex)
                {
                    CrewDebugLog.Warn(Phase, "Taking one off '" + item.name + "' failed: " + ex);
                    return null;
                }
            }

            from = TakeDown(item);
            return item;
        }

        private static ShipItem TakePiece(ShipItem bundle)
        {
            Vector3 where = GalleyInventory.IsInCrate(bundle) ? GalleyInventory.Where(bundle) : bundle.transform.position;
            ShipItem piece = takeFood != null && bundle is ShipItemFood food ? takeFood(food) : Split(bundle);
            if (!piece)
                return null;

            // New, it isn't aboard until the game's embark trigger notices it, which it can't while it's carried.
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (boat)
                piece.transform.SetParent(boat, true);
            piece.transform.position = where;
            CrewDebugLog.Debug(Phase, "One '" + piece.name + "' off '" + bundle.name + "'; " + countOf(bundle) + " left.");
            return piece;
        }

        // What BundleApi.TakeOneFood does, for anything (FirewoodPieces.TakePieceOff).
        private static ShipItem Split(ShipItem bundle)
        {
            if (!CanSplitAny || bundle.held != null || (heldByOther != null && heldByOther(bundle)))
                return null;

            var piece = spawnSingle(bundle);
            if (!piece)
                return null;

            var saveable = piece.GetComponent<SaveablePrefab>();
            var bundleSaveable = bundle.GetComponent<SaveablePrefab>();
            if (saveable)
            {
                if (bundleSaveable)
                    saveable.SetParentObject(bundleSaveable.GetParentObject());
                saveable.RegisterToSave();
                spawned?.Invoke(saveable);
            }

            int left = countOf(bundle) - 1;
            writeCount(bundle, left);
            if (left <= 1 && !IsHangingBundle(bundle))
                restoreSingle(bundle);
            else
                redraw(bundle);
            return piece;
        }

        // A hanging item is pinned to its hook and has no collision until it's let go. The line mod handles its own
        // lines in the same call.
        private static Place TakeDown(ShipItem item)
        {
            var hang = item.GetComponent<HangableItem>();
            if (!hang || !hang.IsHanging())
                return null;

            var place = new Place { Hook = CurrentHook(hang) };
            var anchor = lineAnchor != null && place.Hook ? place.Hook.GetComponent(lineAnchor) : null;
            if (anchor && anchorLine != null)
            {
                place.Line = anchorLine.GetValue(anchor) as Component;
                if (place.Line)
                    place.LinePoint = place.Line.transform.InverseTransformPoint(place.Hook.transform.position);
                // The hook on a line is made for what hangs on it, and goes with it.
                place.Hook = null;
            }
            hang.DisconnectJoint();
            CrewDebugLog.Debug(Phase, "'" + item.name + "' taken down from " + (place.Line ? "a line" : "a hook") + ".");
            return place;
        }

        /// <summary>
        /// About to be eaten or cooked: the last piece of a hanging bundle is still one to its mod until now (so that it
        /// could be hung back), and bundles can't be.
        /// </summary>
        internal static void MakeSingle(ShipItem item)
        {
            if (item && unhang != null && IsHangingBundle(item))
                unhang(item);
        }

        // ---------------------------------------------------------------- putting back

        /// <summary>
        /// Puts an unused item, its collisions back on, where <see cref="Take{T}"/> got it. False when it can't go there
        /// any more: it stays where it lies. Tied back into its bundle, the item is gone.
        /// </summary>
        internal static bool PutBack(ShipItem item, Place from)
        {
            if (!item || from == null)
                return false;

            try
            {
                return (object)from.Bundle != null ? TieBack(item, from.Bundle) : HangBack(item, from);
            }
            catch (Exception ex)
            {
                CrewDebugLog.Warn(Phase, "Putting '" + item.name + "' back failed: " + ex);
                return false;
            }
        }

        private static bool TieBack(ShipItem piece, ShipItem bundle)
        {
            if (!bundle || bundle.held != null || (heldByOther != null && heldByOther(bundle))
                || writeCount == null || redraw == null || consume == null || (mergeFood == null && piece is ShipItemFood))
                return false;

            int count = countOf(bundle);
            mergeFood?.Invoke(bundle, piece, count, 1);
            writeCount(bundle, count + 1);
            redraw(bundle);
            consume(piece);
            CrewDebugLog.Debug(Phase, "Back on '" + bundle.name + "': " + (count + 1) + ".");
            return true;
        }

        private static bool HangBack(ShipItem item, Place from)
        {
            var hang = item.GetComponent<HangableItem>();
            if (!hang || hang.IsHanging())
                return false;

            if (from.Line)
                return hangOnLine != null && (bool)hangOnLine.Invoke(null, new object[] { from.Line, item, from.Line.transform.TransformPoint(from.LinePoint) });

            var hook = from.Hook ? from.Hook.GetComponent<ShipItemLampHook>() : null;
            if (!hook || hook.held != null || Occupied(hook))
                return false;
            hang.ConnectJoint(from.Hook);
            return true;
        }
    }
}
