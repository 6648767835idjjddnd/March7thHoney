using System.Buffers.Binary;
using System.Net;
using Google.Protobuf;
using March7thHoney.Data;
using March7thHoney.Data.Config;
using March7thHoney.Data.Excel;
using March7thHoney.Database;
using March7thHoney.Database.Player;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Server;
using March7thHoney.GameServer.Server.Packet.Send.StoryLine;
using March7thHoney.Kcp;
using March7thHoney.Kcp.KcpSharp;
using March7thHoney.Proto;
using March7thHoney.Util;
using MemoryPack;

// Standalone regression for Story Line trial avatar state: the response and info notify share one
// trial list, and trial join/leave publishes the Story Line change notify.
//
// No Resource.bin and no real network. The Story Line trial tables are seeded directly into GameData,
// and outbound packets are captured from a KCP conversation backed by an in-memory transport. Both
// the packet builders and the production LineupManager send sites are exercised. Client rendering of
// these packets is not verified here.

var repository = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var scratch = Path.Combine(Path.GetTempPath(), "m7h-trial-avatar-regression-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
Environment.CurrentDirectory = scratch;

var config = ConfigManager.Config;
config.Path.ConfigPath = scratch;
config.Path.LanguagePath = Path.Combine(repository, "Config/Languages");
config.Path.ResourcePath = Path.Combine(scratch, "no-raw-resource-json");
config.Path.DatabasePath = scratch;
config.Path.LogPath = Path.Combine(scratch, "Logs");
config.Database.DatabaseType = "sqlite";
config.Database.DatabaseName = "regression.db";
config.HttpServer.UseSSL = false;
config.GameServer.UsePacketEncryption = false;
config.ServerOption.EnableMission = false;
config.ServerOption.WelcomeMail.Enabled = false;
config.MuipServer.AdminKey = "local-trial-avatar-regression-only";
new DatabaseHelper().Initialize(startSaveThread: false);
ServerUtils.InitializeHandlers();

// PlayerInstance.WireManagers validates activity catalogs. Seed the same minimum fixture used by the
// other standalone regressions; none of it participates in the checks below.
static void SeedActivityCatalogs()
{
    var b = GameData.B51RacingData;
    b.Cycles[1] = new B51RacingCycleExcel { ID = 1 };
    b.Cars[1] = new B51RacingCarExcel { ID = 1, Type = "Player", PartIDList = [1, 2, 3] };
    b.ChallengeCars[1] = new B51RacingChallengeCarExcel { ID = 1, PartIDList = [1, 2, 3] };
    b.Parts[1] = new B51RacingPartExcel { ID = 1, Type = B51RacingPartType.Head };
    b.Parts[2] = new B51RacingPartExcel { ID = 2, Type = B51RacingPartType.Engine };
    b.Parts[3] = new B51RacingPartExcel { ID = 3, Type = B51RacingPartType.RearWing };
    b.Drivers[1] = new B51RacingDriverExcel { ID = 1 };
    b.Paints[1] = new B51RacingLiveryExcel { ID = 1 };
    b.Matches[1] = new B51RacingMatchExcel { ID = 1, TrackIDList = [1] };
    b.Tracks[1] = new B51RacingTrackExcel { ID = 1, LittleGameConfig = "{}", TotalLap = 1 };
    b.RaidID = 1;
    b.UnlockSubMissionID = 1;
    b.MaxCarNumber = 1;
    b.ChallengeMatchIDs.Add(1);
    b.ChallengeDriverIDs.Add(1);
}
SeedActivityCatalogs();

var failures = new List<string>();
var checks = 0;
void Check(string name, bool pass)
{
    checks++;
    Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {name}");
    if (!pass) failures.Add(name);
}

const int LineId = 990_042;
const int TrialId = 9_999_042;
const int SecondTrialId = 9_999_043;

GameData.StroyLineTrialAvatarDataData[LineId] = new StroyLineTrialAvatarDataExcel
{
    StoryLineID = LineId,
    TrialAvatarList = [TrialId],
    InitTrialAvatarList = [TrialId]
};
foreach (var id in new[] { TrialId, SecondTrialId })
    GameData.SpecialAvatarData[id * 10] = new SpecialAvatarExcel
    {
        SpecialAvatarID = id,
        WorldLevel = 0,
        AvatarID = 1001,
        Level = 1
    };

async Task<PlayerInstance> NewPlayer(int uid)
{
    var player = new PlayerInstance(new PlayerData { Uid = uid, Name = $"TA{uid}" }) { Uid = uid };
    await player.InitializeAsync();
    player.Data.WorldLevel = 0;
    player.StoryLineManager!.StoryLineData.CurStoryLineId = LineId;
    return player;
}

// A KCP conversation needs peer ACKs to keep flushing new segments. Give every observed send its own
// fresh conversation so the capture never depends on retransmit/window state from earlier checks.
(CaptureTransport Transport, CaptureConnection Connection) AttachCapture(PlayerInstance player)
{
    var transport = new CaptureTransport();
    var conversation = new KcpConversation(new IPEndPoint(IPAddress.Loopback, 1), transport,
        new KcpConversationOptions());
    var connection = new CaptureConnection(conversation);
    player.Connection = connection;
    return (transport, connection);
}

static List<(ushort CmdId, byte[] Payload)> ParseFrames(IEnumerable<byte[]> frames)
{
    var packets = new List<(ushort, byte[])>();
    foreach (var frame in frames)
    {
        // BasePacket.BuildPacket writes a big-endian 9d74c714 / cmdId / reserved / length header.
        for (var i = 0; i <= frame.Length - 12; i++)
        {
            if (frame[i] != 0x9d || frame[i + 1] != 0x74 || frame[i + 2] != 0xc7 || frame[i + 3] != 0x14)
                continue;
            var cmdId = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(i + 4, 2));
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(i + 8, 4));
            if (length <= 0 || i + 12 + length > frame.Length) continue;
            packets.Add((cmdId, frame.AsSpan(i + 12, length).ToArray()));
        }
    }
    return packets;
}

// The KCP update timer flushes queued sends every 100 ms; wait slightly longer before draining.
// With no peer ACKs the conversation retransmits frames, so dedupe inside this one drain only.
// Each observed send uses a fresh conversation, so nothing leaks between checks.
async Task<List<(ushort CmdId, byte[] Payload)>> Drain(CaptureTransport transport)
{
    await Task.Delay(300);
    var seenPackets = new HashSet<string>();
    var frames = transport.Packets.ToArray();
    transport.Packets.Clear();
    return ParseFrames(frames).Where(packet =>
        seenPackets.Add($"{packet.CmdId}:{Convert.ToHexString(packet.Payload)}")).ToList();
}

// 1. The Story Line response carries the same trial list as the Story Line info notify.
{
    var player = await NewPlayer(910_001);
    var rsp = new PacketGetStoryLineInfoScRsp(player);
    var proto = GetStoryLineInfoScRsp.Parser.ParseFrom(rsp.Data);
    Check("Story Line response includes the Story Line trial avatar list",
        rsp.CmdId == CmdIds.GetStoryLineInfoScRsp && proto.TrialAvatarIdList.Count == 1 &&
        proto.TrialAvatarIdList[0] == TrialId);

    var notify = new PacketStoryLineInfoScNotify(player);
    var notifyProto = StoryLineInfoScNotify.Parser.ParseFrom(notify.Data);
    Check("Story Line info notify keeps the same trial avatar list",
        notify.CmdId == CmdIds.StoryLineInfoScNotify && notifyProto.TrialAvatarIdList.Count == 1 &&
        notifyProto.TrialAvatarIdList[0] == TrialId);
}

// 2. Missing config row / empty list / repeated reads stay empty and never throw. The response and notify
//    share one source, so both must agree on the edge cases as well as on the happy path.
{
    var player = await NewPlayer(910_002);
    player.StoryLineManager!.StoryLineData.CurStoryLineId = 0;
    var missing = GetStoryLineInfoScRsp.Parser.ParseFrom(new PacketGetStoryLineInfoScRsp(player).Data);
    var missingNotify = StoryLineInfoScNotify.Parser.ParseFrom(new PacketStoryLineInfoScNotify(player).Data);
    Check("Story Line response has no trial list without a configured Story Line",
        missing.TrialAvatarIdList.Count == 0);
    Check("Story Line info notify has no trial list without a configured Story Line",
        missingNotify.TrialAvatarIdList.Count == 0);

    player.StoryLineManager.StoryLineData.CurStoryLineId = LineId;
    GameData.StroyLineTrialAvatarDataData[LineId].InitTrialAvatarList = [];
    var empty = GetStoryLineInfoScRsp.Parser.ParseFrom(new PacketGetStoryLineInfoScRsp(player).Data);
    var emptyNotify = StoryLineInfoScNotify.Parser.ParseFrom(new PacketStoryLineInfoScNotify(player).Data);
    Check("Story Line response handles an empty configured trial list", empty.TrialAvatarIdList.Count == 0);
    Check("Story Line info notify handles an empty configured trial list", emptyNotify.TrialAvatarIdList.Count == 0);

    var again = GetStoryLineInfoScRsp.Parser.ParseFrom(new PacketGetStoryLineInfoScRsp(player).Data);
    Check("repeated response builds do not mutate the configured list", again.TrialAvatarIdList.Count == 0 &&
        GameData.StroyLineTrialAvatarDataData[LineId].InitTrialAvatarList.Count == 0);
    GameData.StroyLineTrialAvatarDataData[LineId].InitTrialAvatarList = [TrialId];
}

// 3. The notify wrapper uses the current Story Line opcode and the fields mapped from the shared tokens.
{
    var packet = new PacketStoryLineTrialAvatarChangeScNotify([TrialId, 0], [SecondTrialId], true);
    var proto = StoryLineTrialAvatarChangeScNotify.Parser.ParseFrom(packet.Data);
    Check("story trial change notify has the declared opcode and mapped fields",
        packet.CmdId == CmdIds.StoryLineTrialAvatarChangeScNotify &&
        proto.EDBMIFNEHHH.Count == 1 && proto.EDBMIFNEHHH[0] == TrialId &&
        proto.ILIDIIGALKD.Count == 1 && proto.ILIDIIGALKD[0] == SecondTrialId && proto.OLPNMKAPDLP);

    var empty = StoryLineTrialAvatarChangeScNotify.Parser.ParseFrom(
        new PacketStoryLineTrialAvatarChangeScNotify([], [], false).Data);
    Check("story trial change notify handles empty lists and a left flag",
        empty.EDBMIFNEHHH.Count == 0 && empty.ILIDIIGALKD.Count == 0 && !empty.OLPNMKAPDLP);
}

// 3b. Serialization contract. The mapping of the three obfuscated tokens to added/removed/joined is
//     inferred from the same tokens in VirtualLineupTrialAvatarChangeScNotify, not from a capture of
//     this notify. The wire contract itself is exact: only the three current proto tags are written,
//     nothing is invented, and the bytes round-trip.
{
    var packet = new PacketStoryLineTrialAvatarChangeScNotify([TrialId, SecondTrialId, 0], [SecondTrialId], true);
    var proto = StoryLineTrialAvatarChangeScNotify.Parser.ParseFrom(packet.Data);
    Check("story trial change notify writes only the declared proto tags",
        StoryLineTrialAvatarChangeScNotify.EDBMIFNEHHHFieldNumber == 12 &&
        StoryLineTrialAvatarChangeScNotify.OLPNMKAPDLPFieldNumber == 4 &&
        StoryLineTrialAvatarChangeScNotify.ILIDIIGALKDFieldNumber == 3);
    Check("story trial change notify payload round-trips without byte drift",
        proto.ToByteArray().SequenceEqual(packet.Data));
    var declaredOnly = new StoryLineTrialAvatarChangeScNotify { OLPNMKAPDLP = proto.OLPNMKAPDLP };
    declaredOnly.EDBMIFNEHHH.AddRange(proto.EDBMIFNEHHH);
    declaredOnly.ILIDIIGALKD.AddRange(proto.ILIDIIGALKD);
    Check("story trial change notify payload has no fields beyond the three mapped ones",
        declaredOnly.ToByteArray().SequenceEqual(packet.Data));
    Check("story trial change notify preserves added order and filters zero ids",
        proto.EDBMIFNEHHH.Count == 2 && proto.EDBMIFNEHHH[0] == TrialId &&
        proto.EDBMIFNEHHH[1] == SecondTrialId);
}

// 3c. The config row that feeds both the response and notify is a MemoryPack resource model; its trial lists
//     must survive a snapshot round-trip unchanged.
{
    var excel = GameData.StroyLineTrialAvatarDataData[LineId];
    var restored = MemoryPackSerializer.Deserialize<StroyLineTrialAvatarDataExcel>(
        MemoryPackSerializer.Serialize(excel))!;
    Check("StroyLineTrialAvatarData MemoryPack round-trip keeps both trial lists",
        restored.TrialAvatarList.SequenceEqual(excel.TrialAvatarList) &&
        restored.InitTrialAvatarList.SequenceEqual(excel.InitTrialAvatarList));
}

// 4. Production send sites: a trial joining and leaving the current lineup emits 6207 exactly once.
{
    var player = await NewPlayer(910_003);

    var join = AttachCapture(player);
    await player.LineupManager!.AddTrialAvatarToCurTeam(TrialId);
    var addedNotify = (await Drain(join.Transport))
        .Where(p => p.CmdId == CmdIds.StoryLineTrialAvatarChangeScNotify)
        .Select(p => StoryLineTrialAvatarChangeScNotify.Parser.ParseFrom(p.Payload)).ToList();
    Check("trial join sends exactly one 6207 with the added id and joined=true",
        addedNotify.Count == 1 && addedNotify[0].EDBMIFNEHHH.Count == 1 &&
        addedNotify[0].EDBMIFNEHHH[0] == TrialId && addedNotify[0].ILIDIIGALKD.Count == 0 &&
        addedNotify[0].OLPNMKAPDLP);
    join.Connection.DisposeConversation();

    var duplicate = AttachCapture(player);
    await player.LineupManager.AddTrialAvatarToCurTeam(TrialId);
    Check("repeated trial join sends no second 6207", (await Drain(duplicate.Transport))
        .Count(p => p.CmdId == CmdIds.StoryLineTrialAvatarChangeScNotify) == 0);
    duplicate.Connection.DisposeConversation();

    var leave = AttachCapture(player);
    await player.LineupManager.RemoveTrialAvatarFromCurTeam(TrialId);
    var removedNotify = (await Drain(leave.Transport))
        .Where(p => p.CmdId == CmdIds.StoryLineTrialAvatarChangeScNotify)
        .Select(p => StoryLineTrialAvatarChangeScNotify.Parser.ParseFrom(p.Payload)).ToList();
    Check("trial leave sends exactly one 6207 with the removed id and joined=false",
        removedNotify.Count == 1 && removedNotify[0].EDBMIFNEHHH.Count == 0 &&
        removedNotify[0].ILIDIIGALKD.Count == 1 && removedNotify[0].ILIDIIGALKD[0] == TrialId &&
        !removedNotify[0].OLPNMKAPDLP);
    leave.Connection.DisposeConversation();

    var duplicateLeave = AttachCapture(player);
    await player.LineupManager.RemoveTrialAvatarFromCurTeam(TrialId);
    Check("repeated trial leave sends no second 6207", (await Drain(duplicateLeave.Transport))
        .Count(p => p.CmdId == CmdIds.StoryLineTrialAvatarChangeScNotify) == 0);
    duplicateLeave.Connection.DisposeConversation();

    var suppressed = AttachCapture(player);
    await player.LineupManager.AddTrialAvatarToCurTeam(SecondTrialId, sendPacket: false);
    Check("sendPacket=false suppresses 6207", (await Drain(suppressed.Transport))
        .Count(p => p.CmdId == CmdIds.StoryLineTrialAvatarChangeScNotify) == 0);
    suppressed.Connection.DisposeConversation();

    var suppressedRemove = AttachCapture(player);
    await player.LineupManager.RemoveTrialAvatarFromCurTeam(SecondTrialId, sendPacket: false);
    Check("sendPacket=false suppresses 6207 on trial leave", (await Drain(suppressedRemove.Transport))
        .Count(p => p.CmdId == CmdIds.StoryLineTrialAvatarChangeScNotify) == 0);
    suppressedRemove.Connection.DisposeConversation();
}

// 5. 6207 is the delta of the current line's trial list, so nothing is published while no Story
//    Line is current. Ordinary trial missions keep using the virtual-lineup notify alone.
{
    var player = await NewPlayer(910_004);
    player.StoryLineManager!.StoryLineData.CurStoryLineId = 0;
    var capture = AttachCapture(player);
    await player.LineupManager!.AddTrialAvatarToCurTeam(TrialId);
    Check("6207 is not emitted on trial join outside a Story Line",
        (await Drain(capture.Transport)).Count(p => p.CmdId == CmdIds.StoryLineTrialAvatarChangeScNotify) == 0);
    capture.Connection.DisposeConversation();

    var leaveCapture = AttachCapture(player);
    await player.LineupManager.RemoveTrialAvatarFromCurTeam(TrialId);
    Check("6207 is not emitted on trial leave outside a Story Line",
        (await Drain(leaveCapture.Transport))
        .Count(p => p.CmdId == CmdIds.StoryLineTrialAvatarChangeScNotify) == 0);
    leaveCapture.Connection.DisposeConversation();
}

// Literal opcode/field assertions: the constants and the packets must both come from the current
// 4.8 protocol, not from the 4.7 numbers used by the development source tree.
Check("Story Line opcodes match the 4.8 dump",
    CmdIds.StoryLineTrialAvatarChangeScNotify == 6207 &&
    CmdIds.GetStoryLineInfoScRsp == 6254 &&
    CmdIds.GetStoryLineInfoCsReq == 6283 &&
    CmdIds.StoryLineInfoScNotify == 6296);
Check("trial list field numbers match the 4.8 dump",
    GetStoryLineInfoScRsp.TrialAvatarIdListFieldNumber == 2 &&
    StoryLineInfoScNotify.TrialAvatarIdListFieldNumber == 10);

{
    var p = await NewPlayer(910_007);
    var c = AttachCapture(p);
    await c.Connection.SendPacket(new PacketGetStoryLineInfoScRsp(p));
    Check("Story Line response carries 6254 on the wire",
        (await Drain(c.Transport)).Count(frame => frame.CmdId == 6254) == 1);
    c.Connection.DisposeConversation();
}
{
    var p = await NewPlayer(910_008);
    var c = AttachCapture(p);
    await c.Connection.SendPacket(new PacketStoryLineInfoScNotify(p));
    Check("Story Line info notify carries 6296 on the wire",
        (await Drain(c.Transport)).Count(frame => frame.CmdId == 6296) == 1);
    c.Connection.DisposeConversation();
}

Console.WriteLine($"Trial avatar regression checks: {checks}, failures: {failures.Count}");
foreach (var failure in failures) Console.WriteLine("FAILED: " + failure);
Environment.ExitCode = failures.Count == 0 ? 0 : 1;

sealed class CaptureTransport : IKcpTransport
{
    public List<byte[]> Packets { get; } = [];

    public ValueTask SendPacketAsync(Memory<byte> packet, IPEndPoint remoteEndpoint,
        CancellationToken cancellationToken)
    {
        Packets.Add(packet.ToArray());
        return ValueTask.CompletedTask;
    }
}

sealed class CaptureConnection : Connection
{
    private readonly KcpConversation _conversation;

    public CaptureConnection(KcpConversation conversation)
        : base(conversation, new IPEndPoint(IPAddress.Loopback, 1))
    {
        _conversation = conversation;
    }

    public override void Start()
    {
    }

    public void DisposeConversation() => _conversation.Dispose();
}
