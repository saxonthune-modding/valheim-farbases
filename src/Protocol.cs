using System.Collections.Generic;
using UnityEngine;

namespace FarBases
{
    // One player-built piece as the server sends it and the client stores it.
    public struct PieceRecord
    {
        public int Prefab;
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Scale; // zero: the prefab's own scale, as the game does when the object never stored one
    }

    public sealed class ZoneRecord
    {
        public Vector2s Zone;
        public ulong Fingerprint;
        public PieceRecord[] Pieces;
    }

    public sealed class ZoneRequest
    {
        public float CenterX, CenterZ, Radius;
        public readonly Dictionary<Vector2s, ulong> Known = new Dictionary<Vector2s, ulong>();
    }

    // The messages between client and server. Every message starts with the protocol version, so a server and a
    // client from different releases notice it and log it instead of misreading each other.
    public static class Protocol
    {
        public const int Version = 1;
        public const string RequestRpc = "FarBases_Request";
        public const string ZonesRpc = "FarBases_Zones";

        // A zone record with no pieces tells the client the zone has none left.
        public const ulong EmptyFingerprint = 0;

        public static ZPackage WriteRequest(ZoneRequest request)
        {
            var pkg = new ZPackage();
            pkg.Write(Version);
            pkg.Write(request.CenterX);
            pkg.Write(request.CenterZ);
            pkg.Write(request.Radius);
            pkg.Write(request.Known.Count);
            foreach (var pair in request.Known)
            {
                pkg.Write(pair.Key.x);
                pkg.Write(pair.Key.y);
                pkg.Write(pair.Value);
            }
            return pkg;
        }

        public static ZoneRequest ReadRequest(ZPackage pkg, out int version)
        {
            version = pkg.ReadInt();
            if (version != Version) return null;
            var request = new ZoneRequest { CenterX = pkg.ReadSingle(), CenterZ = pkg.ReadSingle(), Radius = pkg.ReadSingle() };
            int count = pkg.ReadInt();
            for (int i = 0; i < count; i++)
            {
                var zone = new Vector2s(pkg.ReadShort(), pkg.ReadShort());
                request.Known[zone] = pkg.ReadULong();
            }
            return request;
        }

        public static void WriteZone(ZPackage pkg, ZoneRecord zone)
        {
            pkg.Write(zone.Zone.x);
            pkg.Write(zone.Zone.y);
            pkg.Write(zone.Fingerprint);
            pkg.Write(zone.Pieces.Length);
            foreach (var piece in zone.Pieces) WritePiece(pkg, piece);
        }

        public static ZoneRecord ReadZone(ZPackage pkg)
        {
            var zone = new ZoneRecord { Zone = new Vector2s(pkg.ReadShort(), pkg.ReadShort()), Fingerprint = pkg.ReadULong() };
            int count = pkg.ReadInt();
            zone.Pieces = new PieceRecord[count];
            for (int i = 0; i < count; i++) zone.Pieces[i] = ReadPiece(pkg);
            return zone;
        }

        static void WritePiece(ZPackage pkg, PieceRecord piece)
        {
            pkg.Write(piece.Prefab);
            pkg.Write(piece.Position);
            pkg.Write(piece.Rotation);
            bool scaled = piece.Scale != Vector3.zero;
            pkg.Write(scaled);
            if (scaled) pkg.Write(piece.Scale);
        }

        static PieceRecord ReadPiece(ZPackage pkg)
        {
            var piece = new PieceRecord { Prefab = pkg.ReadInt(), Position = pkg.ReadVector3(), Rotation = pkg.ReadQuaternion(), Scale = Vector3.zero };
            if (pkg.ReadBool()) piece.Scale = pkg.ReadVector3();
            return piece;
        }

        // A reply is one or more chunks; the last one has Last set, so the client knows the server has finished.
        public static ZPackage WriteChunk(int requestId, bool last, List<byte[]> zoneBlobs)
        {
            var body = new ZPackage();
            body.Write(zoneBlobs.Count);
            foreach (var blob in zoneBlobs) body.Write(blob);
            var pkg = new ZPackage();
            pkg.Write(Version);
            pkg.Write(requestId);
            pkg.Write(last);
            pkg.Write(body.GetCompressed());
            return pkg;
        }

        public static List<ZoneRecord> ReadChunk(ZPackage pkg, out int version, out int requestId, out bool last)
        {
            requestId = 0;
            last = false;
            version = pkg.ReadInt();
            if (version != Version) return null;
            requestId = pkg.ReadInt();
            last = pkg.ReadBool();
            var body = new ZPackage(Utils.Decompress(pkg.ReadByteArray()));
            int count = body.ReadInt();
            var zones = new List<ZoneRecord>(count);
            for (int i = 0; i < count; i++) zones.Add(ReadZone(new ZPackage(body.ReadByteArray())));
            return zones;
        }

        public static byte[] ZoneBlob(ZoneRecord zone)
        {
            var pkg = new ZPackage();
            WriteZone(pkg, zone);
            return pkg.GetArray();
        }

        // Order-independent, so the server can add pieces in whatever order it finds them.
        public static ulong Fingerprint(PieceRecord[] pieces)
        {
            if (pieces.Length == 0) return EmptyFingerprint;
            ulong sum = (ulong)pieces.Length * 0x9E3779B97F4A7C15UL;
            foreach (var p in pieces)
            {
                ulong h = (uint)p.Prefab;
                h = Mix(h ^ (ulong)Mathf.RoundToInt(p.Position.x * 100f) << 1);
                h = Mix(h ^ (ulong)Mathf.RoundToInt(p.Position.y * 100f) << 2);
                h = Mix(h ^ (ulong)Mathf.RoundToInt(p.Position.z * 100f) << 3);
                h = Mix(h ^ (ulong)Mathf.RoundToInt(p.Rotation.x * 10000f) ^ (ulong)Mathf.RoundToInt(p.Rotation.y * 10000f) << 16
                          ^ (ulong)Mathf.RoundToInt(p.Rotation.z * 10000f) << 32 ^ (ulong)Mathf.RoundToInt(p.Rotation.w * 10000f) << 48);
                h = Mix(h ^ (ulong)Mathf.RoundToInt(p.Scale.x * 1000f) ^ (ulong)Mathf.RoundToInt(p.Scale.y * 1000f) << 21
                          ^ (ulong)Mathf.RoundToInt(p.Scale.z * 1000f) << 42);
                sum += h;
            }
            return sum == EmptyFingerprint ? 1 : sum;
        }

        static ulong Mix(ulong z)
        {
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }
}
