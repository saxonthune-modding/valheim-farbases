using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace FarBases.Client
{
    // Draws the stored zones as clay models with GPU instancing. Zones are grouped into cells of 4 x 4 zones; each cell
    // keeps ready-made batches of matrices per (mesh, submesh, material), rebuilt only when the stored zones change or
    // when the set of its zones the game draws itself changes. The game's own pieces are left to it: every piece in
    // its near area, and distant-flagged pieces out to its total area, until the piece's level of detail culls it. ZoneSystem.IsZoneLoaded is no guide, because a
    // zone stays loaded while any distant object remains in it, long after its walls are gone.
    public sealed class ClayRenderer
    {
        const int CellZones = 4;
        const int MaxInstances = 1023;
        const int ModelsPerFrame = 8;
        const float DungeonHeight = 3000f;
        const float CellMargin = 40f;

        struct BatchKey
        {
            public Mesh Mesh;
            public int Submesh;
            public Material Material;
            public override int GetHashCode() => (Mesh.GetInstanceID() * 397 ^ Submesh) * 397 ^ Material.GetInstanceID();
            public override bool Equals(object o) => o is BatchKey k && k.Mesh == Mesh && k.Submesh == Submesh && k.Material == Material;
        }

        sealed class Batch
        {
            public BatchKey Key;
            public List<Matrix4x4[]> Chunks = new List<Matrix4x4[]>();
            public int LastCount;
        }

        sealed class Cell
        {
            public Vector2s Id;
            public readonly List<Vector2s> Zones = new List<Vector2s>();
            public readonly List<Batch> Batches = new List<Batch>();
            public Bounds Bounds;
            public int HiddenMask = -1;
            public bool Complete;
            public int Instances;
            public int LastDrawnFrame = -1;
        }

        static readonly AccessTools.FieldRef<GameCamera, Camera> CameraField = AccessTools.FieldRefAccess<GameCamera, Camera>("m_camera");

        readonly ClientStore store;
        readonly ClayModels models = new ClayModels();
        readonly Dictionary<Vector2s, Cell> cells = new Dictionary<Vector2s, Cell>();
        readonly Queue<int> modelQueue = new Queue<int>();
        readonly HashSet<int> queued = new HashSet<int>();
        readonly Plane[] planes = new Plane[6];
        int storeRevision = -1;
        int layer = -1;

        // Pieces in zones the game still has loaded but has stopped drawing, because each piece's last level of detail
        // draws nothing once it is small on screen: about 60 to 160 m for ordinary pieces.
        const float OverlayMoveMetres = 4f;
        const float OverlayMaxAgeSeconds = 1f;
        readonly List<Batch> overlay = new List<Batch>();
        Vector3 overlayEye = new Vector3(float.MaxValue, 0f, 0f);
        float overlayBuiltAt = -1f;
        int overlayRevision = -1;
        Vector2s overlayCentre;
        int overlayInstances;

        public int LastOverlayInstances { get; private set; }
        public int LastDrawCalls { get; private set; }
        public int LastInstances { get; private set; }
        public int CellCount => cells.Count;
        public int ModelCount => models.Count;
        public int MaterialCount => models.MaterialCount;
        public string ShaderName => models.ShaderName;

        public ClayRenderer(ClientStore store) { this.store = store; }

        public void Tick()
        {
            LastDrawCalls = LastInstances = 0;
            if (!Settings.ClientEnabled.Value || Player.m_localPlayer == null || ZoneSystem.instance == null || ZNetScene.instance == null) return;
            var camera = GameCamera.instance != null ? CameraField(GameCamera.instance) : null;
            if (camera == null || camera.transform.position.y > DungeonHeight) return;

            if (models.CheckBrightness()) storeRevision = -1;
            if (storeRevision != store.Revision) RebuildCells();
            BuildQueuedModels();

            if (layer < 0) layer = Mathf.Max(0, LayerMask.NameToLayer("piece"));
            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            var eye = camera.transform.position;
            float reach = Settings.DrawDistance.Value;

            foreach (var cell in cells.Values)
            {
                if (cell.Instances == 0 && cell.Complete && cell.HiddenMask == 0) continue;
                if (cell.Bounds.SqrDistance(eye) > reach * reach) continue;
                int mask = HiddenMask(cell);
                if (mask != cell.HiddenMask || !cell.Complete) Rebuild(cell, mask);
                if (cell.Instances == 0 || !GeometryUtility.TestPlanesAABB(planes, cell.Bounds)) continue;
                Draw(cell.Batches, camera);
                cell.LastDrawnFrame = Time.frameCount;
            }

            if (OverlayStale(eye)) RebuildOverlay(eye, camera);
            Draw(overlay, camera);
            LastOverlayInstances = overlayInstances;
        }

        void Draw(List<Batch> batches, Camera camera)
        {
            bool instanced = SystemInfo.supportsInstancing && Settings.Instancing.Value && models.InstancingSafe;
            foreach (var batch in batches)
            {
                for (int i = 0; i < batch.Chunks.Count; i++)
                {
                    var chunk = batch.Chunks[i];
                    int count = i == batch.Chunks.Count - 1 ? batch.LastCount : chunk.Length;
                    if (instanced)
                    {
                        Graphics.DrawMeshInstanced(batch.Key.Mesh, batch.Key.Submesh, batch.Key.Material, chunk, count, null,
                            ShadowCastingMode.Off, false, layer, camera);
                        LastDrawCalls++;
                    }
                    else
                    {
                        for (int j = 0; j < count; j++)
                            Graphics.DrawMesh(batch.Key.Mesh, chunk[j], batch.Key.Material, layer, camera, batch.Key.Submesh, null, false, false);
                        LastDrawCalls += count;
                    }
                    LastInstances += count;
                }
            }
        }

        // Bit i: the game draws every piece in zone i. Bit i + DistantShift: it draws zone i's distant pieces.
        const int DistantShift = 16;

        enum GameDraws { Nothing, DistantPieces, AllPieces }

        // Mirrors the areas ZDOMan.FindSectorObjects gives ZNetScene.
        static GameDraws WhatGameDraws(Vector2s zone)
        {
            var centre = ZoneSystem.GetZone(ZNet.instance.GetReferencePosition());
            var distance = ZNet.instance.GetSyncedSimulationDistance();
            int near = distance.NearSimulationDistance, total = distance.TotalSimulationDistance;
            int steps = Mathf.Max(Mathf.Abs(zone.x - centre.x), Mathf.Abs(zone.y - centre.y));
            if (steps <= near && (distance.IsClassic || steps == 0 || ZoneSystem.instance.ZonesWithinRadius(centre, zone, near)))
                return GameDraws.AllPieces;
            if (steps <= total && (distance.IsClassic || steps == 0 || ZoneSystem.instance.ZonesWithinRadius(centre, zone, total, ghostZone: true)))
                return GameDraws.DistantPieces;
            return GameDraws.Nothing;
        }

        int HiddenMask(Cell cell)
        {
            int mask = 0;
            for (int i = 0; i < cell.Zones.Count; i++)
            {
                var draws = WhatGameDraws(cell.Zones[i]);
                if (draws == GameDraws.AllPieces) mask |= 1 << i;
                if (draws != GameDraws.Nothing) mask |= 1 << (i + DistantShift);
            }
            return mask;
        }

        // For the 'farbases zones' command: the stored zones nearest the player, what the game draws in each, and how
        // many of its pieces have a clay model with something to draw.
        public IEnumerable<string> DescribeZones(Vector3 from, int count)
        {
            var ordered = new List<KeyValuePair<Vector2s, ZoneRecord>>(store.Zones);
            ordered.Sort((a, b) => Flat(ZoneSystem.GetZonePos(a.Key), from).CompareTo(Flat(ZoneSystem.GetZonePos(b.Key), from)));
            for (int i = 0; i < ordered.Count && i < count; i++)
            {
                var zone = ordered[i];
                int modelled = 0, empty = 0, unbuilt = 0, distant = 0;
                foreach (var piece in zone.Value.Pieces)
                {
                    if (!models.TryGet(piece.Prefab, out var model)) unbuilt++;
                    else if (model.Parts.Count == 0) empty++;
                    else
                    {
                        modelled++;
                        if (model.Distant) distant++;
                    }
                }
                var id = new Vector2s(FloorDiv(zone.Key.x, CellZones), FloorDiv(zone.Key.y, CellZones));
                string cell = cells.TryGetValue(id, out var c) ? $"cell drawn last frame: {(c.LastDrawnFrame == Time.frameCount - 1 || c.LastDrawnFrame == Time.frameCount ? "yes" : "no")}, {c.Instances} parts" : "no cell";
                yield return $"zone ({zone.Key.x}, {zone.Key.y}) {Flat(ZoneSystem.GetZonePos(zone.Key), from):0} m: game draws {WhatGameDraws(zone.Key)}; " +
                             $"{zone.Value.Pieces.Length} pieces, {modelled} with a model ({distant} distant), {empty} with an empty model, {unbuilt} not built yet; {cell}";
            }
        }

        bool OverlayStale(Vector3 eye)
        {
            var centre = ZoneSystem.GetZone(ZNet.instance.GetReferencePosition());
            return overlayRevision != store.Revision || !centre.Equals(overlayCentre)
                   || (eye - overlayEye).sqrMagnitude > OverlayMoveMetres * OverlayMoveMetres
                   || Time.unscaledTime - overlayBuiltAt > OverlayMaxAgeSeconds;
        }

        void RebuildOverlay(Vector3 eye, Camera camera)
        {
            overlayEye = eye;
            overlayBuiltAt = Time.unscaledTime;
            overlayRevision = store.Revision;
            overlayCentre = ZoneSystem.GetZone(ZNet.instance.GetReferencePosition());
            overlay.Clear();
            overlayInstances = 0;

            int reach = ZNet.instance.GetSyncedSimulationDistance().TotalSimulationDistance;
            float sizeToDistance = QualitySettings.lodBias / (2f * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad));
            var lists = new Dictionary<BatchKey, List<Matrix4x4>>();
            for (int dx = -reach; dx <= reach; dx++)
            for (int dz = -reach; dz <= reach; dz++)
            {
                var zone = new Vector2s(overlayCentre.x + dx, overlayCentre.y + dz);
                if (!store.Zones.TryGetValue(zone, out var record)) continue;
                var draws = WhatGameDraws(zone);
                if (draws == GameDraws.Nothing) continue;
                foreach (var piece in record.Pieces)
                {
                    if (!models.TryGet(piece.Prefab, out var model) || model.Parts.Count == 0 || model.LodCullHeight <= 0f) continue;
                    if (draws == GameDraws.DistantPieces && !model.Distant) continue;
                    var scale = piece.Scale == Vector3.zero ? model.PrefabScale : piece.Scale;
                    float size = model.LodSize * Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z));
                    float cullAt = size * sizeToDistance / model.LodCullHeight;
                    if ((piece.Position - eye).sqrMagnitude < cullAt * cullAt) continue;
                    var world = Matrix4x4.TRS(piece.Position, piece.Rotation, scale);
                    foreach (var part in model.Parts)
                    {
                        var key = new BatchKey { Mesh = part.Mesh, Submesh = part.Submesh, Material = part.Material };
                        if (!lists.TryGetValue(key, out var list)) lists[key] = list = new List<Matrix4x4>();
                        list.Add(world * part.Local);
                    }
                }
            }
            foreach (var pair in lists)
            {
                overlay.Add(ToBatch(pair.Key, pair.Value));
                overlayInstances += pair.Value.Count;
            }
        }

        static Batch ToBatch(BatchKey key, List<Matrix4x4> all)
        {
            var batch = new Batch { Key = key };
            for (int start = 0; start < all.Count; start += MaxInstances)
            {
                int count = Mathf.Min(MaxInstances, all.Count - start);
                var chunk = new Matrix4x4[MaxInstances];
                all.CopyTo(start, chunk, 0, count);
                batch.Chunks.Add(chunk);
                batch.LastCount = count;
            }
            return batch;
        }

        public IEnumerable<string> DescribeModels()
        {
            var camera = GameCamera.instance != null ? CameraField(GameCamera.instance) : null;
            foreach (var model in models.All)
            {
                string cull = model.LodCullHeight > 0f && camera != null ? $"{CullDistance(model, camera):0} m" : "never";
                yield return $"{model.Name}: {model.Parts.Count} parts, {model.Triangles} triangles, distant {model.Distant}, " +
                             $"level-of-detail size {model.LodSize:0.0} m, culled below {model.LodCullHeight:0.000} of the screen, so past about {cull}; source shaders {model.SourceShaders}";
            }
        }

        // Unity compares the group's size, scaled by the level-of-detail bias, with the screen height at that distance.
        static float CullDistance(ClayModel model, Camera camera)
        {
            float halfFov = camera.fieldOfView * 0.5f * Mathf.Deg2Rad;
            return model.LodSize * QualitySettings.lodBias / (model.LodCullHeight * 2f * Mathf.Tan(halfFov));
        }

        static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        void RebuildCells()
        {
            storeRevision = store.Revision;
            cells.Clear();
            foreach (var zone in store.Zones.Keys)
            {
                var id = new Vector2s(FloorDiv(zone.x, CellZones), FloorDiv(zone.y, CellZones));
                var area = new Bounds(ZoneSystem.GetZonePos(zone) + Vector3.up * 100f, new Vector3(64f, 400f, 64f));
                if (!cells.TryGetValue(id, out var cell)) cells[id] = cell = new Cell { Id = id, Bounds = area };
                else cell.Bounds.Encapsulate(area);
                cell.Zones.Add(zone);
            }
        }

        static short FloorDiv(int a, int b) => (short)(a >= 0 ? a / b : (a - b + 1) / b);

        void Rebuild(Cell cell, int hiddenMask)
        {
            cell.HiddenMask = hiddenMask;
            cell.Complete = true;
            cell.Batches.Clear();
            cell.Instances = 0;
            var lists = new Dictionary<BatchKey, List<Matrix4x4>>();
            bool hasBounds = false;
            var bounds = new Bounds();

            for (int z = 0; z < cell.Zones.Count; z++)
            {
                if (!store.Zones.TryGetValue(cell.Zones[z], out var zone)) continue;
                foreach (var piece in zone.Pieces)
                {
                    if (hasBounds) bounds.Encapsulate(piece.Position);
                    else { bounds = new Bounds(piece.Position, Vector3.zero); hasBounds = true; }
                    if ((hiddenMask & (1 << z)) != 0) continue;
                    if (!models.TryGet(piece.Prefab, out var model))
                    {
                        cell.Complete = false;
                        if (queued.Add(piece.Prefab)) modelQueue.Enqueue(piece.Prefab);
                        continue;
                    }
                    if (model.Parts.Count == 0) continue;
                    if (model.Distant && (hiddenMask & (1 << (z + DistantShift))) != 0) continue;
                    var scale = piece.Scale == Vector3.zero ? model.PrefabScale : piece.Scale;
                    var world = Matrix4x4.TRS(piece.Position, piece.Rotation, scale);
                    foreach (var part in model.Parts)
                    {
                        var key = new BatchKey { Mesh = part.Mesh, Submesh = part.Submesh, Material = part.Material };
                        if (!lists.TryGetValue(key, out var list)) lists[key] = list = new List<Matrix4x4>();
                        list.Add(world * part.Local);
                    }
                }
            }

            bounds.Expand(CellMargin * 2f);
            cell.Bounds = bounds;
            foreach (var pair in lists)
            {
                cell.Batches.Add(ToBatch(pair.Key, pair.Value));
                cell.Instances += pair.Value.Count;
            }
        }

        void BuildQueuedModels()
        {
            for (int i = 0; i < ModelsPerFrame && modelQueue.Count > 0; i++)
            {
                int prefab = modelQueue.Dequeue();
                queued.Remove(prefab);
                models.Build(prefab);
            }
        }

        public void Clear()
        {
            cells.Clear();
            overlay.Clear();
            overlayRevision = -1;
            modelQueue.Clear();
            queued.Clear();
            models.Clear();
            storeRevision = -1;
        }
    }
}
