using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace FarBases.ServerTest
{
    // A console command for trying FarBases by eye in a throwaway single-player world: it builds a house in front of
    // the player and walled villages in rings around them, then asks FarBases to scan and send them at once.
    [BepInPlugin("local.farbases.demo", "FarBases.Demo", "0.1.0")]
    [BepInDependency(Plugin.Guid)]
    public class Demo : BaseUnityPlugin
    {
        const string CommandName = "farbases-demo";
        const string BenchCommandName = "farbases-bench";
        const string FarLandsConfigFile = "ru.ivest.farlands.cfg";
        static readonly float[] RingDistances = { 300f, 600f, 1000f, 2000f };
        const int VillagesPerRing = 4;
        const float VillageRadius = 30f;
        const float ScanWaitSeconds = 60f;
        const float NearTowerDistance = 60f;
        const int NearTowerLevels = 10;

        Terminal.ConsoleCommand command, bench;
        bool benchRunning;

        void Awake()
        {
            command = new Terminal.ConsoleCommand(CommandName,
                "build a house in front of you and villages 300 m to 2 km away (single-player test worlds only)", Run);
            bench = new Terminal.ConsoleCommand(BenchCommandName,
                "[seconds] record frame times while the camera stays still, and note which far-drawing mods are on", RunBench);
        }

        void OnDestroy()
        {
            var commands = (Dictionary<string, Terminal.ConsoleCommand>)AccessTools.Field(typeof(Terminal), "commands").GetValue(null);
            if (commands.TryGetValue(CommandName, out var current) && current == command) commands.Remove(CommandName);
            if (commands.TryGetValue(BenchCommandName, out current) && current == bench) commands.Remove(BenchCommandName);
        }

        void RunBench(Terminal.ConsoleEventArgs args)
        {
            if (benchRunning)
            {
                args.Context.AddString("A benchmark is already running.");
                return;
            }
            float seconds = 20f;
            if (args.Length >= 2 && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float asked))
                seconds = Mathf.Clamp(asked, 5f, 300f);
            StartCoroutine(Bench(args.Context, seconds));
        }

        IEnumerator Bench(Terminal output, float seconds)
        {
            benchRunning = true;
            string setup = Setup();
            output?.AddString($"Recording frame times for {seconds:0} s; keep the camera still. {setup}");
            var frames = new List<float>();
            double farBasesTotal = 0;
            yield return null;
            float started = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - started < seconds)
            {
                yield return null;
                frames.Add(Time.unscaledDeltaTime * 1000f);
                if (Settings.ClientEnabled.Value) farBasesTotal += Plugin.Instance?.LastClientMs ?? 0;
            }
            benchRunning = false;

            frames.Sort();
            float Percentile(float p) => frames[Mathf.Clamp(Mathf.CeilToInt(p * frames.Count) - 1, 0, frames.Count - 1)];
            float mean = frames.Average();
            var position = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
            long allocated = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() >> 20;
            long reserved = UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong() >> 20;
            string line = $"Bench {seconds:0} s, {frames.Count} frames at ({position.x:0}, {position.y:0}, {position.z:0}): " +
                          $"{1000f / mean:0.0} fps; frame ms mean {mean:0.00}, median {Percentile(0.5f):0.00}, " +
                          $"95th {Percentile(0.95f):0.00}, 99th {Percentile(0.99f):0.00}, worst {frames[frames.Count - 1]:0.00}; " +
                          $"FarBases CPU {farBasesTotal / frames.Count:0.000} ms a frame; Unity memory {allocated} MB used, " +
                          $"{reserved} MB reserved; {setup}";
            Plugin.Log.LogInfo(line);
            output?.AddString(line);
        }

        static string Setup()
        {
            string farLands = "FarLands not loaded";
            foreach (var info in Chainloader.PluginInfos.Values)
            {
                var config = info.Instance?.Config;
                if (config == null || !config.ConfigFilePath.EndsWith(FarLandsConfigFile)) continue;
                bool on = !config.TryGetEntry<bool>("General", "Enabled", out var general) || general.Value;
                bool buildings = config.TryGetEntry<bool>("Buildings", "Enabled", out ConfigEntry<bool> entry) && entry.Value;
                farLands = $"FarLands {(on ? "on" : "off")}, its far buildings {(buildings ? "on" : "off")}";
            }
            string vsync = QualitySettings.vSyncCount > 0 ? "vsync on" : "vsync off";
            string limit = Application.targetFrameRate > 0 ? $"frame limit {Application.targetFrameRate}" : "no frame limit";
            return $"FarBases drawing {(Settings.ClientEnabled.Value ? "on" : "off")}; {farLands}; {vsync}, {limit}.";
        }

        void Run(Terminal.ConsoleEventArgs args)
        {
            var output = args.Context;
            var player = Player.m_localPlayer;
            var znet = ZNet.instance;
            if (player == null || znet == null || !znet.IsServer() || znet.IsDedicated())
            {
                output.AddString("farbases-demo works only in a single-player world, as the host.");
                return;
            }

            var builder = new Builder(player.GetPlayerID());
            var origin = player.transform.position;
            float yaw = player.transform.eulerAngles.y;
            var forward = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;

            // The house's near wall is 10 m ahead, and its door faces the player.
            builder.House(origin + forward * 14f, yaw, 4, 4, 2);
            builder.Tower(origin + forward * NearTowerDistance, NearTowerLevels);

            // Each run turns the rings and varies the villages, so a second run from the same spot adds new ones.
            int runSeed = System.Environment.TickCount;
            float turn = (runSeed & 0x7fffffff) % 360;
            int villages = 0, skipped = 0;
            for (int ring = 0; ring < RingDistances.Length; ring++)
            for (int i = 0; i < VillagesPerRing; i++)
            {
                float angle = yaw + turn + 360f / VillagesPerRing * i + 45f * ring;
                if (builder.FindLand(origin, RingDistances[ring], angle, VillageRadius, out var centre))
                {
                    builder.Village(centre, runSeed + ring * VillagesPerRing + i);
                    villages++;
                    Plugin.Log.LogInfo($"Demo: village at ({centre.x:0}, {centre.z:0}), {RingDistances[ring]:0} m away.");
                }
                else skipped++;
            }

            output.AddString($"Built {builder.Placed} pieces: one house 10 m ahead, a {NearTowerLevels * 2} m tower {NearTowerDistance:0} m ahead, and {villages} villages " +
                             $"({skipped} spots skipped for water or steep ground).");
            if (builder.Missing.Count > 0)
                output.AddString($"Pieces not found in this game: {string.Join(", ", builder.Missing)}.");
            StartCoroutine(ScanAndRefresh(output));
        }

        IEnumerator ScanAndRefresh(Terminal output)
        {
            var server = Plugin.Instance?.ServerSide;
            if (server == null) yield break;
            int before = server.Index.ScansFinished;
            server.Index.ScanSoon();
            float started = Time.realtimeSinceStartup;
            while (server.Index.ScansFinished == before && Time.realtimeSinceStartup - started < ScanWaitSeconds) yield return null;
            if (server.Index.ScansFinished == before)
            {
                output?.AddString("FarBases did not finish a scan within a minute; check BepInEx/LogOutput.log.");
                yield break;
            }
            Plugin.Instance.Sync.RequestSoon();
            output?.AddString("FarBases has scanned the new pieces and is fetching them; run 'farbases' in a few seconds.");
        }

        sealed class Builder
        {
            readonly long creator;
            public int Placed;
            public readonly SortedSet<string> Missing = new SortedSet<string>();

            public Builder(long creator) { this.creator = creator; }

            static float Ground(float x, float z)
            {
                var p = new Vector3(x, 0f, z);
                if (ZoneSystem.instance.IsZoneLoaded(p) && ZoneSystem.instance.GetGroundHeight(p, out float height)) return height;
                return WorldGenerator.instance.GetHeight(x, z);
            }

            // Walks around the ring from the given angle until it finds a dry, fairly flat spot.
            public bool FindLand(Vector3 origin, float distance, float startAngle, float radius, out Vector3 centre)
            {
                float water = ZoneSystem.instance.m_waterLevel;
                for (float step = 0f; step < 360f; step += 10f)
                {
                    var direction = Quaternion.Euler(0f, startAngle + step, 0f) * Vector3.forward;
                    centre = origin + direction * distance;
                    float low = float.MaxValue, high = float.MinValue;
                    for (int k = 0; k < 9; k++)
                    {
                        var offset = k == 0 ? Vector3.zero : Quaternion.Euler(0f, k * 45f, 0f) * Vector3.forward * radius;
                        float h = Ground(centre.x + offset.x, centre.z + offset.z);
                        low = Mathf.Min(low, h);
                        high = Mathf.Max(high, h);
                    }
                    if (low > water + 1f && high - low < 8f)
                    {
                        centre.y = Ground(centre.x, centre.z);
                        return true;
                    }
                }
                centre = Vector3.zero;
                return false;
            }

            public void Village(Vector3 centre, int seed)
            {
                var random = new System.Random(seed);
                Tower(centre, 6 + random.Next(5));
                Put("fire_pit", new Vector3(centre.x + 7f, Ground(centre.x + 7f, centre.z), centre.z), 0f);

                int houses = 5 + random.Next(3);
                float turn = (float)random.NextDouble() * 360f;
                for (int i = 0; i < houses; i++)
                {
                    float angle = turn + 360f / houses * i;
                    var spot = centre + Quaternion.Euler(0f, angle, 0f) * Vector3.forward * 16f;
                    House(spot, angle, 3 + random.Next(3), 4, 1 + random.Next(2));
                }
                Palisade(centre, 28f);
            }

            // A house of 2 m tiles, with its door in the wall facing back along its yaw.
            public void House(Vector3 centre, float yaw, int tilesWide, int tilesDeep, int storeys)
            {
                var rotation = Quaternion.Euler(0f, yaw, 0f);
                float halfW = tilesWide, halfD = tilesDeep;
                float ground = float.MaxValue;
                for (int sx = -1; sx <= 1; sx++)
                for (int sz = -1; sz <= 1; sz++)
                {
                    var corner = centre + rotation * new Vector3(sx * halfW, 0f, sz * halfD);
                    ground = Mathf.Min(ground, Ground(corner.x, corner.z));
                }

                Vector3 At(float x, float y, float z) => new Vector3(centre.x, ground, centre.z) + rotation * new Vector3(x, y, z);

                for (int level = 0; level <= storeys; level++)
                for (int i = 0; i < tilesWide; i++)
                for (int j = 0; j < tilesDeep; j++)
                    Put("wood_floor", At(-halfW + 1f + 2f * i, 2f * level, -halfD + 1f + 2f * j), yaw);

                int door = tilesWide / 2;
                for (int level = 0; level < storeys; level++)
                {
                    float y = 2f * level;
                    for (int i = 0; i < tilesWide; i++)
                    {
                        float x = -halfW + 1f + 2f * i;
                        Put(level == 0 && i == door ? "wood_door" : "woodwall", At(x, y, -halfD), yaw);
                        Put("woodwall", At(x, y, halfD), yaw);
                    }
                    for (int j = 0; j < tilesDeep; j++)
                    {
                        float z = -halfD + 1f + 2f * j;
                        Put("woodwall", At(-halfW, y, z), yaw + 90f);
                        Put("woodwall", At(halfW, y, z), yaw + 90f);
                    }
                }
            }

            // An 8 m square stone tower whose lowest levels sit below the lowest ground under it, so it rests on terrain.
            // Stone loses support with each piece stacked on it, which limits how tall it can stand once loaded.
            public void Tower(Vector3 centre, int levelsAboveGround)
            {
                const int Buried = 2;
                const float Half = 4f;
                float ground = Ground(centre.x, centre.z);
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                    ground = Mathf.Min(ground, Ground(centre.x + sx * Half, centre.z + sz * Half));

                float bottom = ground - 2f * Buried;
                int levels = Buried + levelsAboveGround;
                for (int level = 0; level < levels; level++)
                {
                    float y = bottom + 2f * level;
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Put("stone_wall_4x2", new Vector3(centre.x + side * 2f, y, centre.z - Half), 0f);
                        Put("stone_wall_4x2", new Vector3(centre.x + side * 2f, y, centre.z + Half), 0f);
                        Put("stone_wall_4x2", new Vector3(centre.x - Half, y, centre.z + side * 2f), 90f);
                        Put("stone_wall_4x2", new Vector3(centre.x + Half, y, centre.z + side * 2f), 90f);
                    }
                }
                float top = bottom + 2f * levels;
                for (int i = 0; i < 4; i++)
                for (int j = 0; j < 4; j++)
                    Put("stone_floor_2x2", new Vector3(centre.x - 3f + 2f * i, top, centre.z - 3f + 2f * j), 0f);
            }

            void Palisade(Vector3 centre, float radius)
            {
                int segments = Mathf.CeilToInt(2f * Mathf.PI * radius / 2f);
                for (int i = 0; i < segments; i++)
                {
                    float angle = 360f / segments * i;
                    var p = centre + Quaternion.Euler(0f, angle, 0f) * Vector3.forward * radius;
                    p.y = Ground(p.x, p.z);
                    Put(i == 0 ? "wood_gate" : "stake_wall", p, angle);
                }
            }

            void Put(string name, Vector3 position, float yaw)
            {
                var prefab = ZNetScene.instance.GetPrefab(name);
                if (prefab == null)
                {
                    Missing.Add(name);
                    return;
                }
                int hash = prefab.name.GetStableHashCode();
                var zdo = ZDOMan.instance.CreateNewZDO(position, hash);
                zdo.SetPrefab(hash);
                zdo.Persistent = true;
                zdo.SetRotation(Quaternion.Euler(0f, yaw, 0f));
                zdo.Set(ZDOVars.s_creator, creator);
                Placed++;
            }
        }
    }
}
