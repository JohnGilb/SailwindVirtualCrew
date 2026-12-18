using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Goods kept the ways mods add, used a piece at a time as from an opened crate. Each way is an
    /// <see cref="IPieceSource"/>: other mods' own (<see cref="CrewStores"/>), and ours for Dizzy Bundle Up
    /// (<see cref="BundleUpGoods"/>), Dizzy Clothesline (<see cref="ClotheslineGoods"/>) and the game's lamp hooks
    /// (<see cref="LampHookGoods"/>). Anything no source handles is one ordinary thing.
    /// </summary>
    internal static class StoredGoods
    {
        internal const string Phase = "StoredGoods";
        // How far below something hanging to look for the deck it hangs over.
        private const float DeckSearchDepth = 4f;

        /// <summary>Where something was taken from, to put it back: off a bundle, or down from a hook or line.</summary>
        internal sealed class Place
        {
            internal IPieceSource Source;
            internal object Token;
        }

        // The more particular first: a line's hooks are lamp hooks too.
        private static readonly BuiltInGoods[] BuiltIn = { new BundleUpGoods(), new ClotheslineGoods(), new LampHookGoods() };

        /// <summary>
        /// Who keeps this item. When several do (a bundle hung on a line), the one that counts the most pieces, so a whole
        /// bundle isn't carried off as one thing; else mods' own before ours.
        /// </summary>
        private static IPieceSource SourceOf(ShipItem item, IPieceSource except = null)
        {
            if (!item)
                return null;
            IPieceSource best = null;
            int most = -1;
            var mods = CrewStores.SourcesOf(item);
            if (mods != null)
                foreach (var source in mods)
                    Consider(source, item, except, ref best, ref most);
            foreach (var source in BuiltIn)
                if ((source.Plugin == null || !CrewStores.IsReplaced(source.Plugin)) && Call(source, s => s.Handles(item), false))
                    Consider(source, item, except, ref best, ref most);
            return best;
        }

        private static void Consider(IPieceSource source, ShipItem item, IPieceSource except, ref IPieceSource best, ref int most)
        {
            if (ReferenceEquals(source, except))
                return;
            if (best == null)
            {
                best = source;
                return;
            }
            if (most < 0)
                most = Call(best, s => s.Count(item), 0);
            int count = Call(source, s => s.Count(item), 0);
            if (count <= most)
                return;
            best = source;
            most = count;
        }

        // A mod's source that throws is reported and left out; ours only warn.
        private static TResult Call<TResult>(IPieceSource source, Func<IPieceSource, TResult> ask, TResult otherwise, bool evenIfOff = false)
        {
            if (!(source is BuiltInGoods))
                return CrewStores.Ask(source, ask, otherwise, evenIfOff);
            try
            {
                return ask(source);
            }
            catch (Exception ex)
            {
                CrewDebugLog.WarnKeyed(Phase, "goods:" + source.Id, source.Id + " failed: " + ex);
                return otherwise;
            }
        }

        // ---------------------------------------------------------------- looking

        /// <summary>
        /// How many the crew can use of what this item is: 1 for a single thing, the number in a bundle, 0 for a bundle
        /// nothing can be taken from.
        /// </summary>
        internal static int Pieces(ShipItem item)
        {
            var source = SourceOf(item);
            return source == null ? 1 : Math.Max(0, Call(source, s => s.Usable(item), 0));
        }

        /// <summary>How many this counts as in the stores, whether or not the crew can take one: hooks strung on a line.</summary>
        internal static int Count(ShipItem item)
        {
            var source = SourceOf(item);
            return source == null ? 1 : Math.Max(0, Call(source, s => s.Count(item), 1));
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

        // ---------------------------------------------------------------- taking and putting back

        /// <summary>
        /// Readies <paramref name="item"/> to be carried off: one piece off a bundle (the rest stays), or the item itself,
        /// let go of by its hook or line. Null if nothing can be taken. <paramref name="from"/> is set when it has a place
        /// to go back to (<see cref="PutBack"/>).
        /// </summary>
        internal static T Take<T>(T item, out Place from) where T : ShipItem => TakeFrom(item, null, out from);

        private static T TakeFrom<T>(T item, IPieceSource except, out Place from) where T : ShipItem
        {
            from = null;
            if (!item)
                return null;
            var source = SourceOf(item, except);
            if (source == null)
                return item;

            Vector3 where = GalleyInventory.IsInCrate(item) ? GalleyInventory.Where(item) : item.transform.position;
            object token = null;
            var taken = Call(source, s =>
            {
                var piece = s.Take(item, out object place);
                token = place;
                return piece;
            }, null) as T;
            if (!taken)
            {
                CrewDebugLog.Warn(Phase, source.Id + " could not take one off '" + (item ? item.name : "?") + "'.");
                return null;
            }
            if (!ReferenceEquals(taken, item))
            {
                // New, it isn't aboard until the game's embark trigger notices it, which it can't while it's carried.
                var boat = CrewBoatContextResolver.GetActiveWorldBoat();
                if (boat)
                    taken.transform.SetParent(boat, true);
                taken.transform.position = where;
                CrewDebugLog.Debug(Phase, "One '" + taken.name + "' off '" + (item ? item.name : "the last one") + "'.");
            }
            if (token != null)
                from = new Place { Source = source, Token = token };
            return taken;
        }

        /// <summary>Lets go of a hanging item that <paramref name="keeper"/> also handles: whoever it hangs by does it.</summary>
        internal static ShipItem TakeDown(ShipItem item, IPieceSource keeper, out Place from) => TakeFrom(item, keeper, out from);

        /// <summary>
        /// About to be eaten or cooked: the last piece of a hanging bundle is still one to its mod until now (so that it
        /// could be hung back), and bundles can't be.
        /// </summary>
        internal static void MakeSingle(ShipItem item)
        {
            var source = SourceOf(item);
            if (source != null)
                Call(source, s => { s.Use(item); return true; }, false);
        }

        /// <summary>
        /// Puts an unused item, its collisions back on, where <see cref="Take{T}"/> got it. False when it can't go there
        /// any more: it stays where it lies. Tied back into its bundle, the item is gone.
        /// </summary>
        internal static bool PutBack(ShipItem item, Place from) =>
            item && from != null && Call(from.Source, s => s.PutBack(item, from.Token), false, evenIfOff: true);
    }

    /// <summary>A way of keeping goods that we know ourselves, stood aside for once its mod registers its own.</summary>
    internal abstract class BuiltInGoods : IPieceSource
    {
        protected const string Phase = StoredGoods.Phase;
        protected const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private bool _looked, _found;

        public abstract string Id { get; }
        /// <summary>The plugin whose goods these are; null for the game's own.</summary>
        internal abstract string Plugin { get; }

        public bool Handles(ShipItem item)
        {
            if (!_looked)
            {
                _looked = true;
                _found = Plugin == null || Chainloader.PluginInfos.ContainsKey(Plugin);
                if (_found)
                    Look();
            }
            return _found && Has(item);
        }

        protected abstract void Look();
        protected abstract bool Has(ShipItem item);
        public virtual int Count(ShipItem item) => 1;
        public virtual int Usable(ShipItem item) => 1;
        public abstract ShipItem Take(ShipItem item, out object place);
        public abstract bool PutBack(ShipItem piece, object place);
        public virtual void Use(ShipItem piece) { }
    }

    /// <summary>
    /// Dizzy Bundle Up ties food, firewood, candles and more into bundles: one item that counts as several. The crew take
    /// one piece off and leave the rest. A piece of food comes from the mod's public BundleApi; for the rest this does what
    /// that does, through its internals (by reflection). Where those can't be found, a bundle counts as nothing to use,
    /// rather than being carried off whole.
    /// </summary>
    internal sealed class BundleUpGoods : BuiltInGoods
    {
        private Func<ShipItem, int> countOf, hooksOnLine;
        private Func<ShipItem, bool> isHungBundle, heldByOther;
        private Func<ShipItemFood, ShipItemFood> takeFood;
        private Func<ShipItem, ShipItem> spawnSingle;
        private Action<ShipItem, int> writeCount;
        private Action<ShipItem, ShipItem, int, int> mergeFood;
        private Action<ShipItem> redraw, restoreSingle, unhang, consume;
        private Action<SaveablePrefab> spawned;

        public override string Id => "vc.bundles";
        internal override string Plugin => "com.dizzy.sailwind.firewoodbundle";

        protected override void Look()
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
        private bool CanSplitAny => spawnSingle != null && writeCount != null && redraw != null && restoreSingle != null;

        private bool IsHangingBundle(ShipItem item) => isHungBundle != null && isHungBundle(item);
        private int InBundle(ShipItem item) => countOf != null ? countOf(item) : 1;
        // A bundle of fishing hooks is strung on a line, and only counted.
        private int OnLine(ShipItem item) => hooksOnLine != null && item is ShipItemFishingHook ? hooksOnLine(item) : 0;

        protected override bool Has(ShipItem item) => InBundle(item) > 1 || OnLine(item) > 1 || IsHangingBundle(item);

        public override int Count(ShipItem item) => Mathf.Max(1, Mathf.Max(InBundle(item), OnLine(item)));

        public override int Usable(ShipItem item)
        {
            int count = InBundle(item);
            if (count <= 1)
                return OnLine(item) > 1 || unhang == null ? 0 : 1;
            if (heldByOther != null && heldByOther(item))
                return 0;
            return CanSplitAny || (takeFood != null && item is ShipItemFood) ? count : 0;
        }

        public override ShipItem Take(ShipItem item, out object place)
        {
            place = null;
            if (InBundle(item) <= 1)
            {
                // The last of a hanging bundle: whatever it hangs by lets go of it.
                var down = StoredGoods.TakeDown(item, this, out var from);
                place = from;
                return down;
            }
            var piece = takeFood != null && item is ShipItemFood food ? takeFood(food) : Split(item);
            if (piece)
                place = item;
            return piece;
        }

        // What BundleApi.TakeOneFood does, for anything (FirewoodPieces.TakePieceOff).
        private ShipItem Split(ShipItem bundle)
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

        public override void Use(ShipItem piece)
        {
            if (unhang != null && IsHangingBundle(piece))
                unhang(piece);
        }

        public override bool PutBack(ShipItem piece, object place)
        {
            if (place is StoredGoods.Place hung)
                return StoredGoods.PutBack(piece, hung);
            var bundle = place as ShipItem;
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
    }

    /// <summary>
    /// Things hanging on the game's lamp hooks. A hanging item is pinned to its hook and has no collision until it's let go
    /// of; not used, it is hung back up.
    /// </summary>
    internal class LampHookGoods : BuiltInGoods
    {
        private const string HooksHangMoreGuid = "com.raddude.hookshangmore";
        private static readonly AccessTools.FieldRef<HangableItem, Collider> CurrentHook =
            AccessTools.FieldRefAccess<HangableItem, Collider>("currentHook");
        private static readonly AccessTools.FieldRef<ShipItemLampHook, bool> Occupied =
            AccessTools.FieldRefAccess<ShipItemLampHook, bool>("occupied");

        private Type toolHolder;
        private MethodInfo holderOccupied;

        public override string Id => "vc.lamphooks";
        internal override string Plugin => null;

        protected override void Look()
        {
            if (Chainloader.PluginInfos.ContainsKey(HooksHangMoreGuid))
            {
                toolHolder = AccessTools.TypeByName("HooksHangMore.AttachableItemHolder");
                holderOccupied = toolHolder != null ? AccessTools.PropertyGetter(toolHolder, "IsOccupied") : null;
                if (holderOccupied == null)
                    CrewDebugLog.Warn(Phase, "HooksHangMore has no AttachableItemHolder.IsOccupied as expected: a hook with a tool on it looks free.");
            }
        }

        protected static Collider HookOf(ShipItem item)
        {
            var hang = item.GetComponent<HangableItem>();
            return hang && hang.IsHanging() ? CurrentHook(hang) : null;
        }

        protected override bool Has(ShipItem item) => StoredGoods.IsHanging(item);

        public override ShipItem Take(ShipItem item, out object place)
        {
            place = HookOf(item);
            item.GetComponent<HangableItem>().DisconnectJoint();
            CrewDebugLog.Debug(Phase, "'" + item.name + "' taken down from a hook.");
            return item;
        }

        public override bool PutBack(ShipItem piece, object place)
        {
            var hang = piece.GetComponent<HangableItem>();
            var from = place as Collider;
            var hook = from ? from.GetComponent<ShipItemLampHook>() : null;
            if (!hang || hang.IsHanging() || !hook || hook.held != null || Occupied(hook) || HoldsTool(hook))
                return false;
            hang.ConnectJoint(from);
            return true;
        }

        // HooksHangMore hangs tools (a broom, a quadrant) on lamp hooks its own way: the game's own flag stays clear.
        private bool HoldsTool(ShipItemLampHook hook)
        {
            var holder = holderOccupied != null ? hook.GetComponent(toolHolder) : null;
            return holder && (bool)holderOccupied.Invoke(holder, null);
        }
    }

    /// <summary>
    /// Dizzy Clothesline strings lines between lamp hooks to hang things on. The hook on a line is made for what hangs on
    /// it and goes with it, so what is hung back goes by its point along the line. The mod handles its own lines when an
    /// item is let go of.
    /// </summary>
    internal sealed class ClotheslineGoods : LampHookGoods
    {
        private sealed class Spot
        {
            // The clothes line, and where along it (in its own frame).
            internal Component Line;
            internal Vector3 Point;
        }

        private Type lineAnchor;
        private FieldInfo anchorLine;
        private MethodInfo hangOnLine;

        public override string Id => "vc.clotheslines";
        internal override string Plugin => "com.dizzy.sailwind.clothesline";

        protected override void Look()
        {
            lineAnchor = AccessTools.TypeByName("Dizzy.Clothesline.LineAnchor");
            anchorLine = lineAnchor != null ? AccessTools.Field(lineAnchor, "Line") : null;
            if (anchorLine != null)
                hangOnLine = AccessTools.TypeByName("Dizzy.Clothesline.Lines")?.GetMethod("HangByPlayer", Statics, null,
                    new[] { anchorLine.FieldType, typeof(PickupableItem), typeof(Vector3) }, null);
            CrewDebugLog.Info(Phase, "Clothesline found: things are taken off its lines" + (hangOnLine != null ? " and hung back." : ", but can't be hung back."));
        }

        protected override bool Has(ShipItem item)
        {
            var hook = lineAnchor != null && anchorLine != null ? HookOf(item) : null;
            return hook && hook.GetComponent(lineAnchor);
        }

        public override ShipItem Take(ShipItem item, out object place)
        {
            var hook = HookOf(item);
            var line = anchorLine.GetValue(hook.GetComponent(lineAnchor)) as Component;
            place = line ? new Spot { Line = line, Point = line.transform.InverseTransformPoint(hook.transform.position) } : null;
            item.GetComponent<HangableItem>().DisconnectJoint();
            CrewDebugLog.Debug(Phase, "'" + item.name + "' taken down from a line.");
            return item;
        }

        public override bool PutBack(ShipItem piece, object place)
        {
            var hang = piece.GetComponent<HangableItem>();
            var spot = place as Spot;
            return hang && !hang.IsHanging() && spot != null && spot.Line && hangOnLine != null
                && (bool)hangOnLine.Invoke(null, new object[] { spot.Line, piece, spot.Line.transform.TransformPoint(spot.Point) });
        }
    }
}
