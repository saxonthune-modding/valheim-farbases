using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using UnityEngine;

namespace FarBases.Server
{
    // The server's list of player-built pieces, grouped by zone. A scan walks the world's objects a sector at a time,
    // within a time budget per frame, and builds a new list; the finished list replaces the old one whole, so a
    // request never sees half a scan.
    public sealed class PieceIndex
    {
        public sealed class Zone
        {
            public ulong Fingerprint;
            public int PieceCount;
            public byte[] Blob;
        }

        // Dungeon interiors are built far above the world.
        const float DungeonHeight = 3000f;

        static readonly AccessTools.FieldRef<ZDOMan, List<ZDO>[]> ObjectsBySector =
            AccessTools.FieldRefAccess<ZDOMan, List<ZDO>[]>("m_objectsBySector");

        public Dictionary<Vector2s, Zone> Zones { get; private set; } = new Dictionary<Vector2s, Zone>();
        public bool HasScanned { get; private set; }
        public int TotalPieces { get; private set; }
        public int ScansFinished { get; private set; }

        readonly Dictionary<int, bool> isDrawnPiece = new Dictionary<int, bool>();
        readonly Stopwatch frameClock = new Stopwatch();

        Dictionary<Vector2s, List<PieceRecord>> building;
        int nextSector;
        float scanStarted;
        int scanFrames, objectsChecked;
        double longestSliceMs;
        float nextScanAt;

        public void ScanSoon()
        {
            if (building == null) nextScanAt = 0f;
        }

        public void Tick()
        {
            var zdoMan = ZDOMan.instance;
            if (zdoMan == null || ZNetScene.instance == null) return;

            if (building == null)
            {
                if (Time.realtimeSinceStartup < nextScanAt) return;
                building = new Dictionary<Vector2s, List<PieceRecord>>();
                nextSector = 0;
                scanStarted = Time.realtimeSinceStartup;
                scanFrames = objectsChecked = 0;
                longestSliceMs = 0;
            }

            var sectors = ObjectsBySector(zdoMan);
            frameClock.Restart();
            double budget = Settings.ScanBudgetMs.Value;
            while (nextSector < sectors.Length && frameClock.Elapsed.TotalMilliseconds < budget)
            {
                var list = sectors[nextSector++];
                if (list == null) continue;
                foreach (var zdo in list) Consider(zdo);
                objectsChecked += list.Count;
            }
            scanFrames++;
            longestSliceMs = System.Math.Max(longestSliceMs, frameClock.Elapsed.TotalMilliseconds);

            if (nextSector >= sectors.Length) Finish();
        }

        void Consider(ZDO zdo)
        {
            int prefab = zdo.GetPrefab();
            if (!IsDrawnPiece(prefab)) return;
            if (zdo.GetLong(ZDOVars.s_creator, 0L) == 0L) return;
            var position = zdo.GetPosition();
            if (position.y > DungeonHeight) return;

            var scale = zdo.GetVec3(ZDOVars.s_scaleHash, Vector3.zero);
            if (scale == Vector3.zero)
            {
                float scalar = zdo.GetFloat(ZDOVars.s_scaleScalarHash, -1f);
                if (scalar > 0f) scale = new Vector3(scalar, scalar, scalar);
            }

            var zone = ZoneSystem.GetZone(position);
            if (!building.TryGetValue(zone, out var pieces)) building[zone] = pieces = new List<PieceRecord>();
            pieces.Add(new PieceRecord { Prefab = prefab, Position = position, Rotation = zdo.GetRotation(), Scale = scale });
        }

        // Ships and carts are pieces too, but they move, so a stale copy far off would be in the wrong place.
        bool IsDrawnPiece(int prefab)
        {
            if (isDrawnPiece.TryGetValue(prefab, out bool drawn)) return drawn;
            var go = ZNetScene.instance.GetPrefab(prefab);
            drawn = go != null && go.GetComponent<Piece>() != null && go.GetComponent<Ship>() == null && go.GetComponent<Vagon>() == null;
            isDrawnPiece[prefab] = drawn;
            return drawn;
        }

        void Finish()
        {
            var zones = new Dictionary<Vector2s, Zone>(building.Count);
            int total = 0;
            foreach (var pair in building)
            {
                var record = new ZoneRecord { Zone = pair.Key, Pieces = pair.Value.ToArray() };
                record.Fingerprint = Protocol.Fingerprint(record.Pieces);
                zones[pair.Key] = new Zone { Fingerprint = record.Fingerprint, PieceCount = record.Pieces.Length, Blob = Protocol.ZoneBlob(record) };
                total += record.Pieces.Length;
            }

            int changed = 0;
            foreach (var pair in zones)
                if (!Zones.TryGetValue(pair.Key, out var old) || old.Fingerprint != pair.Value.Fingerprint) changed++;
            foreach (var key in Zones.Keys)
                if (!zones.ContainsKey(key)) changed++;

            float seconds = Time.realtimeSinceStartup - scanStarted;
            string level = longestSliceMs > Settings.ScanBudgetMs.Value * 3 ? "longest slice over 3x the budget" : "within budget";
            Plugin.Log.LogInfo($"Scan finished: {objectsChecked} objects checked, {total} player-built pieces in {zones.Count} zones " +
                               $"({changed} zones changed since the last scan); {seconds:0.0} s over {scanFrames} frames, " +
                               $"longest slice {longestSliceMs:0.00} ms ({level}).");

            Zones = zones;
            TotalPieces = total;
            HasScanned = true;
            ScansFinished++;
            building = null;
            nextScanAt = Time.realtimeSinceStartup + Settings.ScanIntervalMinutes.Value * 60f;
        }
    }
}
