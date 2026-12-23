using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Single Island Depth Charts (docs/NavigatorMaps.md 12): the survey format and the pure rules.</summary>
    [TestFixture]
    public class DepthChartTests
    {
        /// <summary>A small island: a hill in the middle, a shelf, deep water beyond the seabed model, a little town.</summary>
        private static IslandSurvey SampleSurvey()
        {
            int nx = 23, nz = 17;
            var h = new float[nx * nz];
            var rng = new Random(7);
            for (int iz = 0; iz < nz; iz++)
                for (int ix = 0; ix < nx; ix++)
                {
                    float dx = ix - 11, dz = iz - 8;
                    float r = (float)Math.Sqrt(dx * dx + dz * dz);
                    // Beyond the model at the corners (the per-row trim), with a few holes inside it too.
                    bool known = r < 10.5f && !(ix == 4 && iz == 8) && !(ix == 12 && iz == 2);
                    h[iz * nx + ix] = known ? 60f - r * 7.3f + (float)rng.NextDouble() * 0.37f : float.NaN;
                }
            var town = new byte[9 * 5];
            for (int i = 0; i < town.Length; i++) town[i] = (byte)(i % 3);
            return new IslandSurvey
            {
                Meta = new IslandSurveyMeta
                {
                    island = 26, name = "island 26 Lagoon Temple", region = "Region Medi", tides_mod = true,
                    tide_magnitude = 3.2f, tide_offset = 0.4f, seabed_floor = -21.5f, cell = 5f,
                    summit = new[] { 0f, 0f, 60.2f },
                    poi = new Dictionary<string, float[]> { { "port_trader", new[] { 12.5f, -40f } }, { "tavern", new[] { 3f, 7.5f } } },
                },
                X0 = -55f, Z0 = -40f, Nx = nx, Nz = nz, Heights = h,
                Town = town, TownW = 9, TownH = 5, TownX0 = -10f, TownZ1 = 12f, TownRes = 2f,
            };
        }

        [Test]
        public void SurveyRoundTripsWithinQuantization()
        {
            var s = SampleSurvey();
            byte[] blob = IslandSurveyCodec.Encode(s);
            Assert.That(blob.Take(4).ToArray(), Is.EqualTo(new[] { (byte)'S', (byte)'V', (byte)'C', (byte)'S' }));
            Assert.That(blob[4], Is.EqualTo((byte)IslandSurveyCodec.Version));

            var back = IslandSurveyCodec.FromBase64(Convert.ToBase64String(blob));
            Assert.That((back.Nx, back.Nz, back.X0, back.Z0, back.Cell), Is.EqualTo((s.Nx, s.Nz, s.X0, s.Z0, s.Cell)));
            for (int i = 0; i < s.Heights.Length; i++)
            {
                float a = s.Heights[i], b = back.Heights[i];
                if (float.IsNaN(a)) { Assert.That(float.IsNaN(b), "cell " + i + " stays unknown"); continue; }
                // 0.1 m steps up to 5 m (half a step either way), 1 m steps above.
                Assert.That(b, Is.EqualTo(a).Within(a <= IslandSurveyCodec.QuantSplit ? 0.0501f : 0.501f), "cell " + i);
            }
            Assert.That(back.Town, Is.EqualTo(s.Town), "the town raster is exact");
            Assert.That((back.TownW, back.TownH, back.TownX0, back.TownZ1, back.TownRes), Is.EqualTo((9, 5, -10f, 12f, 2f)));
            var m = back.Meta;
            Assert.That((m.island, m.name, m.region, m.tides_mod, m.tide_magnitude, m.tide_offset, m.seabed_floor),
                Is.EqualTo((26, "island 26 Lagoon Temple", "Region Medi", true, 3.2f, 0.4f, -21.5f)));
            Assert.That(m.summit, Is.EqualTo(new[] { 0f, 0f, 60.2f }));
            Assert.That(back.TryPoi("port_trader", out float px, out float pz) && px == 12.5f && pz == -40f);
            Assert.That(back.TryPoi("shipyard_npc", out _, out _), Is.False);

            // Encoding what was decoded gives the same bytes: nothing drifts across saves.
            Assert.That(IslandSurveyCodec.Encode(back), Is.EqualTo(blob));
        }

        [Test]
        public void SurveyWithNoTownOrKnownCellsRoundTrips()
        {
            var s = new IslandSurvey { Nx = 3, Nz = 2, Heights = Enumerable.Repeat(float.NaN, 6).ToArray() };
            var back = IslandSurveyCodec.Decode(IslandSurveyCodec.Encode(s));
            Assert.That(back.Heights.All(float.IsNaN));
            Assert.That(back.TownW * back.TownH, Is.EqualTo(0));
            Assert.That(back.Sample(0f, 0f), Is.EqualTo(back.Meta.seabed_floor), "unknown water is the floor");
        }

        [Test]
        public void CorruptSurveysAreRefused()
        {
            var blob = IslandSurveyCodec.Encode(SampleSurvey());
            Assert.Throws<FormatException>(() => IslandSurveyCodec.Decode(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }));
            var newer = (byte[])blob.Clone();
            newer[4] = 2;
            Assert.Throws<FormatException>(() => IslandSurveyCodec.Decode(newer), "a newer version");
            var damaged = (byte[])blob.Clone();
            damaged[damaged.Length - 1] ^= 0xFF;
            Assert.Throws<FormatException>(() => IslandSurveyCodec.Decode(damaged), "checksum");
        }

        [TestCase(-12.34f, -123)]
        [TestCase(-0.25f, -2)] // half a step rounds to even, as numpy does
        [TestCase(4.96f, 50)]
        [TestCase(5f, 50)]
        [TestCase(5.4f, 50)]
        [TestCase(7.6f, 53)]
        [TestCase(250.2f, 295)]
        public void HeightsAreQuantizedFinerNearTheSea(float h, int q)
        {
            Assert.That(IslandSurveyCodec.Quantize(h), Is.EqualTo(q));
            Assert.That(IslandSurveyCodec.Dequantize(q), Is.EqualTo(h).Within(h <= 5f ? 0.051f : 0.51f));
        }

        [Test]
        public void SampleAndTownLookups()
        {
            var s = SampleSurvey();
            float centre = s.Filled(11, 8);
            Assert.That(s.Sample(s.X0 + 11 * 5f, s.Z0 + 8 * 5f), Is.EqualTo(centre).Within(1e-4f));
            Assert.That(s.Sample(s.X0 + 11.5f * 5f, s.Z0 + 8 * 5f), Is.EqualTo((centre + s.Filled(12, 8)) / 2f).Within(1e-4f));
            Assert.That(s.Sample(-10000f, 0f), Is.EqualTo(-21.5f), "off the grid: the floor");
            // Row 0 is the north edge: (TownX0, TownZ1) is the top-left pixel.
            Assert.That(s.TownAt(-9.9f, 11.9f), Is.EqualTo(s.Town[0]));
            Assert.That(s.TownAt(-9.9f + 0.5f, 11.9f - 0.5f), Is.EqualTo(s.Town[1 * 9 + 1]));
            Assert.That(s.TownAt(-20f, 0f), Is.EqualTo(0));
        }

        // ------------------------------------------------------------------ eligibility

        [TestCase(false, false, false, false)]
        [TestCase(true, false, false, true)]
        [TestCase(false, true, false, true)]
        [TestCase(false, false, true, true)]
        public void IslandsListedWhenVisitedHereOrSurveyed(bool visited, bool here, bool surveyed, bool listed) =>
            Assert.That(DepthChartRules.Listed(visited, here, surveyed), Is.EqualTo(listed));

        [Test]
        public void ChartingNeedsTheVesselThereOrAStoredSurvey()
        {
            // Visited long ago, no survey, lying elsewhere: listed but refused.
            Assert.That(DepthChartRules.Refusal(mooredThere: false, hasSurvey: false), Is.EqualTo(DepthChartRefusal.NotMooredThere));
            Assert.That(DepthChartRules.CanChart(false, false), Is.False);
            // Moored there with no survey: the survey is taken first.
            Assert.That(DepthChartRules.CanChart(true, false) && DepthChartRules.NeedsSurvey(true, false));
            // A stored survey: charted from anywhere, never resampled (even moored there).
            Assert.That(DepthChartRules.CanChart(false, true) && !DepthChartRules.NeedsSurvey(false, true));
            Assert.That(DepthChartRules.NeedsSurvey(true, true), Is.False);
            // A survey from before caverns were looked for: taken again when moored there, used as it is elsewhere.
            Assert.That(DepthChartRules.NeedsSurvey(true, true, cavernsRead: false));
            Assert.That(DepthChartRules.NeedsSurvey(false, true, cavernsRead: false), Is.False);
        }

        // ------------------------------------------------------------------ questions

        private static readonly string[] AllQuestions =
            { "kind", "paper", "island", "tide", "wind", "islands", "coast", "names", "track", "history", "reckoning", "current", "grid", "pencil" };

        [Test]
        public void KindDecidesWhichQuestionsFollow()
        {
            var nav = new NavigatorMapSettings();
            Assert.That(AllQuestions.Where(q => DepthChartRules.Asks(nav, q, tidesInstalled: true)),
                Is.EqualTo(new[] { "kind", "paper", "islands", "coast", "names", "track", "history", "reckoning", "current", "grid", "pencil" }),
                "a navigation chart asks what it always did, after the kind");
            var depth = new NavigatorMapSettings { kind = NavigatorMapKind.IslandDepth };
            Assert.That(AllQuestions.Where(q => DepthChartRules.Asks(depth, q, tidesInstalled: true)), Is.EqualTo(new[] { "kind", "paper", "island", "tide", "wind" }));
            Assert.That(AllQuestions.Where(q => DepthChartRules.Asks(depth, q, tidesInstalled: false)), Is.EqualTo(new[] { "kind", "paper", "island", "wind" }),
                "no tide without Simple Tides");
            Assert.That((depth.tide, depth.wind), Is.EqualTo((DepthChartTide.Low, DepthChartWind.Moderate)), "the defaults offered");
            Assert.That(new NavigatorMapSettings().kind, Is.EqualTo(NavigatorMapKind.Navigation), "older maps are navigation charts");
        }

        // ------------------------------------------------------------------ tide, wind, shading

        [Test]
        public void TideDatumFollowsSimpleTides()
        {
            Assert.That(DepthChartRules.Datum(DepthChartTide.Low, true, 3f, 0.5f), Is.EqualTo(-2.5f));
            Assert.That(DepthChartRules.Datum(DepthChartTide.Mid, true, 3f, 0.5f), Is.EqualTo(-1f));
            Assert.That(DepthChartRules.Datum(DepthChartTide.High, true, 3f, 0.5f), Is.EqualTo(0.5f));
            Assert.That(DepthChartRules.Datum(DepthChartTide.Low, false, 3f, 0.5f), Is.EqualTo(0f), "without the mod: the default sea");
        }

        [Test]
        public void TidesComeFromTheRegionNowNotTheSurvey()
        {
            // Surveyed before Simple Tides was installed: the region's tides apply, and the island is where the mod sets it.
            var before = new IslandSurveyMeta { island = 26, region = "Region Emerald Lagoon", tides_mod = false };
            var t = DepthChartRules.TidesNow(before, true, true, 1.3f, 0.4f, -0.42f);
            Assert.That((t.On, t.Magnitude, t.Offset), Is.EqualTo((true, 1.3f, 0.4f)));
            Assert.That(t.GroundLowered, Is.EqualTo(-0.42f), "set up by 0.42 m since the survey");

            // The mod still not there, or its region unknown: the default sea.
            Assert.That(DepthChartRules.TidesNow(before, false, false, 0f, 0f, 0f), Is.EqualTo(new DepthChartTides()));
            Assert.That(DepthChartRules.TidesNow(before, true, false, 0f, 0f, 0f).On, Is.False);

            // Surveyed with it and since taken out: no tides, and the island back where the game puts it.
            var with = new IslandSurveyMeta { island = 26, tides_mod = true, tide_magnitude = 3f, tide_offset = 0.5f, island_offset = -0.42f };
            t = DepthChartRules.TidesNow(with, false, false, 0f, 0f, 0f);
            Assert.That(t.On, Is.False);
            Assert.That(t.GroundLowered, Is.EqualTo(0.42f));

            // A region the tables no longer list keeps what the survey noted; changed tables win.
            t = DepthChartRules.TidesNow(with, true, false, 0f, 0f, -0.42f);
            Assert.That((t.On, t.Magnitude, t.Offset, t.GroundLowered), Is.EqualTo((true, 3f, 0.5f, 0f)));
            Assert.That(DepthChartRules.TidesNow(with, true, true, 2f, 0.1f, -0.42f).Magnitude, Is.EqualTo(2f));

            // An older survey with the mod didn't note the island's offset: taken as unchanged.
            with.island_offset = null;
            Assert.That(DepthChartRules.TidesNow(with, true, true, 2f, 0.1f, -0.42f).GroundLowered, Is.EqualTo(0f));
        }

        [Test]
        public void SurveyKeepsTheIslandOffset()
        {
            var s = SampleSurvey();
            Assert.That(IslandSurveyCodec.Decode(IslandSurveyCodec.Encode(s)).Meta.island_offset, Is.Null, "not noted stays not noted");
            s.Meta.island_offset = -0.42f;
            Assert.That(IslandSurveyCodec.Decode(IslandSurveyCodec.Encode(s)).Meta.island_offset, Is.EqualTo(-0.42f).Within(1e-5f));
            s.Meta.island_offset = 0f;
            Assert.That(IslandSurveyCodec.Decode(IslandSurveyCodec.Encode(s)).Meta.island_offset, Is.EqualTo(0f));
        }

        // Float points at the corners of a 12 m x 4 m hull and one amidships, 0.5 m under the origin.
        private static readonly float[][] Floats =
        {
            new[] { -2f, -0.5f, -6f, 1f }, new[] { 2f, -0.5f, -6f, 1f }, new[] { -2f, -0.5f, 6f, 1f }, new[] { 2f, -0.5f, 6f, 1f }, new[] { 0f, -0.5f, 0f, 2f },
        };

        [Test]
        public void RestingOnAnEvenKeel()
        {
            // Lift = 1000 x g x depth x multiplier, weight = mass x g: 9,000 kg on a multiplier of 10 is 0.9 m over the points.
            var trim = RestingTrim.Solve(9000f, new[] { 0f, -0.8f, 0f }, Floats, 10f);
            Assert.That(trim, Is.Not.Null);
            Assert.That(trim.Waterline, Is.EqualTo(0.4f).Within(1e-3f));
            Assert.That(trim.LeanDegrees, Is.EqualTo(0f).Within(0.05f));
            Assert.That(trim.Depth(0f, -2f, 0f), Is.EqualTo(2.4f).Within(1e-3f), "the keel 2 m down");
            // A tonne of cargo amidships: 0.1 m deeper.
            Assert.That(RestingTrim.Solve(10000f, new[] { 0f, -0.8f, 0f }, Floats, 10f).Depth(0f, -2f, 0f), Is.EqualTo(2.5f).Within(1e-3f));
        }

        [Test]
        public void RightingStiffnessOfABox()
        {
            // Small heel: g x (mass x sum of k x^2 + mass x (points' height - centre's)): k = 10,000 x weight share / 9,000,
            // so sum k x^2 = 10,000 x (4/6) x 4 / 9,000 = 2.963 m, and the centre lies 0.3 m under the points.
            float k = RestingTrim.RightingStiffness(9000f, new[] { 0f, -0.8f, 0f }, Floats, 10f, 3f);
            Assert.That(k, Is.EqualTo(9000f * 9.81f * (2.963f + 0.3f)).Within(0.01f * k));
            // Weight up high makes her tender. At 12 degrees the springs' arm shrinks by the cosine: 2.963 cos 12 - 2.0.
            Assert.That(RestingTrim.RightingStiffness(9000f, new[] { 0f, 1.5f, 0f }, Floats, 10f),
                Is.EqualTo(9000f * 9.81f * (2.963f * (float)Math.Cos(12 * Math.PI / 180) - 2.0f)).Within(0.01f * 9000f * 9.81f));
        }

        [TestCase(0.4f, -0.8f, -1.2f, 9000f)]
        [TestCase(0.1f, 0.6f, 2.5f, 4000f)] // light and trimmed by the bow: the stern points come out of the water
        public void RestingBalancesLiftAndMoments(float cx, float cy, float cz, float mass)
        {
            var trim = RestingTrim.Solve(mass, new[] { cx, cy, cz }, Floats, 10f);
            Assert.That(trim, Is.Not.Null);
            Assert.That(trim.LeanDegrees, Is.GreaterThan(0.5f));
            double lift = 0, heel = 0, pitch = 0;
            foreach (var p in Floats)
            {
                double f = 10000.0 * p[3] / 6 * Math.Max(0f, trim.Depth(p[0], p[1], p[2]));
                double rx = p[0] - cx, ry = p[1] - cy, rz = p[2] - cz;
                lift += f;
                // (r x n) f, n the sky's direction: nothing left about either level axis.
                pitch += f * (ry * trim.UpZ - rz * trim.UpY);
                heel += f * (rx * trim.UpY - ry * trim.UpX);
            }
            Assert.That(lift, Is.EqualTo(mass).Within(mass * 1e-3));
            Assert.That(pitch / mass, Is.EqualTo(0).Within(2e-3));
            Assert.That(heel / mass, Is.EqualTo(0).Within(2e-3));
            // Deeper towards the weight.
            Assert.That(trim.Depth(0f, -2f, 6f * Math.Sign(cz)), Is.GreaterThan(trim.Depth(0f, -2f, -6f * Math.Sign(cz))));
        }

        [Test]
        public void NoRestingStateWithoutFlotation()
        {
            Assert.That(RestingTrim.Solve(9000f, new[] { 0.3f, -0.8f, 0f }, Floats, 10f).UpX, Is.LessThan(0f), "weight to starboard (+x) puts the starboard side down");
            Assert.That(RestingTrim.Solve(9000f, new[] { 0f, 0f, 0f }, Floats, 0f), Is.Null, "sunk: the multiplier is 0");
            Assert.That(RestingTrim.Solve(9000f, new[] { 0f, 0f, 0f }, new float[0][], 10f), Is.Null);
            Assert.That(RestingTrim.Solve(9000f, new[] { 30f, 0f, 0f }, Floats, 10f), Is.Null, "the weight far outside the hull capsizes her");
        }

        [TestCase(DepthChartWind.Light, 0.35f, 0.6f)]
        [TestCase(DepthChartWind.Moderate, 0.7f, 1.2f)]
        [TestCase(DepthChartWind.Strong, 1.2f, 2.0f)]
        [TestCase(DepthChartWind.Storm, 1.75f, 3.0f)]
        public void WindTroughs(DepthChartWind wind, float typical, float worst)
        {
            DepthChartRules.Troughs(wind, out float t, out float w);
            Assert.That((t, w), Is.EqualTo((typical, worst)));
        }

        [Test]
        public void ShadingForADraft()
        {
            // Datum -1 (mid tide), draft 1.75, moderate wind: aground under 2.45 m, likely under 2.95 m.
            Assert.That(DepthChartRules.Shade(-0.5f, -1f, 1.75f, DepthChartWind.Moderate, out _), Is.EqualTo(DepthChartShade.Land));
            Assert.That(DepthChartRules.Shade(-3f, -1f, 1.75f, DepthChartWind.Moderate, out _), Is.EqualTo(DepthChartShade.Aground));
            Assert.That(DepthChartRules.Shade(-3.7f, -1f, 1.75f, DepthChartWind.Moderate, out _), Is.EqualTo(DepthChartShade.LikelyAground));
            Assert.That(DepthChartRules.Shade(-4.5f, -1f, 1.75f, DepthChartWind.Moderate, out int band), Is.EqualTo(DepthChartShade.Water));
            Assert.That(band, Is.EqualTo(1), "3.5 m deep: the 2-4 m band");
            DepthChartRules.Shade(-40f, -1f, 1.75f, DepthChartWind.Moderate, out band);
            Assert.That(band, Is.EqualTo(DepthChartRules.DeepBand), "10 m and more");
            Assert.That(DepthChartRules.Shade(-3.7f, -1f, 1.75f, DepthChartWind.Storm, out _), Is.EqualTo(DepthChartShade.Aground), "a storm's troughs");
        }

        [Test]
        public void HullOutlineIsTheConvexHull()
        {
            var pts = new List<float[]>
            {
                new[] { -1f, -4f }, new[] { 1f, -4f }, new[] { 1.5f, 0f }, new[] { 0f, 5f }, new[] { -1.5f, 0f },
                new[] { 0f, 0f }, new[] { 0.5f, 1f }, new[] { -1f, -4f },
            };
            var hull = DepthChartRules.ConvexHull(pts);
            Assert.That(hull.Length, Is.EqualTo(10), "five corners; inner points and duplicates dropped");
            double area = 0;
            for (int i = 0; i < hull.Length / 2; i++)
            {
                int j = (i + 1) % (hull.Length / 2);
                area += hull[2 * i] * hull[2 * j + 1] - hull[2 * j] * hull[2 * i + 1];
            }
            Assert.That(area, Is.GreaterThan(0), "counter-clockwise");
        }

        // ------------------------------------------------------------------ the map record

        [Test]
        public void DepthChartsCarryNoTrackAndAreNeverUpdated()
        {
            var map = new NavigatorMapSaveData
            {
                settings = new NavigatorMapSettings { kind = NavigatorMapKind.IslandDepth },
                depth = new NavigatorDepthChartSaveData { islandKey = "scene:26", draft = 1.75f },
            };
            var track = new List<NavigatorShipLogEntrySaveData>
            {
                new NavigatorShipLogEntrySaveData { localDay = 1, latitudeSum = 0f, latitudeCount = 1, longitudeSum = 0f, longitudeCount = 1 },
            };
            var islands = new[] { new KnownIsland { Key = "scene:26", Latitude = 0f, Longitude = 0f } };
            NavigatorMapRules.DrawFully(map, track, islands, 0);
            Assert.That(map.fixes.Count + map.islands.Count + map.reckoning.Count, Is.EqualTo(0));
            Assert.That(NavigatorMapRules.PendingAdditions(map, track, islands).Count, Is.EqualTo(0));
            Assert.That(NavigatorMapRules.IsDepthChart(map) && !NavigatorMapRules.IsDepthChart(new NavigatorMapSaveData()));
        }

        [Test]
        public void DepthChartsAndSurveysRoundTripInTheSave()
        {
            string survey = IslandSurveyCodec.ToBase64(SampleSurvey());
            var data = new VirtualCrewSaveData
            {
                navigatorMaps = new List<NavigatorMapSaveData>
                {
                    new NavigatorMapSaveData
                    {
                        instanceId = 77,
                        settings = new NavigatorMapSettings { kind = NavigatorMapKind.IslandDepth, tide = DepthChartTide.High, wind = DepthChartWind.Storm, paper = NavigatorMapPaper.Huge },
                        depth = new NavigatorDepthChartSaveData { islandKey = "scene:26", islandName = "Lagoon Temple", vesselName = "BOAT dhow", draft = 1.75f, hullOutline = new[] { 0f, 5f, -1.5f, 0f, 1.5f, 0f }, frameX = 310f, frameZ = -42f, frameHeight = 240f },
                    },
                },
                islandSurveys = new Dictionary<string, string> { { "scene:26", survey } },
            };
            string json = ModSaveIO.ToJson(data);
            var back = ModSaveIO.FromJson(json);
            Assert.That(ModSaveIO.ToJson(back), Is.EqualTo(json), "lossless");
            var map = back.navigatorMaps.Single();
            Assert.That((map.settings.kind, map.settings.tide, map.settings.wind, map.settings.paper),
                Is.EqualTo((NavigatorMapKind.IslandDepth, DepthChartTide.High, DepthChartWind.Storm, NavigatorMapPaper.Huge)));
            Assert.That((map.depth.islandKey, map.depth.islandName, map.depth.vesselName, map.depth.draft), Is.EqualTo(("scene:26", "Lagoon Temple", "BOAT dhow", 1.75f)));
            Assert.That(map.depth.hullOutline, Is.EqualTo(new[] { 0f, 5f, -1.5f, 0f, 1.5f, 0f }));
            Assert.That((map.depth.frameX, map.depth.frameZ, map.depth.frameHeight), Is.EqualTo((310f, -42f, 240f)), "the frame");
            Assert.That(back.islandSurveys["scene:26"], Is.EqualTo(survey));
            Assert.That(IslandSurveyCodec.FromBase64(back.islandSurveys["scene:26"]).Nx, Is.EqualTo(23));
        }

        [Test]
        public void CoastlinesRoundTripInTheSave()
        {
            var data = new VirtualCrewSaveData
            {
                coastlines = new List<CoastlineSaveData>
                {
                    new CoastlineSaveData { index = 1, positionKey = "-1171,1463", anchorOffset = new[] { 12.5f, -3f }, groundRule = 1,
                        polygons = { new[] { 0f, 0f, 0.01f, 0f, 0.01f, 0.02f }, new[] { -0.05f, 0.1f, 0f, 0.1f, 0f, 0.125f } } },
                },
            };
            string json = ModSaveIO.ToJson(data);
            var back = ModSaveIO.FromJson(json);
            Assert.That(ModSaveIO.ToJson(back), Is.EqualTo(json), "lossless");
            var coast = back.coastlines.Single();
            Assert.That((coast.index, coast.positionKey, coast.groundRule), Is.EqualTo((1, "-1171,1463", 1)));
            Assert.That(coast.polygons.Count, Is.EqualTo(2));
            Assert.That(coast.polygons[1], Is.EqualTo(new[] { -0.05f, 0.1f, 0f, 0.1f, 0f, 0.125f }));
            Assert.That(ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData())).coastlines, Is.Null, "a save without any");
        }

        [Test]
        public void VesselLabel_ReadsTheGamesObjectNames()
        {
            Assert.That(DepthChartRules.VesselLabel("BOAT dhow large (30)"), Is.EqualTo("Large dhow"));
            Assert.That(DepthChartRules.VesselLabel("BOAT junk medium (80)"), Is.EqualTo("Medium junk"));
            Assert.That(DepthChartRules.VesselLabel("BOAT medi small (40)"), Is.EqualTo("Small medi"));
            Assert.That(DepthChartRules.VesselLabel("cog"), Is.EqualTo("Cog"));
            Assert.That(DepthChartRules.VesselLabel(null), Is.EqualTo("Our vessel"));
        }

        // ------------------------------------------------------------------ harbours under rock

        /// <summary>
        /// A 40 m hill, 24 by 20 cells in deep water. Under it a hall 10 m deep with its roof 30 m up, reached from the west
        /// through a passage of <paramref name="passageRoof"/> metres; a dry floor at the hall's east end; and a sealed pool.
        /// </summary>
        private static IslandSurvey Grotto(float passageRoof = 30f)
        {
            int nx = 30, nz = 26;
            float[] Grid() => Enumerable.Repeat(float.NaN, nx * nz).ToArray();
            var s = new IslandSurvey { Nx = nx, Nz = nz, Heights = Grid(), Under = Grid(), Roof = Grid() };
            s.Meta.seabed_floor = -20f;
            s.Meta.caverns_read = true;
            void Fill(float[] g, int x0, int x1, int z0, int z1, float h)
            {
                for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++) g[z * nx + x] = h;
            }
            Fill(s.Heights, 3, 26, 3, 22, 40f);
            Fill(s.Under, 10, 19, 10, 15, -10f); Fill(s.Roof, 10, 19, 10, 15, 30f);
            Fill(s.Under, 20, 21, 10, 15, 2f); Fill(s.Roof, 20, 21, 10, 15, 30f);
            Fill(s.Under, 3, 9, 12, 13, -8f); Fill(s.Roof, 3, 9, 12, 13, passageRoof);
            Fill(s.Under, 5, 14, 17, 21, -5f); Fill(s.Roof, 5, 14, 17, 21, 20f);
            return s;
        }

        [Test]
        public void CavernsAreKeptOnlyWhereTheSeaRunsIn()
        {
            var s = Grotto();
            Assert.That(CoveredWater.Keep(s.Heights, s.Under, s.Roof, s.Nx, s.Nz), Is.EqualTo(60 + 12 + 14));
            Assert.That(s.Covered(15, 12) && s.Covered(21, 12) && s.Covered(3, 12), "the hall, its dry floor and the passage");
            Assert.That(s.Covered(8, 19), Is.False, "the sealed pool");

            // Cut off from the sea, or only an overhang's worth of water: nothing kept.
            s = Grotto();
            for (int x = 3; x <= 9; x++) for (int z = 12; z <= 13; z++) s.Roof[z * s.Nx + x] = s.Under[z * s.Nx + x] = float.NaN;
            Assert.That(CoveredWater.Keep(s.Heights, s.Under, s.Roof, s.Nx, s.Nz), Is.EqualTo(0));
        }

        [Test]
        public void AChartTakesTheRoofOffWhereTheMastsClear()
        {
            var s = Grotto(passageRoof: 15f);
            CoveredWater.Keep(s.Heights, s.Under, s.Roof, s.Nx, s.Nz);
            int hall = 12 * s.Nx + 15, hill = 20 * s.Nx + 24, wall = 12 * s.Nx + 22;

            var h = DepthChartRules.OpenWater(CoveredWater.LiftRoofs(s, 0f, 12f, out var lifted), s.Nx, s.Nz, 0f);
            Assert.That(lifted[hall] && h[hall] == -10f, "a small boat's chart shows the hall");
            Assert.That(h[hill], Is.EqualTo(40f), "the hill away from it as it is");
            Assert.That(h[12 * s.Nx + 21], Is.EqualTo(2f), "the dry floor");
            Assert.That(h[16 * s.Nx + 15], Is.EqualTo(CoveredWater.WallHeight), "the wall cut down");
            Assert.That(h[wall], Is.GreaterThan(0f));

            // Masts too tall for the passage: she can't get in, so the hall isn't water to her either.
            h = DepthChartRules.OpenWater(CoveredWater.LiftRoofs(s, 0f, 20f, out _), s.Nx, s.Nz, 0f);
            Assert.That(h[hall], Is.GreaterThan(0f));
            // High water takes headroom.
            CoveredWater.LiftRoofs(s, 2.5f, 12f, out lifted);
            Assert.That(lifted[12 * s.Nx + 5], Is.False);

            // No caverns: the survey as it is.
            s.Under = s.Roof = null;
            h = CoveredWater.LiftRoofs(s, 0f, 12f, out lifted);
            Assert.That(lifted == null && h[hall] == 40f && h[0] == -20f);
        }

        [Test]
        public void CavernsRoundTripAndOldSurveysHaveNone()
        {
            var s = Grotto();
            s.Under[12 * s.Nx + 15] = float.NaN; // deeper than was sounded
            var blob = IslandSurveyCodec.Encode(s);
            var back = IslandSurveyCodec.Decode(blob);
            Assert.That(back.Roof, Is.EqualTo(s.Roof));
            Assert.That(back.Under, Is.EqualTo(s.Under));
            Assert.That(back.Meta.caverns_read);
            Assert.That(IslandSurveyCodec.Encode(back), Is.EqualTo(blob));

            s.Under = s.Roof = null;
            back = IslandSurveyCodec.Decode(IslandSurveyCodec.Encode(s));
            Assert.That(back.Roof == null && back.Meta.caverns_read, "looked for, none found");
            Assert.That(IslandSurveyCodec.Decode(IslandSurveyCodec.Encode(SampleSurvey())).Meta.caverns_read, Is.False);
        }

        [Test]
        public void OpenWater_RaisesSunkGroundTheSeaCantReach()
        {
            // 5 x 5: sea round the edge, a ring of land, a pit in the middle below the datum.
            const float L = 3f, W = -4f;
            var h = new[]
            {
                W, W, W, W, W,
                W, L, L, L, W,
                W, L, -2f, L, W,
                W, L, L, L, W,
                W, W, W, W, W,
            };
            var open = DepthChartRules.OpenWater(h, 5, 5, -1f);
            Assert.That(open[12], Is.GreaterThan(-1f), "the pit is land");
            Assert.That(open[0], Is.EqualTo(W), "the sea is untouched");
            Assert.That(open[6], Is.EqualTo(L));
            // Open the ring on one side: the pit is sea again.
            h[11] = -3f;
            open = DepthChartRules.OpenWater(h, 5, 5, -1f);
            Assert.That(open[12], Is.EqualTo(-2f), "a channel lets the sea in");
        }

        [Test]
        public void FitFrameHeight_ShowsTheWholeSurveyWithRoom()
        {
            // A tall survey is held by its height; a wide one by its width over the frame's aspect.
            Assert.That(DepthChartRules.FitFrameHeight(1000f, 2000f, 1.2f), Is.EqualTo(2000f / DepthChartRules.FitRoom).Within(1e-3));
            Assert.That(DepthChartRules.FitFrameHeight(3000f, 1000f, 1.2f), Is.EqualTo(2500f / DepthChartRules.FitRoom).Within(1e-2));
        }

        [Test]
        public void ClampFrameHeight_KeepsBetweenAHarbourAndTheWholeIsland()
        {
            Assert.That(DepthChartRules.ClampFrameHeight(50f, 3000f), Is.EqualTo(DepthChartRules.MinFrameMetres));
            Assert.That(DepthChartRules.ClampFrameHeight(5000f, 3000f), Is.EqualTo(3000f));
            Assert.That(DepthChartRules.ClampFrameHeight(800f, 3000f), Is.EqualTo(800f));
            // A survey smaller than the closest framing: the whole of it, no closer.
            Assert.That(DepthChartRules.ClampFrameHeight(50f, 90f), Is.EqualTo(90f));
            Assert.That(DepthChartRules.ClampFrameCentre(-900f, -500f, 700f), Is.EqualTo(-500f));
            Assert.That(DepthChartRules.ClampFrameCentre(100f, -500f, 700f), Is.EqualTo(100f));
        }
    }
}
