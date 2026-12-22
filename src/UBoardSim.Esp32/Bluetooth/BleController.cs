// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Bluetooth Core Specification 5.4, volume 4, part E (Host Controller Interface): sections 7.3 (Controller and
// Baseband), 7.4 (Informational), 7.8 (LE Controller commands), and 7.7 (events). What Espressif's controller answers
// where the specification leaves a choice, or where it differs, was measured on an ESP32-S3 and an
// ESP32-C3, which answer alike (tools/measurements/ble_hci).

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace UBoardSim.Esp32.Bluetooth;

/// <summary>
/// The Bluetooth LE controller of an ESP32-S3 or ESP32-C3 as its host sees it: it takes the Host Controller Interface's
/// commands and data and answers with events. It advertises, scans, and connects on a <see cref="BleAir"/> that other
/// controllers share. This part holds the commands; BleController.Radio.cs holds what goes over the air.
/// </summary>
public sealed partial class BleController : IHciController
{
    // Error codes (volume 1, part F).
    private const byte Success = 0, UnknownCommand = 0x01, UnknownConnection = 0x02, MissingKey = 0x06, ConnectionTimeout = 0x08,
        LimitReached = 0x09, Disallowed = 0x0C, Unsupported = 0x11, InvalidParameters = 0x12, EndedByLocalHost = 0x16,
        IntegrityFailure = 0x3D, UnknownAdvertisingSet = 0x42, NotEstablished = 0x3E, UnacceptableParameters = 0x3B,
        AdvertisingTimeout = 0x3C;

    // Packet types and events.
    private const byte CommandPacket = 1, DataPacket = 2, EventPacket = 4;
    private const byte DisconnectionComplete = 0x05, EncryptionChange = 0x08, ReadRemoteVersionComplete = 0x0C, CommandComplete = 0x0E,
        CommandStatus = 0x0F, CompletedPackets = 0x13, EncryptionKeyRefreshed = 0x30, LeMeta = 0x3E;

    // What Espressif's controller says of itself (measured).
    private const byte CommandsAtOnce = 5, DataBuffers = 12, AcceptListSize = 12, ResolvingListSize = 10, AdvertisingSets = 12;
    private const ushort DataLength = 251, MostMicroseconds = 17040, LongestAdvertisement = 1650;
    private static readonly byte[] Version = [0x09, 0x16, 0x00, 0x09, 0xE5, 0x02, 0x16, 0x00];
    private static readonly byte[] SupportedCommands = Convert.FromHexString(
        "2000800000c000000000e40000002822000000000000040000f7ffff7f00000030f0ffffffffff07000000000000000000000000000000000000000000000000");
    private static readonly byte[] LmpFeatures = [0, 0, 0, 0, 0x60, 0, 0, 0];
    private static readonly byte[] LeFeatures = [0xFF, 0xF9, 0x01, 0x08, 0, 0, 0, 0];
    private static readonly byte[] SupportedStates = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x03, 0, 0];
    private const sbyte LowestPowerDbm = -24, HighestPowerDbm = 21, AdvertisingPowerDbm = 9;

    private readonly BleAir air;
    private readonly BleAddress publicAddress;
    private readonly Random random;
    private readonly Queue<byte[]> toHost = new();
    private double now;

    private ulong eventMask, leEventMask;
    private BleAddress? randomAddress;
    private ushort suggestedOctets, suggestedMicroseconds;
    private byte defaultPhys;
    private readonly HashSet<BleAddress> acceptList = [];
    private readonly HashSet<BleAddress> resolvingList = [];
    private readonly byte[] pathCompensation = new byte[4];

    // The packets of data the host can hold, once it has asked for flow control (Host Buffer Size); each it frees is counted.
    private bool hostFlowControl;
    private int hostBuffers, hostHolds;

    /// <summary>Which advertising and scanning commands the host uses: the first it gives since the reset decides, and
    /// those of the other kind are refused.</summary>
    private enum CommandKind { Any, Legacy, Extended }

    private CommandKind kind;

    public BleController(BleAir air, byte[] address, Random? random = null)
    {
        this.air = air;
        this.random = random ?? new Random();
        publicAddress = BleAddress.From(address, false);
        ClearSettings();
        air.Add(this);
    }

    /// <summary>The device's own address, printed as usual, the most significant byte first.</summary>
    public BleAddress PublicAddress => publicAddress;

    public bool TryReceive(out byte[] packet) => toHost.TryDequeue(out packet!);

    public void Send(ReadOnlySpan<byte> packet)
    {
        if (CommandPacket == packet[0] && 4 <= packet.Length && packet.Length >= 4 + packet[3])
        {
            Command(BinaryPrimitives.ReadUInt16LittleEndian(packet[1..]), packet.Slice(4, packet[3]));
        }
        else if (DataPacket == packet[0] && 5 <= packet.Length)
        {
            ushort header = BinaryPrimitives.ReadUInt16LittleEndian(packet[1..]);
            int length = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(packet[3..]), packet.Length - 5);
            if (links.TryGetValue((ushort)(header & 0xFFF), out var link))
            {
                // The packet boundary flag is 1 for a packet that continues the one before.
                link.Send(link.Of(this), packet.Slice(5, length), 1 != (header >> 12 & 3));
            }
        }
    }

    private void ClearSettings()
    {
        eventMask = 0x0000_1FFF_FFFF_FFFF;
        leEventMask = 0x1F;
        randomAddress = null;
        suggestedOctets = 27;
        suggestedMicroseconds = 328;
        defaultPhys = 1;
        acceptList.Clear();
        resolvingList.Clear();
        hostFlowControl = false;
        hostBuffers = hostHolds = 0;
        kind = CommandKind.Any;
        Array.Clear(pathCompensation);
    }

    private void Event(byte code, params ReadOnlySpan<byte> parameters)
    {
        // A mask bit for each event; those from 0x40 up, LE Meta's aside, have none here.
        int bit = LeMeta == code ? 61 : code - 1;
        if (CommandComplete != code && CommandStatus != code && CompletedPackets != code && 64 > bit && LeMeta != code
            && 0 == (eventMask >> bit & 1))
        {
            return;
        }
        toHost.Enqueue([EventPacket, code, (byte)parameters.Length, .. parameters]);
    }

    private bool WantsLe(byte subevent) => 0 != (leEventMask >> (subevent - 1) & 1) && 0 != (eventMask >> 61 & 1);

    private void LeEvent(byte subevent, params ReadOnlySpan<byte> parameters)
    {
        if (WantsLe(subevent))
        {
            Event(LeMeta, [subevent, .. parameters]);
        }
    }

    private void Complete(ushort command, byte status, params ReadOnlySpan<byte> values) =>
        Event(CommandComplete, [CommandsAtOnce, (byte)command, (byte)(command >> 8), status, .. values]);

    private void Status(ushort command, byte status) => Event(CommandStatus, status, CommandsAtOnce, (byte)command, (byte)(command >> 8));

    private static byte Low(int value) => (byte)value;

    private static byte High(int value) => (byte)(value >> 8);

    private static ushort Word(ReadOnlySpan<byte> parameters, int at) => BinaryPrimitives.ReadUInt16LittleEndian(parameters[at..]);

    /// <summary>The commands with a fixed length of parameters, and that length; for those with a list, the shortest.</summary>
    private static readonly Dictionary<ushort, int> Lengths = new()
    {
        [0x0406] = 3, [0x041D] = 2, [0x0C01] = 8, [0x0C31] = 1, [0x0C33] = 7, [0x0C35] = 1, [0x0C63] = 8, [0x1405] = 2, [0x2001] = 8,
        [0x2005] = 6, [0x2006] = 15, [0x2008] = 1, [0x2009] = 1, [0x200A] = 1, [0x200B] = 7, [0x200C] = 2, [0x200D] = 25, [0x2011] = 7,
        [0x2012] = 7, [0x2013] = 14, [0x2014] = 5, [0x2015] = 2, [0x2016] = 2, [0x2017] = 32, [0x2019] = 28, [0x201A] = 18, [0x201B] = 2,
        [0x2020] = 14, [0x2021] = 3, [0x2022] = 6, [0x2024] = 4, [0x2027] = 39, [0x2028] = 7, [0x202B] = 7, [0x202C] = 7, [0x202D] = 1,
        [0x202E] = 2, [0x2030] = 2, [0x2031] = 3, [0x2032] = 7, [0x2035] = 7, [0x2036] = 25, [0x2037] = 4, [0x2038] = 4, [0x2039] = 2,
        [0x203C] = 1, [0x2041] = 3, [0x2042] = 6, [0x2043] = 10, [0x204D] = 4, [0x204E] = 8,
    };

    private bool Uses(ushort command, CommandKind wanted)
    {
        if (CommandKind.Any == kind)
        {
            kind = wanted;
        }
        if (wanted == kind)
        {
            return true;
        }
        if (command is 0x200D or 0x2043)
        {
            Status(command, Disallowed);
        }
        else if (0x203A == command)
        {
            Complete(command, Disallowed, Low(LongestAdvertisement), High(LongestAdvertisement)); // measured: with its value
        }
        else if (command is 0x203B or 0x204A)
        {
            Complete(command, Disallowed, 0x203B == command ? (byte)0 : AdvertisingSets);
        }
        else
        {
            Complete(command, Disallowed);
        }
        return false;
    }

    private void Command(ushort command, ReadOnlySpan<byte> p)
    {
        if (Lengths.TryGetValue(command, out int length) && length > p.Length)
        {
            Complete(command, InvalidParameters);
            return;
        }
        if (command is >= 0x2006 and <= 0x200D && !Uses(command, CommandKind.Legacy))
        {
            return;
        }
        if (command is (>= 0x2035 and <= 0x203D) or (>= 0x2041 and <= 0x2043) or 0x204A && !Uses(command, CommandKind.Extended))
        {
            return;
        }
        switch (command)
        {
            case 0x0406: Disconnect(command, p); break;
            case 0x041D: ReadRemoteVersion(command, p); break;
            case 0x0C01: eventMask = BinaryPrimitives.ReadUInt64LittleEndian(p); Complete(command, Success); break;
            case 0x0C03: Reset(); Complete(command, Success); break;
            case 0x0C31: hostFlowControl = 0 != (p[0] & 1); hostHolds = 0; Complete(command, Success); break;
            case 0x0C33: hostBuffers = Word(p, 3); Complete(command, Success); break;
            case 0x0C35: HostFreed(p); break; // answered by no event
            case 0x0C63: Complete(command, Success); break;
            case 0x1001: Complete(command, Success, Version); break;
            case 0x1002: Complete(command, Success, SupportedCommands); break;
            case 0x1003: Complete(command, Success, LmpFeatures); break;
            case 0x1009: Complete(command, Success, publicAddress.Bytes); break;
            case 0x1405:
                bool known = links.ContainsKey(Word(p, 0));
                Complete(command, known ? Success : UnknownConnection, p[0], p[1], known ? (byte)air.Rssi : (byte)0);
                break;
            case 0x2001: leEventMask = BinaryPrimitives.ReadUInt64LittleEndian(p); Complete(command, Success); break;
            case 0x2002: Complete(command, Success, Low(DataLength), High(DataLength), DataBuffers); break;
            case 0x2003: Complete(command, Success, LeFeatures); break;
            case 0x2005: SetRandomAddress(command, p); break;
            case 0x2006: SetLegacyAdvertising(command, p); break;
            case 0x2007: Complete(command, Success, (byte)AdvertisingPowerDbm); break;
            case 0x2008 or 0x2009: SetLegacyData(command, p); break;
            case 0x200A: EnableLegacyAdvertising(command, 0 != p[0]); break;
            case 0x200B: SetLegacyScan(command, p); break;
            case 0x200C: Complete(command, EnableScan(0 != p[0], 0 != p[1], 0, 0)); break;
            case 0x200D: ConnectLegacy(command, p); break;
            case 0x200E: CancelConnect(command); break;
            case 0x200F: Complete(command, Success, AcceptListSize); break;
            case 0x2010: acceptList.Clear(); Complete(command, Success); break;
            case 0x2011: Complete(command, Add(acceptList, p, AcceptListSize)); break;
            case 0x2012: acceptList.Remove(BleAddress.From(p[1..], 1 == p[0])); Complete(command, Success); break;
            case 0x2013: UpdateConnection(command, p); break;
            case 0x2014: Complete(command, Success); break; // the channels to avoid: none here carries noise
            case 0x2015:
                Complete(command, links.ContainsKey(Word(p, 0)) ? Success : UnknownConnection, p[0], p[1], 0xFF, 0xFF, 0xFF, 0xFF, 0x1F);
                break;
            case 0x2016: ReadRemoteFeatures(command, p); break;
            case 0x2017: Complete(command, Success, Encrypt(p[..16], p.Slice(16, 16))); break;
            case 0x2018:
                var number = new byte[8];
                random.NextBytes(number);
                Complete(command, Success, number);
                break;
            case 0x2019: BeginEncryption(command, p); break;
            case 0x201A: GiveKey(command, p); break;
            case 0x201B: RefuseKey(command, p); break;
            case 0x201C: Complete(command, Success, SupportedStates); break;
            case 0x2020: AcceptParameters(command, p); break;
            case 0x2021: RefuseParameters(command, p); break;
            case 0x2022: SetDataLength(command, p); break;
            case 0x2023:
                Complete(command, Success, Low(suggestedOctets), High(suggestedOctets), Low(suggestedMicroseconds), High(suggestedMicroseconds));
                break;
            case 0x2024:
                suggestedOctets = Math.Clamp(Word(p, 0), (ushort)27, DataLength);
                suggestedMicroseconds = Word(p, 2);
                Complete(command, Success);
                break;
            case 0x2027: Complete(command, Add(resolvingList, p, ResolvingListSize)); break;
            case 0x2028: resolvingList.Remove(BleAddress.From(p[1..], 1 == p[0])); Complete(command, Success); break;
            case 0x2029: resolvingList.Clear(); Complete(command, Success); break;
            case 0x202A: Complete(command, Success, ResolvingListSize); break;
            case 0x202D or 0x202E or 0x204E: Complete(command, Success); break;
            case 0x202F: Complete(command, Success, 0xFB, 0x00, 0x90, 0x42, 0xFB, 0x00, 0x90, 0x42); break;
            case 0x2030: ReadPhy(command, p); break;
            case 0x2031: defaultPhys = 0 != (p[0] & 1) ? (byte)7 : p[1]; Complete(command, Success); break;
            case 0x2032: SetPhy(command, p); break;
            case 0x2035: SetSetAddress(command, p); break;
            case 0x2036: SetExtendedAdvertising(command, p); break;
            case 0x2037 or 0x2038: SetExtendedData(command, p); break;
            case 0x2039: EnableExtendedAdvertising(command, p); break;
            case 0x203A: Complete(command, Success, Low(LongestAdvertisement), High(LongestAdvertisement)); break;
            case 0x203B: Complete(command, Success, AdvertisingSets); break;
            case 0x203C: Complete(command, RemoveSet(p[0])); break;
            case 0x203D: Complete(command, ClearSets()); break;
            case 0x2041: SetExtendedScan(command, p); break;
            case 0x2042: Complete(command, EnableScan(0 != p[0], 0 != p[1], Word(p, 2), Word(p, 4))); break;
            case 0x2043: ConnectExtended(command, p); break;
            case 0x204A: Complete(command, Success, 12); break;
            case 0x204B: Complete(command, Success, unchecked((byte)LowestPowerDbm), (byte)HighestPowerDbm); break;
            case 0x204C: Complete(command, Success, pathCompensation); break;
            case 0x204D: p[..4].CopyTo(pathCompensation); Complete(command, Success); break;
            default:
                Complete(command, UnknownCommand);
                Refused?.Invoke(command);
                break;
        }
    }

    /// <summary>A command the controller does not have; the argument is its code.</summary>
    public event Action<ushort>? Refused;

    private void Reset()
    {
        PowerOff();
        ClearSettings();
    }

    /// <summary>The random address for advertising, scanning, and connecting; not while one of them goes on.</summary>
    private void SetRandomAddress(ushort command, ReadOnlySpan<byte> p)
    {
        if (sets.TryGetValue(LegacySet, out var set) && set.Enabled && CommandKind.Legacy == kind || Scanning)
        {
            Complete(command, Disallowed);
            return;
        }
        randomAddress = BleAddress.From(p, true);
        Complete(command, Success);
    }

    private static byte Add(HashSet<BleAddress> list, ReadOnlySpan<byte> p, int size)
    {
        var address = BleAddress.From(p[1..], 1 == p[0]);
        if (size <= list.Count && !list.Contains(address))
        {
            return 0x07; // memory capacity exceeded
        }
        list.Add(address);
        return Success;
    }

    /// <summary>AES-128 of one block; the key, the block, and the result have their least significant byte first.</summary>
    internal static byte[] Encrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> block)
    {
        byte[] keyBytes = key.ToArray(), bytes = block.ToArray();
        Array.Reverse(keyBytes);
        Array.Reverse(bytes);
        using var aes = Aes.Create();
        aes.Key = keyBytes;
        var result = aes.EncryptEcb(bytes, PaddingMode.None);
        Array.Reverse(result);
        return result;
    }

    // Host Number Of Completed Packets: how many of each connection's packets the host has freed.
    private void HostFreed(ReadOnlySpan<byte> p)
    {
        for (int i = 0; p[0] > i && 1 + 4 * i + 4 <= p.Length; ++i)
        {
            hostHolds = Math.Max(0, hostHolds - Word(p, 3 + 4 * i));
        }
    }

    /// <summary>Whether the host has room for another packet of data.</summary>
    internal bool TakesData => !hostFlowControl || 0 == hostBuffers || hostBuffers > hostHolds;
}
