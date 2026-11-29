using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace SpireRecharted;

// Discovered by the game's message registry after mod initialization.
internal sealed class RechartedSettingsMessage : INetMessage
{
    private const int MaxPayloadBytes = 4096;
    private byte[] payload = [];

    public RechartedSettingsMessage() { }
    internal RechartedSettingsMessage(Settings settings) => payload = JsonSerializer.SerializeToUtf8Bytes(settings);
    public bool ShouldBroadcast => false;
    public bool ShouldBuffer => false;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.VeryDebug;

    public void Serialize(PacketWriter writer)
    {
        if (payload.Length > MaxPayloadBytes) throw new InvalidDataException("Spire Recharted settings exceed the packet limit.");
        writer.WriteUShort((ushort)payload.Length);
        writer.WriteBytes(payload, payload.Length);
    }

    public void Deserialize(PacketReader reader)
    {
        int length = reader.ReadUShort();
        if (length is < 1 or > MaxPayloadBytes) throw new InvalidDataException("Invalid Spire Recharted settings packet size.");
        payload = new byte[length];
        reader.ReadBytes(payload, length);
    }

    internal Settings ReadSettings()
    {
        var settings = JsonSerializer.Deserialize<Settings>(payload)
            ?? throw new InvalidDataException("Missing Spire Recharted settings.");
        settings.Validate();
        return settings;
    }
}

internal static class MultiplayerCompatibility
{
    private sealed record ActiveRun(ulong Seed, GameMode Mode, ulong[] Players, Settings Settings);

    private static readonly ConditionalWeakTable<INetGameService, Settings> pending = new();
    private static readonly ConditionalWeakTable<INetGameService, ActiveRun> activeRuns = new();
    private static readonly ConditionalWeakTable<INetGameService, SerializableRun> loading = new();

    private static void SetPending(INetGameService net, Settings settings)
    {
        pending.Remove(net);
        pending.Add(net, settings);
    }

    private static void Bind(RunState state, INetGameService net, bool isReload = false)
    {
        if (net.Type is not (NetGameType.Host or NetGameType.Client)) return;
        ulong[] players = state.Players.Select(player => player.NetId).ToArray();
        if (!pending.TryGetValue(net, out Settings? settings))
        {
            // Quick SL replaces RunState through the existing connection without starting a new lobby.
            if (!isReload || !activeRuns.TryGetValue(net, out ActiveRun? active) ||
                active.Seed != state.Rng.Seed || active.Mode != state.GameMode || !active.Players.SequenceEqual(players))
                throw new InvalidOperationException("Spire Recharted did not receive the host's run settings.");
            settings = active.Settings;
        }
        pending.Remove(net);
        loading.Remove(net);
        Configuration.BindRun(state, settings);
        activeRuns.Remove(net);
        activeRuns.Add(net, new ActiveRun(state.Rng.Seed, state.GameMode, players, settings));
    }

    private static void Announce(INetGameService net, Settings settings)
    {
        SetPending(net, settings);
        net.SendMessage(new RechartedSettingsMessage(settings));
    }

    [HarmonyPatch(typeof(NetClientGameService), MethodType.Constructor, typeof(PeerVersionInfo))]
    private static class ClientConnection
    {
        private static void Postfix(NetClientGameService __instance)
        {
            __instance.RegisterMessageHandler<RechartedSettingsMessage>((message, senderId) =>
            {
                if (senderId == __instance.NetClient?.HostNetId)
                    SetPending(__instance, message.ReadSettings());
            });
        }
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpNewMultiplayer))]
    private static class StartRun
    {
        private static void Prefix(RunState state, StartRunLobby lobby) => Bind(state, lobby.NetService);
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpSavedMultiplayer))]
    private static class LoadRun
    {
        private static void Prefix(RunState state, LoadRunLobby lobby) => Bind(state, lobby.NetService, isReload: true);
    }

    [HarmonyPatch(typeof(StartRunLobby), "BeginRunForAllPlayers")]
    private static class NewRunAnnouncement
    {
        private static void Prefix(StartRunLobby __instance, bool ____isBeginningRun)
        {
            if (!____isBeginningRun && __instance.NetService.Type == NetGameType.Host)
                Announce(__instance.NetService, Configuration.Current);
        }
    }

    [HarmonyPatch(typeof(LoadRunLobby), MethodType.Constructor,
        typeof(INetGameService), typeof(ILoadRunLobbyListener), typeof(SerializableRun))]
    private static class RememberSave
    {
        private static void Postfix(LoadRunLobby __instance)
        {
            var net = __instance.NetService;
            if (net.Type != NetGameType.Host) return;
            loading.Remove(net);
            loading.Add(net, __instance.Run);
        }
    }

    // Send the settings on the same reliable channel immediately before the game's own start signal.
    [HarmonyPatch]
    private static class LoadedRunAnnouncement
    {
        private static MethodBase TargetMethod() =>
            AccessTools.AsyncMoveNext(AccessTools.Method(typeof(LoadRunLobby), "TryBeginRunForAllPlayers"));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            ReplaceSend<LobbyBeginLoadedRunMessage>(instructions, typeof(LoadedRunAnnouncement));

        private static void Send(INetGameService net, LobbyBeginLoadedRunMessage message)
        {
            if (net.Type == NetGameType.Host)
                Announce(net, Configuration.ForMultiplayerSave(loading.GetValue(net, _ =>
                    throw new InvalidOperationException("The multiplayer lobby has no save."))));
            net.SendMessage(message);
        }
    }

    [HarmonyPatch(typeof(RunLobby), "HandleClientRejoinRequestMessage")]
    private static class RejoinAnnouncement
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            ReplaceSend<ClientRejoinResponseMessage>(instructions, typeof(RejoinAnnouncement));

        private static void Send(INetGameService net, ClientRejoinResponseMessage message, ulong peer)
        {
            var state = RunManager.Instance.DebugOnlyGetState()
                ?? throw new InvalidOperationException("There is no run to rejoin.");
            net.SendMessage(new RechartedSettingsMessage(Configuration.ForRun(state)), peer);
            net.SendMessage(message, peer);
        }
    }

    private static IEnumerable<CodeInstruction> ReplaceSend<T>(IEnumerable<CodeInstruction> instructions, Type replacement)
        where T : INetMessage
    {
        var code = instructions.ToList();
        var send = code.Single(instruction => instruction.operand is MethodInfo method && method.IsGenericMethod &&
            typeof(INetGameService).IsAssignableFrom(method.DeclaringType) &&
            method.Name == nameof(INetGameService.SendMessage) &&
            method.GetGenericArguments()[0] == typeof(T));
        send.opcode = OpCodes.Call;
        send.operand = AccessTools.Method(replacement, "Send");
        return code;
    }
}
