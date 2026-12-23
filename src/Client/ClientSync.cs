using System;
using UnityEngine;

namespace FarBases.Client
{
    // Asks the server for changed zones on joining, every RefreshMinutes, and after the player has moved 1 km.
    public sealed class ClientSync
    {
        const float FirstRequestDelay = 10f;
        const float MoveDistance = 1000f;
        const float ReplyTimeout = 60f;

        readonly ClientStore store;
        float joinedAt = -1f, lastRequestAt = -1f;
        Vector3 lastRequestCenter;
        bool waiting;
        int repliesForRequest, zonesForRequest;
        bool warnedNoReply;

        public string Status { get; private set; } = "not asked yet";

        public ClientSync(ClientStore store) { this.store = store; }

        public void RequestSoon()
        {
            waiting = false;
            if (lastRequestAt >= 0f) lastRequestAt = -1f;
            joinedAt = Time.realtimeSinceStartup - FirstRequestDelay;
        }

        public void Tick()
        {
            var player = Player.m_localPlayer;
            if (player == null || ZNet.instance == null || ZRoutedRpc.instance == null)
            {
                joinedAt = -1f;
                return;
            }
            float now = Time.realtimeSinceStartup;
            if (joinedAt < 0f)
            {
                joinedAt = now;
                lastRequestAt = -1f;
                waiting = false;
                store.Open(ZNet.instance.GetWorldUID());
            }

            if (waiting && now - lastRequestAt > ReplyTimeout)
            {
                waiting = false;
                Status = "no reply from the server";
                if (!warnedNoReply)
                    Plugin.Log.LogWarning("The server did not answer within a minute. It probably does not run far-bases, or it ignored the request.");
                warnedNoReply = true;
            }

            var position = player.transform.position;
            bool due = lastRequestAt < 0f
                ? now - joinedAt >= FirstRequestDelay
                : !waiting && (now - lastRequestAt >= Settings.RefreshMinutes.Value * 60f
                               || Vector2.Distance(new Vector2(position.x, position.z), new Vector2(lastRequestCenter.x, lastRequestCenter.z)) > MoveDistance);
            if (due) Request(position, now);
        }

        void Request(Vector3 position, float now)
        {
            var request = new ZoneRequest { CenterX = position.x, CenterZ = position.z, Radius = Settings.DrawDistance.Value + MoveDistance };
            foreach (var pair in store.Zones) request.Known[pair.Key] = pair.Value.Fingerprint;
            ZRoutedRpc.instance.InvokeRoutedRPC(Protocol.RequestRpc, Protocol.WriteRequest(request));
            lastRequestAt = now;
            lastRequestCenter = position;
            waiting = true;
            repliesForRequest = zonesForRequest = 0;
            Status = "waiting for the server";
            Plugin.Log.LogInfo($"Asked the server for changes within {request.Radius:0} m of ({position.x:0}, {position.z:0}); " +
                               $"{request.Known.Count} zones already known.");
        }

        public void OnZones(long sender, ZPackage pkg)
        {
            try
            {
                var zones = Protocol.ReadChunk(pkg, out int version, out int requestId, out bool last);
                if (zones == null)
                {
                    Plugin.Log.LogWarning($"The server speaks far-bases protocol {version}; this client speaks {Protocol.Version}. Update one of them.");
                    Status = "protocol mismatch";
                    waiting = false;
                    return;
                }
                store.Apply(zones);
                repliesForRequest++;
                zonesForRequest += zones.Count;
                if (!last) return;
                waiting = false;
                warnedNoReply = false;
                store.Save();
                Status = $"up to date as of {DateTime.Now:HH:mm}";
                Plugin.Log.LogInfo($"The server sent {zonesForRequest} changed zones in {repliesForRequest} chunks; {store.Zones.Count} zones known.");
            }
            catch (Exception e)
            {
                waiting = false;
                Status = "error reading a reply";
                Plugin.Log.LogError($"Could not read a reply from the server: {e}");
            }
        }
    }
}
