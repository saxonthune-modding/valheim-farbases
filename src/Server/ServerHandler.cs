using System;
using System.Collections.Generic;
using UnityEngine;

namespace FarBases.Server
{
    // Answers client requests from the piece index and sends the replies at a limited rate. Every entry point catches
    // its own exceptions and counts them; after too many, the server side turns itself off and says so in the log,
    // so a bug here cannot keep disturbing the server.
    public sealed class ServerHandler
    {
        const int ChunkBytes = 48 * 1024;
        const int MaxErrors = 20;

        struct Outgoing
        {
            public long Peer;
            public ZPackage Package;
            public int Bytes;
        }

        readonly PieceIndex index = new PieceIndex();
        readonly Dictionary<long, float> lastRequestAt = new Dictionary<long, float>();
        readonly Queue<Outgoing> outgoing = new Queue<Outgoing>();
        float sendAllowance;
        int errors;
        bool disabled;
        bool announced;

        int requestsServed, requestsIgnored, requestsRejected;
        long bytesSent;
        float nextSummaryAt;

        public PieceIndex Index => index;

        public void Tick()
        {
            if (disabled || !Settings.ServerEnabled.Value) return;
            try
            {
                if (!announced) Announce();
                index.Tick();
                Send();
                if (Time.realtimeSinceStartup >= nextSummaryAt) Summary();
            }
            catch (Exception e) { Fail("tick", e); }
        }

        void Announce()
        {
            announced = true;
            nextSummaryAt = Time.realtimeSinceStartup + Settings.SummaryIntervalMinutes.Value * 60f;
            Plugin.Log.LogInfo($"Server side on: scan every {Settings.ScanIntervalMinutes.Value} min within {Settings.ScanBudgetMs.Value} ms a frame, " +
                               $"radius up to {Settings.MaxRadius.Value} m, at most one request per client every " +
                               $"{Settings.MinRequestIntervalSeconds.Value} s, sending up to {Settings.SendBytesPerSecond.Value / 1024} KB/s.");
        }

        void Summary()
        {
            nextSummaryAt = Time.realtimeSinceStartup + Settings.SummaryIntervalMinutes.Value * 60f;
            Plugin.Log.LogInfo($"Summary: {index.TotalPieces} pieces in {index.Zones.Count} zones; {requestsServed} requests answered, " +
                               $"{requestsIgnored} ignored as too frequent, {requestsRejected} rejected; {bytesSent / 1024} KB sent; " +
                               $"{outgoing.Count} chunks waiting; {errors} errors.");
        }

        public void OnRequest(long sender, ZPackage pkg)
        {
            if (disabled || !Settings.ServerEnabled.Value) return;
            try { HandleRequest(sender, pkg); }
            catch (Exception e) { Fail("request", e); }
        }

        void HandleRequest(long sender, ZPackage pkg)
        {
            string who = PeerName(sender);
            var request = Protocol.ReadRequest(pkg, out int version);
            if (request == null)
            {
                requestsRejected++;
                Plugin.Log.LogWarning($"Request from {who} uses protocol {version}; this server speaks {Protocol.Version}. Ignored.");
                return;
            }

            float now = Time.realtimeSinceStartup;
            bool fromHost = !ZNet.instance.IsDedicated() && sender == ZDOMan.GetSessionID();
            if (!fromHost && lastRequestAt.TryGetValue(sender, out float last) && now - last < Settings.MinRequestIntervalSeconds.Value)
            {
                requestsIgnored++;
                Plugin.Log.LogInfo($"Ignored a request from {who}: the last one was {now - last:0} s ago.");
                return;
            }
            lastRequestAt[sender] = now;

            int requestId = (int)(now * 1000f);
            if (!index.HasScanned)
            {
                Queue(sender, Protocol.WriteChunk(requestId, true, new List<byte[]>()));
                Plugin.Log.LogInfo($"Request from {who} arrived before the first scan finished; sent an empty reply.");
                return;
            }

            float radius = Mathf.Min(request.Radius, Settings.MaxRadius.Value);
            var center = new Vector3(request.CenterX, 0f, request.CenterZ);
            var blobs = new List<byte[]>();
            int zonesSent = 0, piecesSent = 0, zonesUnchanged = 0, zonesRemoved = 0, chunks = 0, bytes = 0, chunkBytes = 0;

            void Flush(bool lastChunk)
            {
                var chunk = Protocol.WriteChunk(requestId, lastChunk, blobs);
                bytes += Queue(sender, chunk);
                chunks++;
                blobs.Clear();
                chunkBytes = 0;
            }

            void Add(byte[] blob)
            {
                if (chunkBytes > 0 && chunkBytes + blob.Length > ChunkBytes) Flush(false);
                blobs.Add(blob);
                chunkBytes += blob.Length;
            }

            foreach (var pair in index.Zones)
            {
                if (!InRange(pair.Key, center, radius)) continue;
                if (request.Known.TryGetValue(pair.Key, out ulong known) && known == pair.Value.Fingerprint) { zonesUnchanged++; continue; }
                Add(pair.Value.Blob);
                zonesSent++;
                piecesSent += pair.Value.PieceCount;
            }
            foreach (var pair in request.Known)
            {
                if (index.Zones.ContainsKey(pair.Key) || !InRange(pair.Key, center, radius)) continue;
                Add(Protocol.ZoneBlob(new ZoneRecord { Zone = pair.Key, Fingerprint = Protocol.EmptyFingerprint, Pieces = new PieceRecord[0] }));
                zonesRemoved++;
            }
            Flush(true);

            requestsServed++;
            Plugin.Log.LogInfo($"Request from {who}: centre ({request.CenterX:0}, {request.CenterZ:0}), radius {radius:0} m, " +
                               $"client knew {request.Known.Count} zones; sending {zonesSent} changed zones ({piecesSent} pieces) " +
                               $"and {zonesRemoved} emptied zones, {zonesUnchanged} unchanged; {bytes / 1024.0:0.0} KB in {chunks} chunks.");
        }

        static bool InRange(Vector2s zone, Vector3 center, float radius)
        {
            var pos = ZoneSystem.GetZonePos(zone);
            float dx = pos.x - center.x, dz = pos.z - center.z;
            float reach = radius + 46f; // half a zone's diagonal
            return dx * dx + dz * dz <= reach * reach;
        }

        int Queue(long peer, ZPackage pkg)
        {
            int size = pkg.Size();
            outgoing.Enqueue(new Outgoing { Peer = peer, Package = pkg, Bytes = size });
            return size;
        }

        void Send()
        {
            int rate = Settings.SendBytesPerSecond.Value;
            sendAllowance = Mathf.Min(sendAllowance + rate * Time.unscaledDeltaTime, rate);
            while (outgoing.Count > 0 && sendAllowance >= Mathf.Min(outgoing.Peek().Bytes, rate))
            {
                var item = outgoing.Dequeue();
                sendAllowance -= item.Bytes;
                if (ZNet.instance.GetPeer(item.Peer) == null && item.Peer != ZDOMan.GetSessionID()) continue;
                ZRoutedRpc.instance.InvokeRoutedRPC(item.Peer, Protocol.ZonesRpc, item.Package);
                bytesSent += item.Bytes;
            }
        }

        static string PeerName(long uid)
        {
            var peer = ZNet.instance?.GetPeer(uid);
            return peer != null ? $"'{peer.m_playerName}'" : $"peer {uid}";
        }

        void Fail(string where, Exception e)
        {
            errors++;
            Plugin.Log.LogError($"Error in the server side ({where}), {errors} so far: {e}");
            if (errors < MaxErrors) return;
            disabled = true;
            outgoing.Clear();
            Plugin.Log.LogError($"Server side turned off after {errors} errors. The game itself is unaffected; restart the server to try again.");
        }
    }
}
