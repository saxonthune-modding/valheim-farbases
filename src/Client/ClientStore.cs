using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;

namespace FarBases.Client
{
    // The zones this client has received, kept on disk per world so distant bases show at once on the next visit.
    public sealed class ClientStore
    {
        const int FileVersion = 1;

        public readonly Dictionary<Vector2s, ZoneRecord> Zones = new Dictionary<Vector2s, ZoneRecord>();
        public long WorldUid { get; private set; }
        public int Revision { get; private set; }
        bool dirty;

        string FilePath => Path.Combine(Paths.CachePath, "far-bases", $"{WorldUid}.bin");

        public void Open(long worldUid)
        {
            if (worldUid == WorldUid) return;
            Save();
            Zones.Clear();
            WorldUid = worldUid;
            Revision++;
            try
            {
                if (!File.Exists(FilePath)) return;
                var pkg = new ZPackage(File.ReadAllBytes(FilePath));
                if (pkg.ReadInt() != FileVersion || pkg.ReadInt() != Protocol.Version) return;
                int count = pkg.ReadInt();
                for (int i = 0; i < count; i++)
                {
                    var zone = Protocol.ReadZone(new ZPackage(pkg.ReadByteArray()));
                    Zones[zone.Zone] = zone;
                }
                Plugin.Log.LogInfo($"Loaded {Zones.Count} zones of distant bases from the cache.");
            }
            catch (Exception e)
            {
                Zones.Clear();
                Plugin.Log.LogWarning($"The cache {FilePath} could not be read, so it starts empty: {e.Message}");
            }
        }

        public void Apply(List<ZoneRecord> zones)
        {
            foreach (var zone in zones)
            {
                if (zone.Pieces.Length == 0) Zones.Remove(zone.Zone);
                else Zones[zone.Zone] = zone;
            }
            if (zones.Count == 0) return;
            Revision++;
            dirty = true;
        }

        public void Save()
        {
            if (!dirty || WorldUid == 0) return;
            dirty = false;
            try
            {
                var pkg = new ZPackage();
                pkg.Write(FileVersion);
                pkg.Write(Protocol.Version);
                pkg.Write(Zones.Count);
                foreach (var zone in Zones.Values) pkg.Write(Protocol.ZoneBlob(zone));
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                string temp = FilePath + ".tmp";
                File.WriteAllBytes(temp, pkg.GetArray());
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(temp, FilePath);
            }
            catch (Exception e) { Plugin.Log.LogWarning($"Could not save the cache {FilePath}: {e.Message}"); }
        }
    }
}
