using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// On a navigator map (an ocean map item with a record in <see cref="NavigatorMapService"/>): the face shows the
    /// navigator's drawing instead of the printed chart, the player can't ink it (only navigators draw on their maps),
    /// and it goes by "navigator's chart". Removing the component (or the mod) leaves an ordinary ocean map.
    /// </summary>
    internal sealed class NavigatorMapItem : MonoBehaviour
    {
        internal const int TextureSize = 1024;

        internal ShipItemFoldable Item { get; private set; }
        internal int InstanceId { get; private set; }
        internal NavigatorMapSaveData Record { get; private set; }

        private RenderTexture _texture;
        private Renderer _face;
        private Material _faceMaterial;
        private Material _sharedFace;
        private Texture _printed;
        private bool _dirty = true;
        private int _pencilRevision;
        private bool _wasUnfolded;
        // The game folds an item from a save at the end of its first frame; until then every map looks unfolded.
        private int _settledFrame;
        private static int _lastDrawn = -1;
        private MeshFilter _filter;

        // The sheet (docs/NavigatorMaps.md 2.2). The face is widened to the sheet's shape and the paper coloured
        // like the chart on every navigator map. A larger sheet: the game resets the item's own scale every frame and
        // its meshes can't be read to scale, so the sheet is a scaled stand-in child (the item's own renderer hidden),
        // the face and details are scaled as children, and the collider is widened.
        private const string PaperChildName = "VC paper";
        /// <summary>
        /// The face's height (and the game's charting layers over it) against the game's square face (0.784), and its
        /// centre's height on the sheet: the game sets it 0.012 up, and the top peeked over the sheet's curled edge.
        /// </summary>
        private const float FaceHeight = 0.985f;
        private const float FaceCentreY = 0.002f;
        private static readonly string[] FaceChildren = { "Quad", "chart texture", "chart button" };
        private bool _shaped;
        private float _paperScale = 1f;
        private GameObject _paper;
        private MeshFilter _paperFilter;
        private MeshRenderer _paperRenderer;
        private Renderer _sheet;
        private Material[] _sheetMaterials;
        private Material _paperMaterial;
        private cakeslice.Outline _outline;

        internal void Bind(NavigatorMapSaveData record)
        {
            Item = GetComponent<ShipItemFoldable>();
            Record = record;
            InstanceId = record != null ? record.instanceId : 0;
            if (Item != null)
            {
                Item.allowCharting = false;
                Item.name = NavigatorMapService.MapItemName;
                // Shown by the game when it is looked at, as any item's.
                if (record != null) Item.description = NavigatorMapRules.ChartName(record);
                // Paper is free from the charting kit: a navigator's chart is worth nothing at a trader.
                Item.value = 0;
                try { Item.UpdateLookText(); } catch { }
            }
            FindFace();
            MarkDirty();
            _settledFrame = Time.frameCount + 2;
        }

        internal void MarkDirty() => _dirty = true;

        private void FindFace()
        {
            if (_face)
                return;
            // The printed chart is the "Quad" child; the ink layer for the game's charting is "chart texture".
            foreach (var r in GetComponentsInChildren<MeshRenderer>(true))
                if (r && r.gameObject != gameObject && r.name == "Quad")
                    _face = r;
            if (!_face)
                return;
            _sharedFace = _face.sharedMaterial;
            _faceMaterial = _face.material; // an instance: other maps keep the printed chart
            _printed = _faceMaterial.mainTexture;
            foreach (var r in GetComponentsInChildren<MeshRenderer>(true))
                if (r && r.name == "chart texture")
                    r.enabled = false;
        }

        /// <summary>The face's texture: as wide as the face, and larger with the sheet so the ink keeps its size (a smaller sheet's shrinks a little).</summary>
        private int TextureHeight => SheetHeight(PaperScaleWanted);
        private int TextureWidth => SheetWidth(PaperScaleWanted);

        /// <summary>A sheet's size in pixels at a paper scale (the framing preview draws at it too, so the two match).</summary>
        internal static int SheetHeight(float paperScale) => Mathf.RoundToInt(TextureSize * NavigatorMapRules.InkScale(paperScale));
        internal static int SheetWidth(float paperScale) => Mathf.RoundToInt(TextureSize * NavigatorMapRules.InkScale(paperScale) * NavigatorMapRules.Aspect);

        private float PaperScaleWanted => Record?.settings != null ? NavigatorMapRules.PaperScale(Record.settings.paper) : 1f;

        private void EnsureTexture()
        {
            if (_texture && _texture.IsCreated() && _texture.width == TextureWidth && _texture.height == TextureHeight)
                return;
            if (_texture)
            {
                _texture.Release();
                Destroy(_texture);
            }
            _texture = new RenderTexture(TextureWidth, TextureHeight, 0, RenderTextureFormat.ARGB32)
            {
                name = "VC_NavigatorMap_" + InstanceId,
                useMipMap = true,
                autoGenerateMips = true,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
                wrapMode = TextureWrapMode.Clamp,
            };
            _texture.Create();
            _dirty = true;
            if (_faceMaterial)
                _faceMaterial.mainTexture = _texture;
        }

        private void LateUpdate()
        {
            if (Record == null || Time.frameCount < _settledFrame)
                return;
            // A few times a second is enough, but a map being unfolded shows its new face at once.
            bool unfolded = IsUnfolded;
            if (unfolded == _wasUnfolded && (Time.frameCount + (GetInstanceID() >> 1)) % (unfolded ? 6 : 20) != 0 && !(_dirty && unfolded))
                return;
            _wasUnfolded = unfolded;
            EnsurePaper();
            // Render textures lose their contents when the device resets; redraw then too.
            if (_texture && !_texture.IsCreated())
                _dirty = true;
            // Another mod may set the face's texture once it starts up, after we've bound the item (seen with
            // Scrambled Seas and Terra Incognita installed: the printed ocean chart came back). Take it back.
            if (_texture && _faceMaterial && _faceMaterial.mainTexture != _texture)
                _faceMaterial.mainTexture = _texture;
            // The pencil follows the boards and the sights as they change (unlike the ink, which updates only add).
            if (Record.settings != null && Record.settings.speculative)
            {
                int pencil = ScrambledSeasCharting.PencilRevision;
                if (pencil != _pencilRevision)
                {
                    _pencilRevision = pencil;
                    _dirty = true;
                }
            }
            if (!_dirty)
                return;
            if (!unfolded)
                return; // folded: drawn when next seen
            // A redraw takes up to 70 ms: one a frame, and only of a chart somebody sees (a new face is there before that).
            if (_texture && (_lastDrawn == Time.frameCount || (_face && !_face.isVisible)))
                return;
            Render();
        }

        /// <summary>Draws the face from the record now.</summary>
        internal void Render()
        {
            if (Record == null)
                return;
            FindFace();
            EnsureTexture();
            NavigatorMapRenderer.Draw(Record, _texture, 1f);
            _dirty = false;
            _lastDrawn = Time.frameCount;
        }

        /// <summary>Draws <paramref name="content"/> (work in progress) instead of the record, <paramref name="reveal"/> of it.</summary>
        internal void RenderPreview(NavigatorMapSaveData content, float reveal)
        {
            FindFace();
            EnsureTexture();
            NavigatorMapRenderer.Draw(content ?? Record, _texture, reveal);
            // The record's own drawing comes back when the work ends (MarkDirty).
            _dirty = false;
        }

        internal Texture Texture => _texture;

        internal bool IsUnfolded
        {
            get
            {
                if (!Item) return false;
                if (!_filter) _filter = GetComponent<MeshFilter>();
                var filter = _filter;
                // The game resets amount after loading a folded map, so the mesh is the reliable sign.
                if (filter && Item.unfoldedMesh && Item.foldedMesh)
                    return filter.sharedMesh == Item.unfoldedMesh;
                return Item.amount <= 0f;
            }
        }

        /// <summary>
        /// Unfolded and set out aboard the current vessel: not held, not in an inventory slot, a crate or a cargo
        /// carrier. Only maps on display are kept current by the navigators.
        /// </summary>
        internal bool IsOnDisplay =>
            Item && Item.sold && IsUnfolded && Item.held == null && Item.GetCurrentInventorySlot() < 0
            && CrewLanternService.IsDisplayedOnCurrentBoat(Item);

        // ------------------------------------------------------------------ paper

        /// <summary>Harness: the sheet's scale, whether the stand-in shows, the collider and the face's texture.</summary>
        internal string PaperState =>
            "scale " + _paperScale.ToString("0.0#") + (_shaped ? "" : " (unshaped)") + (_sheet && _sheet.sharedMaterial == _paperMaterial ? ", recoloured" : "") + (_paper ? (_paper.activeSelf ? ", stand-in shown" : ", stand-in hidden") : ", no stand-in")
            + ", collider " + (GetComponent<BoxCollider>() ? GetComponent<BoxCollider>().size.ToString("F3") : "none")
            + ", texture " + (_texture ? _texture.width + "x" + _texture.height : "none");

        private static ShipItemFoldable Prefab()
        {
            var dir = PrefabsDirectory.instance != null ? PrefabsDirectory.instance.directory : null;
            var go = dir != null && NavigatorMapService.MapPrefabIndex < dir.Length ? dir[NavigatorMapService.MapPrefabIndex] : null;
            return go ? go.GetComponent<ShipItemFoldable>() : null;
        }

        /// <summary>
        /// Keeps the sheet as it should be: the face its shape, the paper the chart's colour, and a larger sheet its
        /// size, open or rolled up.
        /// </summary>
        private void EnsurePaper()
        {
            float want = PaperScaleWanted;
            if (!_shaped || !Mathf.Approximately(want, _paperScale))
            {
                if (!Shape(want, FaceHeight * NavigatorMapRules.Aspect, FaceHeight))
                    return; // no prefab to measure from: leave the game's sheet
                _paperScale = want;
                _shaped = true;
                _dirty = true; // the face's texture follows the sheet
            }
            if (!_sheet) _sheet = GetComponent<MeshRenderer>();
            Recolour();
            if (Mathf.Approximately(_paperScale, 1f))
                return;

            if (!_paper && !MakeStandIn())
                return;
            // The stand-in is the sheet, open or rolled up: it takes the game's mesh for each.
            var prefab = Prefab();
            bool unfolded = IsUnfolded;
            var mesh = unfolded ? prefab.unfoldedMesh : prefab.foldedMesh;
            if (_paperFilter.sharedMesh != mesh) _paperFilter.sharedMesh = mesh;
            if (_paperMaterial && _paperRenderer.sharedMaterial != _paperMaterial) _paperRenderer.sharedMaterial = _paperMaterial;
            if (!_paper.activeSelf) _paper.SetActive(true);
            if (_sheet && _sheet.enabled) _sheet.enabled = false;
            // Folding and unfolding set the game's own collider size: widen it again.
            var box = GetComponent<BoxCollider>();
            var prefabBox = prefab.GetComponent<BoxCollider>();
            if (box && prefabBox)
            {
                var basis = unfolded ? prefabBox.size : prefab.foldedColSize;
                var size = new Vector3(basis.x * _paperScale, basis.y * _paperScale, basis.z);
                if (box.size != size) box.size = size;
            }
            // The hover glow draws the item's own renderer: point it at the stand-in.
            PointOutline(_paperRenderer, _paperFilter);
        }

        /// <summary>
        /// The game's sheet is pinkish where the chart is cream: the sheet gets the face's own material with no
        /// texture, in the chart's paper colour, so paper and chart are lit alike and match.
        /// </summary>
        private void Recolour()
        {
            if (!_sheet)
                return;
            if (!_paperMaterial)
            {
                var basis = _sharedFace ? _sharedFace : _sheet.sharedMaterial;
                if (!basis)
                    return;
                _paperMaterial = new Material(basis) { name = "VC_NavigatorMapPaper", mainTexture = null, color = NavigatorMapRenderer.PaperColour };
            }
            if (_sheet.sharedMaterial != _paperMaterial)
            {
                if (_sheetMaterials == null) _sheetMaterials = _sheet.sharedMaterials;
                _sheet.sharedMaterial = _paperMaterial;
            }
        }

        /// <summary>The game's hover outline (added when the item starts) draws this renderer and mesh.</summary>
        private void PointOutline(Renderer renderer, MeshFilter filter)
        {
            if (!_outline) _outline = GetComponent<cakeslice.Outline>();
            if (!_outline || !renderer)
                return;
            if (_outline.meshRenderer != renderer) _outline.meshRenderer = renderer;
            if (_outline.meshFilter != filter) _outline.meshFilter = filter;
        }

        /// <summary>The scale the sheet is shown at (1: the game's own), for the wall-hanging ghost.</summary>
        internal float PaperScaleShown => _paper ? _paperScale : 1f;

        /// <summary>
        /// The face and the other details at <paramref name="scale"/> across the sheet (x and y; z is its thickness),
        /// the face itself <paramref name="faceX"/> × <paramref name="faceY"/> the game's.
        /// </summary>
        private bool Shape(float scale, float faceX, float faceY)
        {
            var prefab = Prefab();
            if (!prefab)
                return false;
            foreach (Transform child in transform)
            {
                if (child.name == PaperChildName)
                    continue;
                var original = prefab.transform.Find(child.name);
                if (!original)
                    continue;
                var p = original.localPosition;
                bool face = System.Array.IndexOf(FaceChildren, child.name) >= 0;
                float py = face && faceY != 1f ? FaceCentreY : p.y;
                child.localPosition = new Vector3(p.x * scale, py * scale, p.z);
                // Each of the child's axes stretched by how much of it lies across the sheet.
                var s = original.localScale;
                var r = original.localRotation;
                float x = face ? scale * faceX : scale, y = face ? scale * faceY : scale;
                child.localScale = new Vector3(s.x * Stretch(r * Vector3.right, x, y), s.y * Stretch(r * Vector3.up, x, y), s.z * Stretch(r * Vector3.forward, x, y));
            }
            if (_paper)
                _paper.transform.localScale = new Vector3(scale, scale, 1f);
            if (Mathf.Approximately(scale, 1f))
                RemoveStandIn(prefab);
            return true;
        }

        private static float Stretch(Vector3 axis, float x, float y) => new Vector3(axis.x * x, axis.y * y, axis.z).magnitude;

        private bool MakeStandIn()
        {
            var prefab = Prefab();
            if (!_sheet || !prefab || !prefab.unfoldedMesh)
                return false;
            // One left by an earlier copy of this component (a hot reload that didn't clean up) is reused.
            var left = transform.Find(PaperChildName);
            if (left)
            {
                _paper = left.gameObject;
                _paper.transform.localScale = new Vector3(_paperScale, _paperScale, 1f);
                _paperFilter = _paper.GetComponent<MeshFilter>();
                _paperRenderer = _paper.GetComponent<MeshRenderer>();
                if (_paperFilter && _paperRenderer)
                    return true;
                Destroy(_paper);
                _paper = null;
            }
            _paper = new GameObject(PaperChildName);
            _paper.layer = gameObject.layer;
            _paper.transform.SetParent(transform, false);
            _paper.transform.localScale = new Vector3(_paperScale, _paperScale, 1f);
            _paperFilter = _paper.AddComponent<MeshFilter>();
            _paperFilter.sharedMesh = prefab.unfoldedMesh;
            var r = _paperRenderer = _paper.AddComponent<MeshRenderer>();
            r.sharedMaterials = _sheet.sharedMaterials;
            r.shadowCastingMode = _sheet.shadowCastingMode;
            r.receiveShadows = _sheet.receiveShadows;
            return true;
        }

        /// <summary>The game's own sheet back: stand-in gone, renderer and collider as the game sets them.</summary>
        private void RemoveStandIn(ShipItemFoldable prefab)
        {
            if (_paper)
            {
                Destroy(_paper);
                _paper = null;
            }
            if (_sheet) _sheet.enabled = true;
            PointOutline(_sheet, GetComponent<MeshFilter>());
            var box = GetComponent<BoxCollider>();
            var prefabBox = prefab ? prefab.GetComponent<BoxCollider>() : null;
            if (box && prefabBox) box.size = IsUnfolded ? prefabBox.size : prefab.foldedColSize;
        }

        /// <summary>The game's sheet as it was: its size, face, colour and renderer.</summary>
        private void RestoreSheet()
        {
            if (_shaped)
                Shape(1f, 1f, 1f);
            _shaped = false;
            if (_sheet && _sheetMaterials != null)
                _sheet.sharedMaterials = _sheetMaterials;
            _sheetMaterials = null;
            if (_paperMaterial)
                Destroy(_paperMaterial);
            _paperMaterial = null;
        }

        internal void ReleaseTexture()
        {
            if (_faceMaterial && _printed)
                _faceMaterial.mainTexture = _printed;
            if (_texture)
            {
                _texture.Release();
                Destroy(_texture);
                _texture = null;
            }
            // The face's material was our own instance: the printed chart's shared one comes back.
            if (_face && _faceMaterial && _sharedFace)
                _face.sharedMaterial = _sharedFace;
            if (_faceMaterial)
                Destroy(_faceMaterial);
            _faceMaterial = null;
            _face = null;
        }

        private void OnDestroy()
        {
            NavigatorMapService.Instance?.Forget(this);
            // Removed from a map that stays (a hot reload, the mod going): the game's sheet comes back.
            if (gameObject)
                RestoreSheet();
            ReleaseTexture();
        }
    }
}
