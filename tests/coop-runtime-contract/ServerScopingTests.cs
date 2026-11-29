using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Autofac;
using Common;
using Common.Messaging;
using Common.Network;
using Common.PacketHandlers;
using Common.Serialization;
using Coop.Core.Server.Connections;
using GameInterface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using ImprovedGarrisons.CoopIntegration.Protocol;
using ImprovedGarrisons.SaveSystem.SaveData.DataTypes;
using LiteNetLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace ImprovedGarrisons.CoopRuntimeContract;

public static partial class ContractRunner
{
    // Two player clans and one peer with no player record: every StateSync the server actually sends must
    // carry only the receiving player's own clan's settlements, both in request replies and in broadcasts.
    private static void TestServerScopesStateSyncToEachPlayersClan()
    {
        using SettingsTownFixture fixture = new();
        PropertyInfo campaignProperty = typeof(Campaign).GetProperty("Current", BindingFlags.Public | BindingFlags.Static)!;
        object? previousCampaign = campaignProperty.GetValue(null);
        try
        {
            Clan alphaClan = fixture.Clan;
            SettingsSetField(fixture.Settlement, "_name", new TextObject("Alpha Town"));
            (Settlement betaSettlement, Clan betaClan) = ScopingTown("Beta Castle", "scoping-beta-clan", "scoping-beta-castle");
            Campaign campaign = (Campaign)RuntimeHelpers.GetUninitializedObject(typeof(Campaign));
            CampaignObjectManager objects = (CampaignObjectManager)RuntimeHelpers.GetUninitializedObject(typeof(CampaignObjectManager));
            typeof(CampaignObjectManager).GetProperty("Settlements")!.SetValue(objects, new MBList<Settlement> { fixture.Settlement, betaSettlement });
            typeof(Campaign).GetProperty("CampaignObjectManager")!.SetValue(campaign, objects);
            campaignProperty.SetValue(null, campaign);

            Main.GarrisonBehavior.SettlementSettingsData.Clear();
            ModInformation.IsServer = true;
            MessageBroker broker = new();
            PeerRecordingNetwork network = new();
            NetPeer alphaPeer = ConnectedPeer();
            NetPeer betaPeer = ConnectedPeer();
            NetPeer strangerPeer = ConnectedPeer();
            ScopingConnections connections = new(alphaPeer, betaPeer, strangerPeer);
            IPlayerManager players = DispatchProxy.Create<IPlayerManager, ScopingLookupProxy>();
            ScopingLookupProxy lookup = (ScopingLookupProxy)players;
            lookup.Players[alphaPeer] = new Player("alpha-controller", "alpha-hero", "alpha-party", alphaClan.StringId, "alpha-character");
            lookup.Players[betaPeer] = new Player("beta-controller", "beta-hero", "beta-party", betaClan.StringId, "beta-character");
            lookup.Clans[alphaClan.StringId] = alphaClan;
            lookup.Clans[betaClan.StringId] = betaClan;
            IObjectManager objectManager = DispatchProxy.Create<IObjectManager, ScopingLookupProxy>();
            ((ScopingLookupProxy)objectManager).Clans[alphaClan.StringId] = alphaClan;
            ((ScopingLookupProxy)objectManager).Clans[betaClan.StringId] = betaClan;

            using IContainer container = BuildContainer(builder =>
            {
                builder.RegisterInstance(connections).As<IConnectionCollection>();
                builder.RegisterInstance(players).As<IPlayerManager>();
                builder.RegisterInstance(objectManager).As<IObjectManager>();
                RegisterCommon(builder, broker, network, new SerializableTypeMapper());
            });
            ContainerProvider.SetContainer(container);
            InvokeTransport("Poll");

            // Settings exist only after Coop finished restoring, the same moment real players see them.
            Main.GarrisonBehavior.SettlementSettingsData["Alpha Town"] = new GarrisonSettings();
            Main.GarrisonBehavior.SettlementSettingsData["Beta Castle"] = new GarrisonSettings();
            foreach (NetPeer peer in new[] { alphaPeer, betaPeer, strangerPeer })
            {
                broker.Publish(peer, new ConfigRequest { RequestId = "scoping-" + Guid.NewGuid().ToString("N") });
            }

            GetTransportType().GetMethod("BroadcastState", BindingFlags.Public | BindingFlags.Static)!
                .Invoke(null, new object[] { string.Empty, 1L });

            AssertScopedStateSyncs(network, alphaPeer, "alpha", AlphaOnly);
            AssertScopedStateSyncs(network, betaPeer, "beta", BetaOnly);
            AssertScopedStateSyncs(network, strangerPeer, "unidentified", Array.Empty<string>());
            Console.WriteLine("PASS two-clan StateSync scoping: each player's reply and broadcast carry only their clan's settlements; an unidentified peer gets none");
        }
        finally
        {
            campaignProperty.SetValue(null, previousCampaign);
            ResetIntegrationTransport();
        }
    }

    private static readonly string[] AlphaOnly = { "Alpha Town" };
    private static readonly string[] BetaOnly = { "Beta Castle" };

    private static void AssertScopedStateSyncs(PeerRecordingNetwork network, NetPeer peer, string who, string[] expected)
    {
        List<(StateSync Message, bool Immediate)> syncs = network.Sent
            .Where(sent => ReferenceEquals(sent.Peer, peer) && sent.Message is StateSync)
            .Select(sent => ((StateSync)sent.Message, sent.Immediate))
            .ToList();
        Assert(syncs.Any(sync => sync.Immediate), "The " + who + " peer's config request got no StateSync reply.");
        Assert(syncs.Any(sync => !sync.Immediate), "The " + who + " peer got no StateSync broadcast.");
        foreach ((StateSync message, bool immediate) in syncs)
        {
            string[] carried = SettlementsIn(message.SettingsText);
            Assert(carried.SequenceEqual(expected),
                "The " + who + " peer's " + (immediate ? "reply" : "broadcast") + " carried [" + string.Join(", ", carried)
                + "] instead of [" + string.Join(", ", expected) + "].");
        }
    }

    private static string[] SettlementsIn(string? settingsText)
    {
        return (settingsText ?? string.Empty)
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith('[') && line.EndsWith(']'))
            .Select(line => Encoding.UTF8.GetString(Convert.FromBase64String(line[1..^1])))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
    }

    private static (Settlement Settlement, Clan Clan) ScopingTown(string name, string clanId, string settlementId)
    {
        Clan clan = (Clan)RuntimeHelpers.GetUninitializedObject(typeof(Clan));
        clan.StringId = clanId;
        Settlement settlement = (Settlement)RuntimeHelpers.GetUninitializedObject(typeof(Settlement));
        settlement.StringId = settlementId;
        SettingsSetField(settlement, "_name", new TextObject(name));
        PartyBase party = (PartyBase)RuntimeHelpers.GetUninitializedObject(typeof(PartyBase));
        SettingsSetField(party, "<Settlement>k__BackingField", settlement);
        SettingsSetField(settlement, "<Party>k__BackingField", party);
        Town town = (Town)RuntimeHelpers.GetUninitializedObject(typeof(Town));
        SettingsSetField(town, "_owner", party);
        SettingsSetField(town, "_ownerClan", clan);
        SettingsSetField(town, "_isCastle", true);
        settlement.Town = town;
        return (settlement, clan);
    }

    private static NetPeer ConnectedPeer()
    {
        NetPeer peer = (NetPeer)RuntimeHelpers.GetUninitializedObject(typeof(NetPeer));
        FieldInfo state = typeof(NetPeer).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .First(field => field.FieldType == typeof(ConnectionState));
        state.SetValue(peer, ConnectionState.Connected);
        return peer;
    }

    private sealed class PeerRecordingNetwork : INetwork
    {
        public List<(NetPeer? Peer, IMessage Message, bool Immediate)> Sent { get; } = new();
        public INetworkConfig Config => null!;
        public void Send(NetPeer netPeer, IPacket packet) { }
        public void SendImmediate(NetPeer netPeer, IPacket packet) { }
        public void SendAll(IPacket packet) { }
        public void SendAllBut(NetPeer excludedPeer, IPacket packet) { }
        public void Send(NetPeer netPeer, IMessage message) => Sent.Add((netPeer, message, false));
        public void SendImmediate(NetPeer netPeer, IMessage message) => Sent.Add((netPeer, message, true));
        public void SendAll(IMessage message) => Sent.Add((null, message, false));
        public void SendAllBut(NetPeer excludedPeer, IMessage message) => Sent.Add((null, message, false));
        public void FlushPendingMessages() { }
        public void Start() { }
        public void Dispose() { }
    }

    private sealed class ScopingConnections : IConnectionCollection
    {
        private readonly List<IConnectionLogic> connections;

        public ScopingConnections(params NetPeer[] peers)
        {
            connections = peers.Select(peer =>
            {
                IConnectionLogic connection = DispatchProxy.Create<IConnectionLogic, ScopingConnectionProxy>();
                ((ScopingConnectionProxy)(object)connection).Peer = peer;
                return connection;
            }).ToList();
        }

        public IEnumerable<IConnectionLogic> LoadingPeers => Array.Empty<IConnectionLogic>();
        public bool HasCompletedCampaignSynchronization(NetPeer peer) => true;
        public IEnumerator<IConnectionLogic> GetEnumerator() => connections.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public void Dispose() { }
    }

    public class ScopingConnectionProxy : DispatchProxy
    {
        public NetPeer? Peer { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "get_Peer")
            {
                return Peer;
            }

            Type returnType = targetMethod?.ReturnType ?? typeof(void);
            return returnType == typeof(void) || !returnType.IsValueType ? null : Activator.CreateInstance(returnType);
        }
    }

    public class ScopingLookupProxy : DispatchProxy
    {
        public Dictionary<NetPeer, Player> Players { get; } = new(ReferenceEqualityComparer.Instance);
        public Dictionary<string, Clan> Clans { get; } = new(StringComparer.Ordinal);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "get_Players")
            {
                return Players.Values.ToArray();
            }
            if (targetMethod?.Name == "TryGetPlayer" && args != null)
            {
                bool found = args[0] is NetPeer peer && Players.TryGetValue(peer, out Player? player) && (args[1] = player) != null;
                return found;
            }
            if (targetMethod?.Name == "TryGetObject" && args != null)
            {
                bool found = args[0] is string id && Clans.TryGetValue(id, out Clan? clan) && (args[1] = clan) != null;
                return found;
            }

            Type returnType = targetMethod?.ReturnType ?? typeof(void);
            return returnType == typeof(void) || !returnType.IsValueType ? null : Activator.CreateInstance(returnType);
        }
    }
}
