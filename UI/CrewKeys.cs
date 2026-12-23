using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The conversation keys, by slot rather than by conversation: looking at someone, Primary opens the first thing
    /// they offer, Secondary the second, Tertiary the third. Which conversation that is depends on who they are (a
    /// navigator: Charts, My Records, policies; the First Officer: a destination, policies), and the hint over them
    /// names it. One rebind moves the slot for everyone.
    /// </summary>
    internal static class CrewKeys
    {
        internal const string PrimaryName = "Crew - Primary";
        internal const string SecondaryName = "Crew - Secondary";
        internal const string TertiaryName = "Crew - Tertiary";

        internal static KeyboardShortcut Primary => Plugin.CrewPrimaryKey != null ? Plugin.CrewPrimaryKey.Value : new KeyboardShortcut(KeyCode.J);
        internal static KeyboardShortcut Secondary => Plugin.CrewSecondaryKey != null ? Plugin.CrewSecondaryKey.Value : new KeyboardShortcut(KeyCode.K);
        internal static KeyboardShortcut Tertiary => Plugin.CrewTertiaryKey != null ? Plugin.CrewTertiaryKey.Value : new KeyboardShortcut(KeyCode.L);

        /// <summary>The key's name for a hint, "?" when unbound.</summary>
        internal static string Name(KeyboardShortcut key) => key.MainKey == KeyCode.None ? "?" : key.MainKey.ToString();

        /// <summary>The key is bound and went down this frame.</summary>
        internal static bool Down(KeyboardShortcut key) => key.MainKey != KeyCode.None && key.IsDown();

        // The per-conversation entries the slots replaced, with the slot each now belongs to and its old default.
        private static readonly (string Old, string Slot, KeyCode OldDefault)[] OldEntries =
        {
            ("NavigatorMap", PrimaryName, KeyCode.J),
            ("FirstOfficerDestination", PrimaryName, KeyCode.J),
            ("StewardOrder", PrimaryName, KeyCode.J),
            ("QuartermasterResupply", PrimaryName, KeyCode.J),
            ("SupercargoTrade", PrimaryName, KeyCode.J),
            ("SendDispatch", PrimaryName, KeyCode.J),
            ("FirstOfficerPolicies", SecondaryName, KeyCode.L),
            ("IslandLog", SecondaryName, KeyCode.L),
            ("NavigatorPolicies", TertiaryName, KeyCode.O),
            ("NameIsland", null, KeyCode.U),
            ("ScrollCase", null, KeyCode.V),
            // No slot: a key picked for one of these alone shouldn't move every conversation.
            ("HireRecruit", null, KeyCode.H),
            ("SupercargoKeepCargo", null, KeyCode.N),
            ("RenameScrollCase", null, KeyCode.U),
        };

        /// <summary>
        /// A config file from before the slots: a key the player had moved off its old default carries over to its slot
        /// (the first such in the list, while the slot is still at its own default), and the old entries are dropped
        /// from the file. Without old entries this does nothing.
        /// </summary>
        internal static void MigrateOldKeys(ConfigFile config)
        {
            try
            {
                var orphans = Traverse.Create(config).Property("OrphanedEntries").GetValue<Dictionary<ConfigDefinition, string>>();
                if (orphans == null)
                    return;
                var slots = new Dictionary<string, ConfigEntry<KeyboardShortcut>>
                {
                    { PrimaryName, Plugin.CrewPrimaryKey },
                    { SecondaryName, Plugin.CrewSecondaryKey },
                    { TertiaryName, Plugin.CrewTertiaryKey },
                };
                var moved = new HashSet<string>();
                bool any = false;
                foreach (var (old, slot, oldDefault) in OldEntries)
                {
                    var def = new ConfigDefinition("CrewHotkeys", old);
                    if (!orphans.TryGetValue(def, out string raw))
                        continue;
                    any = true;
                    orphans.Remove(def);
                    if (slot == null || moved.Contains(slot) || !slots.TryGetValue(slot, out var entry) || entry == null)
                        continue;
                    KeyboardShortcut was;
                    try { was = KeyboardShortcut.Deserialize(raw); }
                    catch { continue; }
                    if (was.MainKey == oldDefault && !was.Modifiers.Any())
                        continue;
                    if (!entry.Value.Equals((KeyboardShortcut)entry.DefaultValue))
                        continue;
                    entry.Value = was;
                    moved.Add(slot);
                    CrewDebugLog.Info("Config", "Kept the player's " + old + " key (" + was + ") as " + slot + ".");
                }
                if (any)
                    config.Save();
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("Config", "Couldn't carry the old conversation keys over: " + e.Message);
            }
        }
    }
}
