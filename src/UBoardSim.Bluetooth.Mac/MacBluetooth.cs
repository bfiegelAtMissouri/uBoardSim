// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Apple's Core Bluetooth documentation (CBPeripheralManager, its delegate, and CBATTRequest). What macOS 27
// refuses and what it broadcasts were found with a Feather listening (GAPS.md, Order of work).

using System.Runtime.InteropServices;
using UBoardSim.Esp32.Bluetooth;
using static UBoardSim.Bluetooth.Mac.ObjectiveC;

namespace UBoardSim.Bluetooth.Mac;

/// <summary>
/// The Mac's own Bluetooth, through Core Bluetooth's peripheral manager. macOS asks the user the first time a program uses
/// Bluetooth; the app's Info.plist gives the reason (NSBluetoothAlwaysUsageDescription), without which macOS ends the
/// program. macOS does not say when a phone connects or leaves, only what it asks: a phone has left when it wants no more
/// notifications, or has asked for nothing in a while.
/// </summary>
public sealed class MacBluetooth : IComputerBluetooth
{
    // CBManagerState.
    private const nint Unsupported = 2, Unauthorized = 3, PoweredOff = 4, PoweredOn = 5;

    // CBATTError: success, and the one for anything unforeseen.
    private const nint AttributeSuccess = 0, UnlikelyError = 0x0E;

    // CBAttributePermissions.
    private const nint Readable = 1, Writeable = 2;

    // The longest name macOS sends beside one 128-bit service.
    private const int LongestName = 8;

    private static readonly TimeSpan QuietPhone = TimeSpan.FromSeconds(30);

    private static readonly object gate = new();
    private static readonly Dictionary<nint, MacBluetooth> byDelegate = [];
    private static nint delegateClass;

    private readonly nint queue, delegateObject, manager;
    private readonly Dictionary<nint, BleCharacteristic> characteristics = [];
    private readonly Dictionary<BleCharacteristic, nint> offeredCharacteristics = [];
    private readonly HashSet<(nint, string)> subscribers = [];
    private readonly Queue<(BleCharacteristic Characteristic, byte[] Value)> unsent = new();
    private readonly Timer quiet;
    private Action? whenOn;
    private IPhoneRequests? board;
    private int adding;
    private bool on, phoneHere, disposed;
    private string name = "";
    private IReadOnlyList<Guid> advertised = [];

    public event Action<string>? Said;

    [DllImport("/usr/lib/libSystem.dylib")]
    private static extern nint dispatch_queue_create([MarshalAs(UnmanagedType.LPUTF8Str)] string label, nint attributes);

    public MacBluetooth()
    {
        NativeLibrary.Load("/System/Library/Frameworks/CoreBluetooth.framework/CoreBluetooth");
        lock (gate)
        {
            unsafe
            {
                delegateClass = 0 != delegateClass ? delegateClass : MakeClass("UBoardSimPeripheralDelegate",
                    ("peripheralManagerDidUpdateState:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&StateChanged, "v@:@"),
                    ("peripheralManager:didAddService:error:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&ServiceAdded, "v@:@@@"),
                    ("peripheralManagerDidStartAdvertising:error:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&AdvertisingStarted, "v@:@@"),
                    ("peripheralManager:central:didSubscribeToCharacteristic:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&Subscribed, "v@:@@@"),
                    ("peripheralManager:central:didUnsubscribeFromCharacteristic:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&Unsubscribed, "v@:@@@"),
                    ("peripheralManager:didReceiveReadRequest:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&ReadAsked, "v@:@@"),
                    ("peripheralManager:didReceiveWriteRequests:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&WritesAsked, "v@:@@"),
                    ("peripheralManagerIsReadyToUpdateSubscribers:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ReadyToNotify, "v@:@"));
            }
            delegateObject = Send(Send(delegateClass, "alloc"), "init");
            byDelegate[delegateObject] = this;
        }
        quiet = new Timer(_ => PhoneLeft());
        queue = dispatch_queue_create("uBoardSim.Bluetooth", 0);
        manager = Send(Send(Class("CBPeripheralManager"), "alloc"), "initWithDelegate:queue:", delegateObject, queue);
    }

    private static MacBluetooth? Of(nint self)
    {
        lock (gate)
        {
            return byDelegate.GetValueOrDefault(self);
        }
    }

    private void Say(string text) => Said?.Invoke(text);

    private static nint Uuid(Guid uuid)
    {
        byte[] bytes = uuid.ToByteArray(true);
        // The short form for the standard ones, which takes 14 bytes less of the advertisement.
        bool isShort = BleUuid.From((uint)(bytes[2] << 8 | bytes[3])) == uuid;
        return Send(Class("CBUUID"), "UUIDWithData:", Data(isShort ? bytes[2..4] : bytes));
    }

    private void Later(Action action)
    {
        nint pool = objc_autoreleasePoolPush();
        try
        {
            lock (gate)
            {
                if (!on)
                {
                    whenOn = action;
                    return;
                }
                if (!disposed)
                {
                    action();
                }
            }
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    public void Offer(string name, IReadOnlyList<BleService> services, IReadOnlyList<Guid> advertised, IPhoneRequests board) => Later(() =>
    {
        Clear();
        this.name = name;
        this.advertised = advertised;
        this.board = board;
        adding = services.Count;
        foreach (var service in services)
        {
            nint made = Send(Send(Class("CBMutableService"), "alloc"), "initWithType:primary:", Uuid(service.Uuid), 1);
            var list = new List<nint>();
            foreach (var characteristic in service.Characteristics)
            {
                // macOS keeps the descriptors for notifications itself, and offers no broadcast, signed writes, or extended
                // properties.
                var properties = characteristic.Properties & (BleProperties.Read | BleProperties.WriteWithoutResponse | BleProperties.Write
                    | BleProperties.Notify | BleProperties.Indicate);
                nint permissions = (0 != (properties & BleProperties.Read) ? Readable : 0)
                    | (0 != (properties & (BleProperties.Write | BleProperties.WriteWithoutResponse)) ? Writeable : 0);
                nint item = Send(Send(Class("CBMutableCharacteristic"), "alloc"), "initWithType:properties:value:permissions:",
                    Uuid(characteristic.Uuid), (nint)properties, 0, permissions);
                characteristics[item] = characteristic; // kept until Clear releases it
                offeredCharacteristics[characteristic] = item;
                list.Add(item);
            }
            Send(made, "setCharacteristics:", List(list));
            Send(manager, "addService:", made);
            Send(made, "release");
        }
    });

    public void Withdraw() => Later(Clear);

    private void Clear()
    {
        Send(manager, "stopAdvertising");
        Send(manager, "removeAllServices");
        foreach (nint item in characteristics.Keys)
        {
            Send(item, "release");
        }
        characteristics.Clear();
        offeredCharacteristics.Clear();
        subscribers.Clear();
        unsent.Clear();
        board = null;
        phoneHere = false;
    }

    public void Notify(BleCharacteristic characteristic, byte[] value) => Later(() =>
    {
        unsent.Enqueue((characteristic, value));
        SendWaiting();
    });

    // updateValue answers NO when its queue is full, and peripheralManagerIsReadyToUpdateSubscribers follows.
    private void SendWaiting()
    {
        while (unsent.TryPeek(out var next))
        {
            if (offeredCharacteristics.TryGetValue(next.Characteristic, out nint item)
                && 0 == (Send(manager, "updateValue:forCharacteristic:onSubscribedCentrals:", Data(next.Value), item, 0) & 0xFF))
            {
                return;
            }
            unsent.Dequeue();
        }
    }

    // A phone asked for something: it is here.
    private void Here()
    {
        if (!phoneHere)
        {
            phoneHere = true;
            Say("A phone or another device is using the board's Bluetooth services.");
        }
        quiet.Change(0 == subscribers.Count ? QuietPhone : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void PhoneLeft()
    {
        lock (gate)
        {
            if (!phoneHere || 0 < subscribers.Count || disposed)
            {
                return;
            }
            phoneHere = false;
            board?.Left();
        }
        Say("The phone or other device has left.");
    }

    // The delegate's methods, which macOS calls on this object's queue.

    [UnmanagedCallersOnly]
    private static void StateChanged(nint self, nint selector, nint sender)
    {
        if (Of(self) is not { } mac)
        {
            return;
        }
        nint state = Send(sender, "state");
        Action? waiting = null;
        lock (gate)
        {
            mac.on = PoweredOn == state;
            if (mac.on)
            {
                (waiting, mac.whenOn) = (mac.whenOn, null);
            }
        }
        if (null != waiting)
        {
            mac.Later(waiting);
        }
        switch (state)
        {
            case Unsupported: mac.Say("This Mac has no Bluetooth LE, so phones cannot reach the board."); break;
            case Unauthorized:
                mac.Say("macOS does not let uBoardSim use Bluetooth, so phones cannot reach the board. Allow it in System Settings > Privacy & Security > Bluetooth.");
                break;
            case PoweredOff: mac.Say("Bluetooth is off on this Mac, so phones cannot reach the board."); break;
        }
    }

    [UnmanagedCallersOnly]
    private static void ServiceAdded(nint self, nint selector, nint sender, nint service, nint error)
    {
        if (Of(self) is not { } mac)
        {
            return;
        }
        if (Error(error) is { } why)
        {
            mac.Say($"macOS does not let a program offer the service {Text(Send(Send(service, "UUID"), "UUIDString"))}, so phones will not find it: {why}");
        }
        lock (gate)
        {
            if (0 < --mac.adding)
            {
                return;
            }
            // Core Bluetooth's keys for the advertisement (CBAdvertisementDataLocalNameKey and ...ServiceUUIDsKey) are these texts.
            nint advertisement = Send(Class("NSMutableDictionary"), "dictionary");
            Send(advertisement, "setObject:forKey:", String(mac.name), String("kCBAdvDataLocalName"));
            Send(advertisement, "setObject:forKey:", List(mac.advertised.Select(Uuid)), String("kCBAdvDataServiceUUIDs"));
            Send(sender, "startAdvertising:", advertisement);
        }
    }

    [UnmanagedCallersOnly]
    private static void AdvertisingStarted(nint self, nint selector, nint sender, nint error)
    {
        if (Of(self) is not { } mac)
        {
            return;
        }
        if (Error(error) is { } why)
        {
            mac.Say($"The Mac's Bluetooth could not offer the board: {why}");
            return;
        }
        mac.Say($"Phones nearby can find \"{mac.name}\" through this Mac's Bluetooth" + (0 == mac.advertised.Count ? "" :
            $", by the service {string.Join(", ", mac.advertised)}") + "." +
            (LongestName < System.Text.Encoding.UTF8.GetByteCount(mac.name) ? $" macOS may leave out a name of more than {LongestName} letters, so an app should look for the service." : ""));
    }

    [UnmanagedCallersOnly]
    private static void Subscribed(nint self, nint selector, nint sender, nint central, nint characteristic) => Of(self)?.ChangeSubscription(central, characteristic, true);

    [UnmanagedCallersOnly]
    private static void Unsubscribed(nint self, nint selector, nint sender, nint central, nint characteristic) => Of(self)?.ChangeSubscription(central, characteristic, false);

    private void ChangeSubscription(nint central, nint characteristic, bool wants)
    {
        bool none;
        lock (gate)
        {
            if (!characteristics.TryGetValue(characteristic, out var own))
            {
                return;
            }
            var entry = (characteristic, Text(Send(Send(central, "identifier"), "UUIDString")));
            int Count() => subscribers.Count(subscriber => characteristic == subscriber.Item1);
            int before = Count();
            _ = wants ? subscribers.Add(entry) : subscribers.Remove(entry);
            if (0 == before != (0 == Count()))
            {
                board?.Subscribe(own, wants);
            }
            none = !wants && 0 == subscribers.Count;
        }
        Here();
        if (none)
        {
            quiet.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan); // it may only have changed its mind
        }
    }

    [UnmanagedCallersOnly]
    private static void ReadAsked(nint self, nint selector, nint sender, nint request) => Of(self)?.Read(sender, request);

    private async void Read(nint sender, nint request)
    {
        BleCharacteristic? characteristic;
        IPhoneRequests? asked;
        lock (gate)
        {
            characteristics.TryGetValue(Send(request, "characteristic"), out characteristic);
            asked = board;
        }
        Here();
        // Both are kept until the answer: the run may end before it.
        Send(sender, "retain");
        Send(request, "retain");
        nint result = UnlikelyError;
        byte[] value = [];
        int offset = (int)Send(request, "offset");
        if (null != characteristic && null != asked)
        {
            try
            {
                value = await asked.Read(characteristic).ConfigureAwait(false);
                result = value.Length < offset ? 0x07 : AttributeSuccess; // CBATTErrorInvalidOffset
            }
            catch (AttributeException refused)
            {
                result = refused.Code;
            }
            catch (Exception problem)
            {
                Say($"A phone's request did not reach the board: {problem.Message}");
            }
        }
        Answer(sender, request, result, AttributeSuccess == result ? value[offset..] : null);
        Send(request, "release");
        Send(sender, "release");
    }

    private static void Answer(nint sender, nint request, nint result, byte[]? value)
    {
        nint pool = objc_autoreleasePoolPush();
        if (null != value)
        {
            Send(request, "setValue:", Data(value));
        }
        Send(sender, "respondToRequest:withResult:", request, result);
        objc_autoreleasePoolPop(pool);
    }

    [UnmanagedCallersOnly]
    private static void WritesAsked(nint self, nint selector, nint sender, nint requests) => Of(self)?.Write(sender, requests);

    // The writes of one packet or of one long write are answered together, through the first.
    private async void Write(nint sender, nint requests)
    {
        var writes = new List<(BleCharacteristic Characteristic, int Offset, byte[] Value)>();
        IPhoneRequests? asked;
        nint first = 0;
        lock (gate)
        {
            asked = board;
            foreach (nint request in Items(requests))
            {
                first = 0 == first ? request : first;
                if (characteristics.TryGetValue(Send(request, "characteristic"), out var characteristic))
                {
                    writes.Add((characteristic, (int)Send(request, "offset"), Bytes(Send(request, "value"))));
                }
            }
        }
        Here();
        if (0 == first)
        {
            return;
        }
        Send(sender, "retain");
        Send(first, "retain");
        nint result = null == asked || 0 == writes.Count ? UnlikelyError : AttributeSuccess;
        try
        {
            // The parts of a long write come in order, each with its offset.
            for (int i = 0; AttributeSuccess == result && writes.Count > i;)
            {
                var (characteristic, _, value) = writes[i];
                var whole = new List<byte>(value);
                for (++i; writes.Count > i && characteristic == writes[i].Characteristic && whole.Count == writes[i].Offset; ++i)
                {
                    whole.AddRange(writes[i].Value);
                }
                await asked!.Write(characteristic, [.. whole], 0 != (characteristic.Properties & BleProperties.Write)).ConfigureAwait(false);
            }
        }
        catch (AttributeException refused)
        {
            result = refused.Code;
        }
        catch (Exception problem)
        {
            result = UnlikelyError;
            Say($"A phone's request did not reach the board: {problem.Message}");
        }
        Answer(sender, first, result, null);
        Send(first, "release");
        Send(sender, "release");
    }

    [UnmanagedCallersOnly]
    private static void ReadyToNotify(nint self, nint selector, nint sender)
    {
        lock (gate)
        {
            Of(self)?.SendWaiting();
        }
    }

    public void Dispose()
    {
        nint pool = objc_autoreleasePoolPush();
        lock (gate)
        {
            if (!disposed)
            {
                disposed = true;
                whenOn = null;
                if (on)
                {
                    Clear();
                }
                Send(manager, "setDelegate:", 0);
                byDelegate.Remove(delegateObject);
                Send(manager, "release");
                Send(delegateObject, "release");
            }
        }
        objc_autoreleasePoolPop(pool);
        quiet.Dispose();
    }
}
