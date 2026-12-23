using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using FarBases.Client;
using FarBases.Server;
using HarmonyLib;

namespace FarBases
{
    // One DLL for both sides: on a server it keeps the list of player-built pieces and answers requests; on a client
    // it asks for them and draws them. A player who hosts from the game does both. Clients without it, and servers
    // without it, are unaffected: the request goes unanswered and the client says so once in its log.
    [BepInPlugin(Guid, "FarBases", Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "local.farbases";
        public const string Version = "0.1.0";
        const string CommandName = "farbases";

        public static ManualLogSource Log;
        public static Plugin Instance;
        public ClientStore Store => store;
        public ServerHandler ServerSide => server;
        public ClientSync Sync => sync;
        public double LastClientMs { get; private set; }

        Harmony harmony;
        Terminal.ConsoleCommand command;
        ServerHandler server;
        ClientStore store;
        ClientSync sync;
        ClayRenderer clay;
        ZRoutedRpc registeredOn;
        readonly System.Diagnostics.Stopwatch clientClock = new System.Diagnostics.Stopwatch();

        void Awake()
        {
            Log = Logger;
            Instance = this;
            Settings.Bind(Config);
            store = new ClientStore();
            sync = new ClientSync(store);
            clay = new ClayRenderer(store);
            harmony = new Harmony(Guid);
            harmony.PatchAll(typeof(Plugin));
            command = new Terminal.ConsoleCommand(CommandName, "farbases status | refresh | zones [count] | models", RunCommand);
            Log.LogInfo($"FarBases {Version} loaded (protocol {Protocol.Version}).");
        }

        void OnDestroy()
        {
            harmony?.UnpatchSelf();
            Unregister();
            store?.Save();
            clay?.Clear();
            var commands = (Dictionary<string, Terminal.ConsoleCommand>)AccessTools.Field(typeof(Terminal), "commands").GetValue(null);
            if (commands.TryGetValue(CommandName, out var current) && current == command) commands.Remove(CommandName);
        }

        void Update()
        {
            var znet = ZNet.instance;
            if (znet == null)
            {
                server = null;
                return;
            }
            if (ZRoutedRpc.instance != null && ZRoutedRpc.instance != registeredOn) Register();

            if (znet.IsServer())
            {
                if (server == null) server = new ServerHandler();
                server.Tick();
            }
            if (!znet.IsDedicated() && Settings.ClientEnabled.Value)
            {
                try
                {
                    clientClock.Restart();
                    sync.Tick();
                    clay.Tick();
                    LastClientMs = clientClock.Elapsed.TotalMilliseconds;
                }
                catch (Exception e)
                {
                    Settings.ClientEnabled.Value = false;
                    Log.LogError($"Distant bases turned off after an error; set Client.Enabled to true to try again. {e}");
                }
            }
        }

        void OnApplicationQuit() => store?.Save();

        // ZRoutedRpc has no way to remove a registration, and registering a name twice throws, so a reload by
        // ScriptEngine replaces the old handlers through its private table.
        void Register()
        {
            var rpc = ZRoutedRpc.instance;
            RemoveHandlers(rpc);
            rpc.Register<ZPackage>(Protocol.RequestRpc, (sender, pkg) => server?.OnRequest(sender, pkg));
            rpc.Register<ZPackage>(Protocol.ZonesRpc, OnZones);
            registeredOn = rpc;
        }

        // Routed messages can come from any player, so only replies from the server are taken. A dedicated server
        // draws nothing and takes none, except while the server test plugin checks a round trip.
        public static bool AcceptRepliesOnDedicated;

        void OnZones(long sender, ZPackage pkg)
        {
            var znet = ZNet.instance;
            if (znet == null) return;
            if (znet.IsDedicated() && !AcceptRepliesOnDedicated) return;
            long serverId = znet.IsServer() ? ZDOMan.GetSessionID() : znet.GetServerPeer()?.m_uid ?? 0L;
            if (sender != serverId)
            {
                Log.LogWarning($"Ignored distant-base data from peer {sender}, which is not the server.");
                return;
            }
            sync.OnZones(sender, pkg);
        }

        void Unregister()
        {
            if (registeredOn != null && registeredOn == ZRoutedRpc.instance) RemoveHandlers(registeredOn);
            registeredOn = null;
        }

        static void RemoveHandlers(ZRoutedRpc rpc)
        {
            var functions = (System.Collections.IDictionary)AccessTools.Field(typeof(ZRoutedRpc), "m_functions").GetValue(rpc);
            functions.Remove(Protocol.RequestRpc.GetStableHashCode());
            functions.Remove(Protocol.ZonesRpc.GetStableHashCode());
        }

        void RunCommand(Terminal.ConsoleEventArgs args)
        {
            var output = args.Context;
            string verb = args.Length >= 2 ? args[1] : "status";
            if (verb == "zones" || verb == "models")
            {
                var player = Player.m_localPlayer;
                int count = args.Length >= 3 && int.TryParse(args[2], out int n) ? n : 12;
                var lines = verb == "models" ? clay.DescribeModels()
                    : player != null ? clay.DescribeZones(player.transform.position, count) : new[] { "No local player." };
                foreach (var line in lines)
                {
                    output.AddString(line);
                    Log.LogInfo(line);
                }
                return;
            }
            if (verb == "refresh")
            {
                sync.RequestSoon();
                output.AddString("Asking the server for changes now.");
                return;
            }
            int pieces = 0;
            foreach (var zone in store.Zones.Values) pieces += zone.Pieces.Length;
            output.AddString($"FarBases {Version}: {store.Zones.Count} zones, {pieces} pieces known; {sync.Status}.");
            output.AddString($"Drawing {clay.LastInstances} pieces ({clay.LastOverlayInstances} that the game has loaded but culled) in {clay.LastDrawCalls} draw calls; {clay.CellCount} cells, " +
                             $"{clay.ModelCount} models, {clay.MaterialCount} colours, shader {clay.ShaderName}.");
            if (server != null)
                output.AddString($"Server side: {server.Index.TotalPieces} pieces in {server.Index.Zones.Count} zones.");
        }
    }
}
