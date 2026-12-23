using System.Collections.Generic;
using System.Linq;
using BepInEx;
using UnityEngine;

namespace FarBases.ServerTest
{
    // Checks FarBases' server side on a local dedicated server, without a game client. It runs only in the world
    // named FarBasesTest. It places test pieces, sends requests through the real routed-message path to the server
    // itself, and logs PASS or FAIL for each check, then quits the server.
    [BepInPlugin("local.farbases.servertest", "FarBases.ServerTest", "0.1.0")]
    [BepInDependency(Plugin.Guid)]
    public class ServerTest : BaseUnityPlugin
    {
        const string WorldName = "FarBasesTest";
        const long TestCreator = 424242L;

        enum Step { WaitForWorld, Place, WaitForScan, FirstRequest, CheckFirst, TooSoon, Change, WaitForRescan, KnownRequest, CheckKnown, Done }

        Step step = Step.WaitForWorld;
        float stepAt;
        int failures;
        int expectedPieces, expectedZones;
        Vector2s changedZone;

        void Awake() => stepAt = Time.realtimeSinceStartup;

        void Update()
        {
            var znet = ZNet.instance;
            if (step == Step.Done || znet == null || !znet.IsDedicated() || ZDOMan.instance == null || ZNetScene.instance == null) return;
            if (znet.GetWorldName() != WorldName) return;
            var farBases = Plugin.Instance;
            var server = farBases?.ServerSide;
            float now = Time.realtimeSinceStartup;
            float waited = now - stepAt;

            switch (step)
            {
                case Step.WaitForWorld:
                    if (waited < 5f || server == null) return;
                    Plugin.AcceptRepliesOnDedicated = true;
                    Next(Step.Place);
                    break;

                case Step.Place:
                    Place();
                    Next(Step.WaitForScan);
                    break;

                case Step.WaitForScan:
                    if (!server.Index.HasScanned || server.Index.TotalPieces < expectedPieces && waited < 400f) return;
                    Check(server.Index.TotalPieces == expectedPieces, $"scan found {server.Index.TotalPieces} test pieces, expected {expectedPieces}");
                    Check(server.Index.Zones.Count == expectedZones, $"scan found {server.Index.Zones.Count} zones, expected {expectedZones}");
                    Next(Step.FirstRequest);
                    break;

                case Step.FirstRequest:
                    farBases.Store.Zones.Clear();
                    Send(new ZoneRequest { CenterX = 0f, CenterZ = 0f, Radius = 4000f });
                    Next(Step.CheckFirst);
                    break;

                case Step.CheckFirst:
                    if (waited < 15f) return;
                    int inRange = server.Index.Zones.Keys.Count(z => InRange(z, 4000f));
                    int pieces = farBases.Store.Zones.Values.Sum(z => z.Pieces.Length);
                    int piecesInRange = server.Index.Zones.Where(p => InRange(p.Key, 4000f)).Sum(p => p.Value.PieceCount);
                    Check(farBases.Store.Zones.Count == inRange, $"first reply carried {farBases.Store.Zones.Count} zones, expected {inRange} within 4 km");
                    Check(pieces == piecesInRange, $"first reply carried {pieces} pieces, expected {piecesInRange}");
                    Check(inRange < server.Index.Zones.Count, "the far test base lies outside the requested radius and was left out");
                    Next(Step.TooSoon);
                    break;

                case Step.TooSoon:
                    if (!sentTooSoon)
                    {
                        sentTooSoon = true;
                        farBases.Store.Zones.Clear();
                        Send(new ZoneRequest { CenterX = 0f, CenterZ = 0f, Radius = 4000f });
                    }
                    if (waited < 10f) return;
                    Check(farBases.Store.Zones.Count == 0, "a second request within 30 s was ignored");
                    Next(Step.Change);
                    break;

                case Step.Change:
                    var piece = Pieces().First();
                    var at = new Vector3(500f, 40f, 500f);
                    changedZone = ZoneSystem.GetZone(at);
                    Create(piece, at + new Vector3(3f, 0f, 3f), Quaternion.identity, TestCreator);
                    expectedPieces++;
                    Next(Step.WaitForRescan);
                    break;

                case Step.WaitForRescan:
                    if (server.Index.TotalPieces != expectedPieces && waited < 400f) return;
                    Check(server.Index.TotalPieces == expectedPieces, $"rescan found {server.Index.TotalPieces} pieces after adding one, expected {expectedPieces}");
                    Next(Step.KnownRequest);
                    break;

                case Step.KnownRequest:
                    if (waited < 31f) return;
                    var request = new ZoneRequest { CenterX = 0f, CenterZ = 0f, Radius = 4000f };
                    foreach (var pair in server.Index.Zones)
                        if (InRange(pair.Key, 4000f)) request.Known[pair.Key] = pair.Key.Equals(changedZone) ? 12345UL : pair.Value.Fingerprint;
                    request.Known[new Vector2s(-30, -30)] = 777UL;
                    farBases.Store.Zones.Clear();
                    farBases.Store.Zones[new Vector2s(-30, -30)] = new ZoneRecord { Zone = new Vector2s(-30, -30), Fingerprint = 777UL, Pieces = new PieceRecord[1] };
                    Send(request);
                    Next(Step.CheckKnown);
                    break;

                case Step.CheckKnown:
                    if (waited < 15f) return;
                    var keys = farBases.Store.Zones.Keys.ToList();
                    Check(keys.Count == 1 && keys[0].Equals(changedZone),
                        $"a request with known fingerprints got back only the changed zone (got {string.Join(", ", keys.Select(k => $"({k.x},{k.y})"))})");
                    Check(!farBases.Store.Zones.ContainsKey(new Vector2s(-30, -30)), "a zone the client knew but the server has no pieces in was cleared");
                    Plugin.Log.LogInfo(failures == 0 ? "SERVER TEST: ALL PASSED" : $"SERVER TEST: {failures} FAILED");
                    step = Step.Done;
                    Application.Quit();
                    break;
            }
        }

        bool sentTooSoon;

        void Next(Step s)
        {
            step = s;
            stepAt = Time.realtimeSinceStartup;
            Plugin.Log.LogInfo($"Server test: {s}");
        }

        void Check(bool ok, string what)
        {
            if (!ok) failures++;
            Plugin.Log.LogInfo($"SERVER TEST {(ok ? "PASS" : "FAIL")}: {what}");
        }

        static void Send(ZoneRequest request) =>
            ZRoutedRpc.instance.InvokeRoutedRPC(ZDOMan.GetSessionID(), Protocol.RequestRpc, Protocol.WriteRequest(request));

        static bool InRange(Vector2s zone, float radius)
        {
            var pos = ZoneSystem.GetZonePos(zone);
            float reach = radius + 46f;
            return pos.x * pos.x + pos.z * pos.z <= reach * reach;
        }

        static List<GameObject> Pieces() =>
            ZNetScene.instance.m_prefabs
                .Where(p => p != null && p.GetComponent<Piece>() != null && p.GetComponent<Ship>() == null && p.GetComponent<Vagon>() == null
                            && p.GetComponentInChildren<MeshRenderer>(true) != null)
                .OrderBy(p => p.name)
                .Take(12)
                .ToList();

        // Three test bases and three objects that must be left out: one built by nobody, one ship, one in a dungeon.
        void Place()
        {
            var prefabs = Pieces();
            Plugin.Log.LogInfo($"Server test: building with {string.Join(", ", prefabs.Select(p => p.name))}");

            int placed = 0;
            var zones = new HashSet<Vector2s>();
            void Grid(Vector3 corner, int side, float step)
            {
                for (int x = 0; x < side; x++)
                for (int z = 0; z < side; z++)
                {
                    var pos = corner + new Vector3(x * step, (x + z) % 3, z * step);
                    Create(prefabs[(x * side + z) % prefabs.Count], pos, Quaternion.Euler(0f, (x * 37 + z * 11) % 360, 0f), TestCreator);
                    zones.Add(ZoneSystem.GetZone(pos));
                    placed++;
                }
            }
            Grid(new Vector3(500f, 40f, 500f), 20, 2f);       // 400 pieces, near
            Grid(new Vector3(-1500f, 40f, 1200f), 55, 3f);    // 3025 pieces over several zones
            Grid(new Vector3(4000f, 40f, -4000f), 7, 2f);     // 49 pieces, 5.6 km out

            Create(prefabs[0], new Vector3(510f, 40f, 520f), Quaternion.identity, 0L);
            Create(prefabs[0], new Vector3(510f, 5040f, 520f), Quaternion.identity, TestCreator);
            var ship = ZNetScene.instance.m_prefabs.FirstOrDefault(p => p != null && p.GetComponent<Ship>() != null && p.GetComponent<Piece>() != null);
            if (ship != null) Create(ship, new Vector3(520f, 30f, 520f), Quaternion.identity, TestCreator);
            else Plugin.Log.LogWarning("Server test: no ship prefab found, so that exclusion is not tested.");

            expectedPieces = placed;
            expectedZones = zones.Count;
            Plugin.Log.LogInfo($"Server test: placed {placed} pieces in {zones.Count} zones, plus 3 that must be left out.");
        }

        static void Create(GameObject prefab, Vector3 position, Quaternion rotation, long creator)
        {
            int hash = prefab.name.GetStableHashCode();
            var zdo = ZDOMan.instance.CreateNewZDO(position, hash);
            zdo.SetPrefab(hash);
            zdo.Persistent = true;
            zdo.SetRotation(rotation);
            if (creator != 0L) zdo.Set(ZDOVars.s_creator, creator);
        }
    }
}
