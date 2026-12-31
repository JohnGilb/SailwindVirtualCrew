using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>How one citizen looks: a single mesh on <see cref="CitizenRig"/>'s bones and its colours.</summary>
    internal sealed class CitizenLook
    {
        internal Mesh Mesh;
        internal Material Material;
        internal bool Female;
        internal float Scale;
        /// <summary>The characters the top, the legs and the head came from, for the log.</summary>
        internal string Source;
    }

    /// <summary>
    /// Looks for a port's citizens, made from the people already there: each takes the head, the clothes and the legs of
    /// (usually) three different shopkeepers, traders and the like of that port, and the port's own colours shifted a
    /// little. The game draws one of its characters as about 14 skinned meshes on some 80 bones under 840 objects; here
    /// everything is merged into one mesh on 17 bones. Made a little a frame, kept until the port is left.
    /// </summary>
    internal sealed class CitizenLooks
    {
        private const string Phase = "Citizens";
        private const string CharacterShader = "SyntyStudios/CustomCharacter";
        // A port with fewer people than this to copy borrows from the traders of other ports who dress the same.
        private const int EnoughDonors = 6;

        private sealed class Donor
        {
            internal string Name;
            internal bool Female;
            internal Material Material;
            internal readonly List<SkinnedMeshRenderer> Head = new List<SkinnedMeshRenderer>();
            internal readonly List<SkinnedMeshRenderer> Top = new List<SkinnedMeshRenderer>();
            internal readonly List<SkinnedMeshRenderer> Legs = new List<SkinnedMeshRenderer>();
            // A cape and two hands are no top: without the piece that covers the body, nobody is dressed in it.
            internal bool HasTorso, HasHips;
            internal bool Whole => Head.Count > 0 && HasTorso && HasHips;
        }

        private readonly CitizenPartReader _reader = new CitizenPartReader();
        private readonly List<Donor> _donors = new List<Donor>();
        private readonly HashSet<string> _made = new HashSet<string>();
        private readonly System.Random _random;
        private Material _palette;

        internal List<CitizenLook> Ready { get; } = new List<CitizenLook>();
        internal int Donors => _donors.Count;
        internal int PartsRead => _reader.Count;

        internal CitizenLooks(System.Random random) { _random = random; }

        internal void Destroy()
        {
            foreach (var look in Ready)
            {
                if (look.Mesh) UnityEngine.Object.Destroy(look.Mesh);
                if (look.Material) UnityEngine.Object.Destroy(look.Material);
            }
            Ready.Clear();
            _donors.Clear();
            _reader.Destroy();
        }

        /// <summary>
        /// Finds the people to copy around <paramref name="port"/> and makes looks until there are
        /// <paramref name="count"/>; each step of the enumerator is a small piece of work. Called again when more are wanted.
        /// </summary>
        internal IEnumerator Make(PortDude port, float radius, int count)
        {
            if (_donors.Count == 0)
            {
                var find = FindDonors(port, radius);
                while (find.MoveNext())
                    yield return null;
            }
            if (_donors.Count == 0)
            {
                CrewDebugLog.Debug(Phase, "Nobody here to model citizens on.");
                yield break;
            }

            for (int attempt = 0; Ready.Count < count && attempt < count * 4; attempt++)
            {
                var make = MakeOne();
                while (make.MoveNext())
                    yield return null;
            }
            CrewDebugLog.Debug(Phase, Ready.Count + " looks from " + _donors.Count + " people (" + _reader.Count + " meshes read), colours '"
                + (_palette ? _palette.name : "?") + "'.");
        }

        private IEnumerator FindDonors(PortDude port, float radius)
        {
            Vector3 centre = port.transform.position;
            var near = UnityEngine.Object.FindObjectsOfType<PsychoticLab.CharacterCustomizer>();
            yield return null;
            foreach (var c in near)
            {
                if (c && (c.transform.position - centre).sqrMagnitude <= radius * radius && IsTownsfolk(c.transform))
                {
                    AddDonor(c.gameObject);
                    yield return null;
                }
            }
            // The colours most people here wear.
            _palette = _donors.GroupBy(d => d.Material).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();

            if (_donors.Count < EnoughDonors && Port.ports != null)
            {
                foreach (var other in Port.ports)
                {
                    var dude = GamePorts.IsReal(other) ? other.GetDude() : null;
                    if (!dude || dude == port)
                        continue;
                    var c = dude.GetComponentInChildren<PsychoticLab.CharacterCustomizer>(true);
                    if (!c)
                        continue;
                    int before = _donors.Count;
                    AddDonor(c.gameObject);
                    if (_donors.Count > before)
                    {
                        // Only those who dress like the locals (the region's shared material), when there are locals.
                        if (!_palette)
                            _palette = _donors[before].Material;
                        else if (_donors[before].Material != _palette)
                            _donors.RemoveAt(before);
                    }
                    yield return null;
                }
            }
        }

        // The game's people, not the player's body nor the crew's (copies the Player Model mod makes).
        private static bool IsTownsfolk(Transform t)
        {
            for (; t; t = t.parent)
                if (t.name.StartsWith("VC_", StringComparison.Ordinal) || t.name.IndexOf("Player", StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;
            return true;
        }

        private void AddDonor(GameObject body)
        {
            var donor = new Donor { Name = body.transform.parent ? body.transform.parent.name : body.name };
            foreach (var r in body.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                // Away from their port a trader's whole object is off, so "on" is up to the body itself.
                if (!r.enabled || !r.sharedMesh || !IsOn(r.transform, body.transform))
                    continue;
                var material = r.sharedMaterial;
                if (!material || !material.shader || material.shader.name != CharacterShader)
                    return;   // the generic black material takes no colours
                donor.Material = material;
                string n = r.name;
                switch (CitizenClothes.Of(n))
                {
                    case CitizenPiece.Head:
                        donor.Head.Add(r);
                        if (Has(n, "Head_Female")) donor.Female = true;
                        break;
                    case CitizenPiece.Top:
                        donor.Top.Add(r);
                        donor.HasTorso |= CitizenClothes.IsTorso(n);
                        break;
                    case CitizenPiece.Legs:
                        donor.Legs.Add(r);
                        donor.HasHips |= CitizenClothes.IsHips(n);
                        break;
                    default:
                        CrewDebugLog.Debug(Phase, "Left out '" + n + "' of " + donor.Name + ": not known where it is worn.");
                        break;
                }
            }
            if (donor.Whole)
                _donors.Add(donor);
        }

        private static bool Has(string name, string piece) => name.IndexOf(piece, StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool IsOn(Transform t, Transform upTo)
        {
            for (; t && t != upTo; t = t.parent)
                if (!t.gameObject.activeSelf)
                    return false;
            return true;
        }

        private IEnumerator MakeOne()
        {
            var head = _donors[_random.Next(_donors.Count)];
            var same = _donors.Where(d => d.Female == head.Female).ToList();
            var top = same[_random.Next(same.Count)];
            var legs = same[_random.Next(same.Count)];
            string key = _donors.IndexOf(head) + "/" + _donors.IndexOf(top) + "/" + _donors.IndexOf(legs);
            // Few people here: the same clothes again are fine in other colours.
            if (!_made.Add(key) && _made.Count < _donors.Count)
                yield break;

            var parts = new List<CitizenPart>();
            foreach (var r in head.Head.Concat(top.Top).Concat(legs.Legs))
            {
                bool read = r && !_reader.Has(r.sharedMesh);
                var part = r ? _reader.Read(r) : null;
                if (part != null)
                    parts.Add(part);
                if (read)
                    yield return null;
            }
            if (parts.Count == 0)
                yield break;

            Ready.Add(new CitizenLook
            {
                Mesh = Merge(parts),
                Material = Tint(_palette ? _palette : head.Material),
                Female = head.Female,
                // As the game sizes its own people: women about 0.9 to 0.96 of the model, men up to full size.
                Scale = head.Female ? Range(0.89f, 0.95f) : Range(0.94f, 1.01f),
                Source = head.Name + " / " + top.Name + " / " + legs.Name,
            });
            yield return null;
        }

        private static Mesh Merge(List<CitizenPart> parts)
        {
            int vertices = parts.Sum(p => p.Vertices.Length), indices = parts.Sum(p => p.Triangles.Length);
            var v = new Vector3[vertices];
            var normals = new Vector3[vertices];
            var uv = new Vector2[vertices];
            var weights = new BoneWeight[vertices];
            var triangles = new int[indices];
            int atV = 0, atI = 0;
            foreach (var p in parts)
            {
                int n = p.Vertices.Length;
                Array.Copy(p.Vertices, 0, v, atV, n);
                Array.Copy(p.Normals, 0, normals, atV, n);
                Array.Copy(p.Uv, 0, uv, atV, n);
                Array.Copy(p.Weights, 0, weights, atV, n);
                for (int i = 0; i < p.Triangles.Length; i++)
                    triangles[atI + i] = p.Triangles[i] + atV;
                atV += n;
                atI += p.Triangles.Length;
            }
            var mesh = new Mesh { name = "VC_CitizenMesh" };
            if (vertices > 65000)
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.vertices = v;
            mesh.normals = normals;
            mesh.uv = uv;
            mesh.boneWeights = weights;
            mesh.bindposes = CitizenRig.Bindposes;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);   // the graphics card's copy is all that's needed
            return mesh;
        }

        private static readonly Color[] HairColours =
        {
            new Color(0.10f, 0.08f, 0.07f), new Color(0.22f, 0.14f, 0.09f), new Color(0.36f, 0.24f, 0.15f),
            new Color(0.47f, 0.31f, 0.17f), new Color(0.55f, 0.53f, 0.50f), new Color(0.33f, 0.16f, 0.09f),
        };

        // The port's colours, shifted: cloth the most, leather a little, skin barely.
        private Material Tint(Material from)
        {
            var m = new Material(from) { name = "VC_CitizenColours" };
            Shift(m, "_Color_Primary", 0.09f, 0.35f, 0.28f);
            Shift(m, "_Color_Secondary", 0.09f, 0.35f, 0.28f);
            Shift(m, "_Color_Leather_Primary", 0.02f, 0.15f, 0.25f);
            Shift(m, "_Color_Leather_Secondary", 0.02f, 0.15f, 0.25f);
            Shift(m, "_Color_Skin", 0.008f, 0.08f, 0.12f);
            if (_random.NextDouble() < 0.7 && m.HasProperty("_Color_Hair"))
                m.SetColor("_Color_Hair", HairColours[_random.Next(HairColours.Length)]);
            // Now and then the two cloth colours the other way round.
            if (_random.NextDouble() < 0.3 && m.HasProperty("_Color_Primary") && m.HasProperty("_Color_Secondary"))
            {
                var c = m.GetColor("_Color_Primary");
                m.SetColor("_Color_Primary", m.GetColor("_Color_Secondary"));
                m.SetColor("_Color_Secondary", c);
            }
            return m;
        }

        private void Shift(Material m, string property, float hue, float saturation, float value)
        {
            if (!m.HasProperty(property))
                return;
            var c = m.GetColor(property);
            Color.RGBToHSV(c, out float h, out float s, out float v);
            h = Mathf.Repeat(h + Range(-hue, hue), 1f);
            s = Mathf.Clamp01(s * (1f + Range(-saturation, saturation * 0.5f)));
            v = Mathf.Clamp(v * (1f + Range(-value, value)), 0.06f, 0.95f);
            var shifted = Color.HSVToRGB(h, s, v);
            shifted.a = c.a;
            m.SetColor(property, shifted);
        }

        private float Range(float lo, float hi) => lo + (float)_random.NextDouble() * (hi - lo);
    }
}
