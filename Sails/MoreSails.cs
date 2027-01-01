using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Bootstrap;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Soft dependency on MoreSailwindSails (sum-rock, GUID com.august.moresailwindsails). Three things about its sails
    /// mislead a reader of the game's own fields:
    /// <list type="bullet">
    /// <item>Its Topsail Gaffs and topsail spritsails take in panel after panel on one reef line. Their power
    /// (GetRealSailPower) is rescaled for the reef they have now, so it is 0 when furled, and the point the wind pushes
    /// drops when the topsail comes down.</item>
    /// <item>All its gaffs and spritsails forget the wind (apparentWind, totalWindForce) while furled.</item>
    /// <item>All its sails push along their windcenter's up, not the sail's own.</item>
    /// </list>
    /// Reached by reflection, as <see cref="BreathingLateens"/>. Where a member is missing the sails are read as any other.
    /// </summary>
    internal static class MoreSails
    {
        internal const string PluginGuid = "com.august.moresailwindsails";
        private const string Root = "MoreSailwindSails.Sails.";
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static bool _resolved;
        private static readonly List<Type> Rigs = new List<Type>();
        private static StagedSail.Family _gaff, _sprit;
        private static readonly ConditionalWeakTable<Sail, StagedSail> Known = new ConditionalWeakTable<Sail, StagedSail>();

        internal static void Initialize()
        {
            if (!Chainloader.PluginInfos.ContainsKey(PluginGuid)) return;
            Resolve();
            CrewDebugLog.Info("Integrations", "MoreSailwindSails found: staged gaffs " + (_gaff != null ? "read" : "not readable")
                + ", spritsails " + (_sprit != null ? "read" : "not readable") + ".");
        }

        private static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;
            if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info) || !info.Instance) return;
            var asm = info.Instance.GetType().Assembly;
            foreach (string name in new[] { "TopsailGaff", "LooseFootedSpritsail", "FishermansStaysail", "FishermansFlyingSail" })
            {
                var rig = asm.GetType(Root + name + "." + name + "Rig");
                if (rig != null) Rigs.Add(rig);
            }
            _gaff = Read(asm, "TopsailGaff", true);
            _sprit = Read(asm, "LooseFootedSpritsail", false);
        }

        private static StagedSail.Family Read(Assembly asm, string name, bool gaff)
        {
            try
            {
                return new StagedSail.Family(asm, Root + name + "." + name, gaff);
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("Integrations", "MoreSailwindSails: its " + name + " can't be read, so its reefs are planned as an ordinary sail's: " + e.Message);
                return null;
            }
        }

        /// <summary>The stages of one of the mod's gaffs or spritsails, or null for any other sail (or one not fitted yet).</summary>
        internal static StagedSail Get(Sail sail)
        {
            if (!sail) return null;
            Resolve();
            if (_gaff == null && _sprit == null) return null;
            if (!Known.TryGetValue(sail, out var staged))
            {
                Component rig = _gaff != null ? sail.GetComponent(_gaff.Rig) : null;
                var family = _gaff;
                if (!rig && _sprit != null)
                {
                    rig = sail.GetComponent(_sprit.Rig);
                    family = _sprit;
                }
                staged = rig ? new StagedSail(sail, rig, family) : StagedSail.None;
                Known.Add(sail, staged);
            }
            return staged.Ready() ? staged : null;
        }

        /// <summary>Which panels a gaff carries besides its mainsail.</summary>
        internal static StagedGaff GaffOf(Sail sail) => Get(sail)?.Gaff ?? StagedGaff.None;

        /// <summary>The sail pushes along its windcenter's up.</summary>
        internal static bool PushesByWindcenter(Sail sail)
        {
            Resolve();
            foreach (var rig in Rigs)
                if (sail.GetComponent(rig)) return true;
            return false;
        }

        /// <summary>The sail's power fully set, whatever its reef now (Sail.GetRealSailPower for any other sail).</summary>
        internal static float FullPower(Sail sail) => Get(sail)?.FullPower() ?? sail.GetRealSailPower();

        /// <summary>The apparent wind on the sail, also while one of the mod's is furled.</summary>
        internal static Vector3 ApparentWind(Sail sail) =>
            Get(sail) != null && sail.shipRigidbody ? Wind.currentWind - sail.shipRigidbody.velocity : sail.apparentWind;
    }

    /// <summary>One of MoreSailwindSails' gaffs or spritsails: its force and the point the wind pushes, at any hoist.</summary>
    internal sealed class StagedSail
    {
        internal static readonly StagedSail None = new StagedSail();

        private readonly Sail _sail;
        private readonly object _rig;
        private readonly Family _family;
        private readonly Dictionary<int, KeyValuePair<float, Vector3>> _at = new Dictionary<int, KeyValuePair<float, Vector3>>();
        private object _live, _copy;
        private bool _hasTopsail, _failed;

        /// <summary>The panels of a gaff; None for a spritsail.</summary>
        internal StagedGaff Gaff { get; private set; }
        /// <summary>It sheds a topsail as it is reefed, so its force isn't in step with its hoist.</summary>
        internal bool Staged => _hasTopsail;

        private StagedSail() { }

        internal StagedSail(Sail sail, object rig, Family family)
        {
            _sail = sail;
            _rig = rig;
            _family = family;
        }

        /// <summary>The mod has fitted the sail. Starts afresh when it fits it again (a new size or place).</summary>
        internal bool Ready()
        {
            if (_family == null || _failed) return false;
            try
            {
                var live = _family.Live(_rig);
                if (live == null) return false;
                if (ReferenceEquals(live, _live)) return true;
                _live = live;
                _copy = null;
                _at.Clear();
                var data = _family.Data.GetValue(_rig);
                _hasTopsail = (bool)_family.HasTopsail.GetValue(data, null);
                Gaff = _family.HasRingtail == null || !_hasTopsail ? StagedGaff.None
                    : (bool)_family.HasRingtail.GetValue(data, null) ? StagedGaff.Ringtail : StagedGaff.Topsail;
                // Tried now, so a change in the mod shows here and the sail is read as any other.
                Share(1f);
                return true;
            }
            catch (Exception e)
            {
                _failed = true;
                CrewDebugLog.Warn("Integrations", "MoreSailwindSails: can't read the stages of " + _sail.sailName + "; planned as an ordinary sail: " + e.Message);
                return false;
            }
        }

        /// <summary>The share of its full cloth the sail spreads at this hoist.</summary>
        internal float Share(float hoist) => hoist <= 0.001f ? 0f : At(hoist).Key;

        /// <summary>Where the wind pushes it at this hoist, with the sail swung as it is now (world).</summary>
        internal Vector3 Centre(float hoist) => _sail.windcenter.parent.TransformPoint(At(hoist).Value);

        /// <summary>Its power fully set. The mod multiplies power by area / hoist: with hoist = area for the call, that is 1.</summary>
        internal float FullPower()
        {
            if (!_hasTopsail) return _sail.GetRealSailPower();
            float keep = _sail.currentUnroll;
            try
            {
                _sail.currentUnroll = (float)_family.AreaFraction.GetValue(_live, null);
                return _sail.GetRealSailPower();
            }
            finally
            {
                _sail.currentUnroll = keep;
            }
        }

        private KeyValuePair<float, Vector3> At(float hoist)
        {
            int percent = Mathf.RoundToInt(Mathf.Clamp01(hoist) * 100f);
            if (_at.TryGetValue(percent, out var known)) return known;
            // Posed on a copy: the mod's own geometry is the cloth on screen.
            if (_copy == null) _copy = _family.Copy(_live);
            _family.Pose.Invoke(_copy, new object[] { percent / 100f });
            float share = _hasTopsail ? (float)_family.AreaFraction.GetValue(_copy, null) : percent / 100f;
            return _at[percent] = new KeyValuePair<float, Vector3>(share, _family.Centre(_rig, _copy, _hasTopsail));
        }

        /// <summary>The members of one of the mod's sail families. Throws when one is missing.</summary>
        internal sealed class Family
        {
            internal readonly Type Rig;
            internal readonly FieldInfo Data;
            internal readonly PropertyInfo HasTopsail, HasRingtail, AreaFraction;
            internal readonly MethodInfo Pose;

            private readonly bool _gaff;
            private readonly PropertyInfo _liveGeometry, _windCenter, _topsailVisible;
            private readonly ConstructorInfo _build;
            private readonly FieldInfo[] _buildFrom;
            private readonly MethodInfo _fit;
            private readonly FieldInfo _sailFrame, _scale, _full, _main, _position;

            internal Family(Assembly asm, string prefix, bool gaff)
            {
                _gaff = gaff;
                Rig = Type(asm, prefix + "Rig");
                var geometry = Type(asm, prefix + "ClothGeometry");
                Data = Field(Rig, "Data");
                HasTopsail = Property(Data.FieldType, "HasTopsail");
                _liveGeometry = Property(Rig, "ClothGeometry");
                AreaFraction = Property(geometry, "AreaFraction");
                Pose = geometry.GetMethod("Pose", Any, null, new[] { typeof(float) }, null) ?? throw new MissingMethodException(geometry.Name, "Pose");

                var builders = geometry.GetConstructors(Any);
                _build = builders.Length == 1 ? builders[0] : throw new MissingMethodException(geometry.Name, "one constructor");
                // It keeps what it was built from in fields of the same names.
                _buildFrom = Array.ConvertAll(_build.GetParameters(), p => Field(geometry, p.Name));
                _position = Field(Type(asm, prefix + "WindCenter"), "Position");
                if (gaff)
                {
                    HasRingtail = Property(Data.FieldType, "HasRingtail");
                    _windCenter = Property(geometry, "WindCenter");
                    _sailFrame = Field(Rig, "sailFrame");
                    _scale = Field(Rig, "lastScale");
                    var sailing = Type(asm, prefix + "SailingGeometry");
                    _fit = sailing.GetMethod("FitWindCenter", Any) ?? throw new MissingMethodException(sailing.Name, "FitWindCenter");
                }
                else
                {
                    _topsailVisible = Property(geometry, "TopsailVisible");
                    _full = Field(Rig, "windCenter");
                    _main = Field(Rig, "mainWindCenter");
                }
            }

            internal object Live(object rig) => _liveGeometry.GetValue(rig, null);

            internal object Copy(object live) => _build.Invoke(Array.ConvertAll(_buildFrom, f => f.GetValue(live)));

            /// <summary>The windcenter for the geometry as posed, in its parent's frame.</summary>
            internal Vector3 Centre(object rig, object posed, bool hasTopsail)
            {
                object centre = _gaff ? _fit.Invoke(null, new[] { _windCenter.GetValue(posed, null), _sailFrame.GetValue(rig), _scale.GetValue(rig) })
                    : (hasTopsail && !(bool)_topsailVisible.GetValue(posed, null) ? _main : _full).GetValue(rig);
                return (Vector3)_position.GetValue(centre);
            }

            private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            private static Type Type(Assembly asm, string name) => asm.GetType(name) ?? throw new TypeLoadException(name);
            private static FieldInfo Field(Type t, string name) => t.GetField(name, Any) ?? throw new MissingFieldException(t.Name, name);
            private static PropertyInfo Property(Type t, string name) => t.GetProperty(name, Any) ?? throw new MissingMemberException(t.Name, name);
        }
    }
}
