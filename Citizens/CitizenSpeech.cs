using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the port's citizens say, over their heads in the crew's balloons and voices (docs/Citizens.md): words from
    /// Lines/citizens.txt. Two may speak at a time, only within earshot of the player, and all of it goes quiet with
    /// the crew's chatter setting.
    /// </summary>
    internal sealed class CitizenSpeech
    {
        internal const float Earshot = 15f;
        private const int Mouths = 2;
        private const int WrapAt = 30;

        private sealed class Mouth
        {
            internal Citizen Speaker;
            internal SpeechBalloon Balloon;
            internal SpeechVoice Voice;
            internal Utterance Saying;
            internal float Until;
            internal float Alpha;
        }

        private readonly Transform _root;
        private readonly List<Mouth> _mouths = new List<Mouth>();

        internal CitizenSpeech(Transform root) { _root = root; }

        internal static bool MayTalk => CrewSpeech.Enabled && !ChatterSystem.PlayerBusy && !ChatterSystem.Panicking;

        /// <summary>The lines showing now ("Margot: Fine day!"), for the harness.</summary>
        internal List<string> Showing()
        {
            var list = new List<string>();
            foreach (var m in _mouths)
                if (m.Speaker != null)
                    list.Add(m.Speaker.Name + ": " + m.Balloon.Text.Replace('\n', ' '));
            return list;
        }

        internal bool IsSpeaking(Citizen c)
        {
            foreach (var m in _mouths)
                if (m.Speaker == c)
                    return true;
            return false;
        }

        /// <summary>
        /// <paramref name="c"/> says a line from <paramref name="section"/>; null when there's none that fits, nobody
        /// near enough to hear, or two already speak.
        /// </summary>
        internal PickedLine Say(Citizen c, string section, LineContext ctx, float distance)
        {
            if (!MayTalk || distance > Earshot || IsSpeaking(c))
                return null;
            var mouth = FreeMouth();
            if (mouth == null)
                return null;
            ctx = ctx.Clone().Set("name", c.Name).Set("sex", c.Female ? "female" : "male").Set("time", CrewChats.TimeOfDay());
            var line = CrewSpeech.Picker.Pick(section, ctx);
            if (string.IsNullOrEmpty(line?.Text))
                return null;

            string text = RecruitPitch.Wrap(line.Text, WrapAt);
            mouth.Speaker = c;
            mouth.Alpha = 0f;
            mouth.Saying = CrewSpeech.Speak(text, c.Voice, AnimaleseScheduler.Seed(c.Name, text), mouth.Voice, CrewSpeech.Voiced);
            mouth.Until = mouth.Saying.Start + mouth.Saying.Duration + 1.6f + text.Length * 0.02f;
            mouth.Balloon.SetText(text, hidden: true);
            Said++;
            LastSaid = section + " | " + c.Name + ": " + line.Text;
            CrewDebugLog.Debug("Citizens", "Said " + LastSaid);
            return line;
        }

        /// <summary>Lines said since this port's citizens came out, and the last one.</summary>
        internal int Said { get; private set; }
        internal string LastSaid { get; private set; }

        internal void Tick()
        {
            foreach (var m in _mouths)
            {
                if (m.Speaker == null)
                    continue;
                float now = PlayClock.Now;
                bool over = now >= m.Until || !m.Speaker.Out || !MayTalk;
                if (over)
                {
                    m.Alpha -= PlayClock.DeltaTime * 4f;
                    if (m.Alpha <= 0f || !m.Speaker.Out || !MayTalk)
                    {
                        Hush(m);
                        continue;
                    }
                }
                else
                    m.Alpha = Mathf.MoveTowards(m.Alpha, 1f, PlayClock.DeltaTime * 4f);
                m.Balloon.Reveal(m.Saying.Revealed(now));
                m.Balloon.Active = true;
                m.Balloon.SetAlpha(m.Alpha);
                m.Balloon.Place(m.Speaker.Body.HeadTop);
                m.Voice.Follow(m.Speaker.Body.Mouth);
            }
        }

        internal void Forget(Citizen c)
        {
            foreach (var m in _mouths)
                if (m.Speaker == c)
                    Hush(m);
        }

        internal void Destroy()
        {
            foreach (var m in _mouths)
            {
                m.Balloon.Destroy();
                m.Voice.Destroy();
            }
            _mouths.Clear();
        }

        private static void Hush(Mouth m)
        {
            m.Speaker = null;
            m.Saying = null;
            m.Voice.Stop();
            m.Balloon.Active = false;
        }

        private Mouth FreeMouth()
        {
            foreach (var m in _mouths)
                if (m.Speaker == null)
                    return m;
            if (_mouths.Count >= Mouths)
                return null;
            var host = new GameObject("VC_CitizenVoice");
            host.transform.SetParent(_root, false);
            var mouth = new Mouth
            {
                Balloon = SpeechBalloon.Create("VC_CitizenSpeech" + _mouths.Count),
                Voice = new SpeechVoice(host, spatial: true),
            };
            _mouths.Add(mouth);
            return mouth;
        }
    }

    /// <summary>What the townsfolk can see of the player, as facts for their lines.</summary>
    internal static class CitizenGossip
    {
        // A ship this close to the trader is lying at the port.
        private const float InPort = 170f;

        internal static LineContext Facts(PortDude dude)
        {
            var port = dude ? dude.GetPort() : null;
            var ctx = new LineContext().Set("weather", ShipWatch.Weather).Set("ship_here", false);
            if (port)
            {
                int region = (int)port.region;
                ctx.Set("port", port.GetPortName());
                if (region >= 0 && region < (int)PortRegion.none)
                {
                    string coin = PlayerGold.GetCurrencyName(region);
                    ctx.Set("currency", coin.Substring(coin.LastIndexOf(' ') + 1).ToLowerInvariant())
                        .Set("reputation", CitizenRules.ReputationBand(PlayerReputation.GetRepLevel(port.region)));
                }
            }
            ctx.Set("purse", CitizenRules.PurseBand(Worth()))
                .Set("drunk", PlayerNeeds.alcohol > 40f)
                .Set("weary", PlayerNeeds.sleep < 25f)
                .Set("crew_size", VirtualCrewManager.Instance?.Crew.Count ?? 0);

            var boat = CrewBoatContextResolver.GetActiveTopBoat();
            var world = CrewBoatContextResolver.GetActiveWorldBoat();
            if (boat && world && dude && VesselIdentity.IsOwned(boat) && (world.position - dude.transform.position).magnitude <= InPort)
            {
                ctx.Set("ship_here", true);
                var damage = boat.GetComponent<BoatDamage>();
                if (damage)
                    ctx.Set("ship_damage", Mathf.RoundToInt(damage.hullDamage * 100f)).Set("ship_water", Mathf.RoundToInt(damage.waterLevel * 100f));
                var body = boat.GetComponent<Rigidbody>();
                if (body)
                    ctx.Set("ship_size", CitizenRules.ShipSize(body.mass));
            }
            return ctx;
        }

        // All the player's coin in the market's base unit.
        private static double Worth()
        {
            var prices = CurrencyMarket.instance ? CurrencyMarket.instance.currentPrices : null;
            if (PlayerGold.currency == null || prices == null)
                return 5000;   // unknown: an ordinary purse
            double worth = 0;
            for (int i = 0; i < PlayerGold.currency.Length && i < prices.Length; i++)
                if (prices[i] > 0f)
                    worth += PlayerGold.currency[i] / prices[i];
            return worth;
        }
    }
}
