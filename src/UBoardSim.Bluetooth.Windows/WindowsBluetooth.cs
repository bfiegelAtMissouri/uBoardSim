// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Microsoft's documentation, "Bluetooth GATT Server" (the services Windows keeps for itself, the descriptors it makes)
// and the classes of Windows.Devices.Bluetooth.GenericAttributeProfile.

using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using UBoardSim.Esp32.Bluetooth;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace UBoardSim.Bluetooth.Windows;

/// <summary>
/// A Windows computer's own Bluetooth, through its GATT server. Windows advertises the computer's name, and lets no program
/// choose another, so a phone's app has to look for the board's service.
/// </summary>
public sealed class WindowsBluetooth : IComputerBluetooth
{
    private const byte UnlikelyError = 0x0E, InvalidOffset = 0x07;

    private static readonly TimeSpan TimeToStart = TimeSpan.FromSeconds(5);

    private readonly object gate = new();
    private readonly List<GattServiceProvider> providers = [];
    private readonly Dictionary<BleCharacteristic, GattLocalCharacteristic> offered = [];
    private readonly HashSet<BleCharacteristic> subscribed = [];
    private readonly Dictionary<string, GattSession> phones = [];

    // What Windows is asked goes one thing after another: its calls are asynchronous, and notifications have an order.
    private readonly Channel<Func<Task>> work = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions { SingleReader = true });
    private IPhoneRequests? board;

    public event Action<string>? Said;

    public WindowsBluetooth() => _ = Task.Run(async () =>
    {
        await foreach (var step in work.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await step().ConfigureAwait(false);
            }
            catch (Exception problem)
            {
                Say($"Windows's Bluetooth reported a problem: {problem.Message.Trim()}");
            }
        }
    });

    private void Say(string text) => Said?.Invoke(text);

    public void Offer(string name, IReadOnlyList<BleService> services, IReadOnlyList<Guid> advertised, IPhoneRequests board) => work.Writer.TryWrite(async () =>
    {
        Clear();
        if (await BluetoothAdapter.GetDefaultAsync() is not { } adapter)
        {
            Say("This computer has no Bluetooth, or it is off, so phones cannot reach the board.");
            return;
        }
        if (!adapter.IsPeripheralRoleSupported)
        {
            Say("This computer's Bluetooth cannot offer services to phones, so they cannot reach the board. (Its radio or its driver lacks the peripheral role.)");
            return;
        }
        this.board = board;
        var found = new List<Guid>();
        foreach (var service in services)
        {
            var result = await GattServiceProvider.CreateAsync(service.Uuid);
            if (BluetoothError.Success != result.Error)
            {
                Say($"Windows does not let a program offer the service {service.Uuid}, so phones will not find it ({result.Error}).");
                continue;
            }
            var provider = result.ServiceProvider;
            foreach (var characteristic in service.Characteristics)
            {
                await Add(provider, characteristic).ConfigureAwait(false);
            }
            lock (gate)
            {
                providers.Add(provider);
            }
            // Windows can report Aborted without an error just before it starts, when it advertises several services.
            provider.AdvertisementStatusChanged += async (_, change) =>
            {
                if (GattServiceProviderAdvertisementStatus.Aborted != change.Status)
                {
                    return;
                }
                if (BluetoothError.Success == change.Error)
                {
                    await Task.Delay(TimeToStart).ConfigureAwait(false);
                }
                bool isOffered;
                lock (gate)
                {
                    isOffered = providers.Contains(provider);
                }
                if (isOffered && GattServiceProviderAdvertisementStatus.Aborted == provider.AdvertisementStatus)
                {
                    Say($"Windows does not advertise the service {service.Uuid}, so phones may not find the board ({change.Error}).");
                }
            };
            // Only what the board itself advertises; Windows has room for little more than one 128-bit service.
            bool isAdvertised = 0 == advertised.Count || advertised.Contains(service.Uuid);
            provider.StartAdvertising(new GattServiceProviderAdvertisingParameters { IsConnectable = true, IsDiscoverable = isAdvertised });
            if (isAdvertised)
            {
                found.Add(service.Uuid);
            }
        }
        if (0 < found.Count)
        {
            Say($"Phones nearby can find the board through this computer's Bluetooth by the service {string.Join(", ", found)}. Windows shows them this " +
                $"computer's name, not \"{name}\", so an app has to look for the service.");
        }
    });

    private async Task Add(GattServiceProvider provider, BleCharacteristic characteristic)
    {
        // Windows makes the descriptors for notifications itself; broadcasts and extended properties are not offered.
        var properties = (GattCharacteristicProperties)(byte)(characteristic.Properties & (BleProperties.Read | BleProperties.WriteWithoutResponse
            | BleProperties.Write | BleProperties.Notify | BleProperties.Indicate));
        var result = await provider.Service.CreateCharacteristicAsync(characteristic.Uuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = properties, ReadProtectionLevel = GattProtectionLevel.Plain, WriteProtectionLevel = GattProtectionLevel.Plain,
        });
        if (BluetoothError.Success != result.Error)
        {
            Say($"Windows did not take the characteristic {characteristic.Uuid} ({result.Error}).");
            return;
        }
        var made = result.Characteristic;
        lock (gate)
        {
            offered[characteristic] = made;
        }
        made.ReadRequested += (_, asked) => Read(characteristic, asked);
        made.WriteRequested += (_, asked) => Write(characteristic, asked);
        made.SubscribedClientsChanged += (sender, _) =>
        {
            foreach (var client in sender.SubscribedClients)
            {
                Here(client.Session);
            }
            bool on = 0 < sender.SubscribedClients.Count;
            lock (gate)
            {
                if (on ? !subscribed.Add(characteristic) : !subscribed.Remove(characteristic))
                {
                    return;
                }
            }
            board?.Subscribe(characteristic, on);
        };
    }

    private async void Read(BleCharacteristic characteristic, GattReadRequestedEventArgs asked)
    {
        var deferral = asked.GetDeferral();
        try
        {
            Here(asked.Session);
            if (await asked.GetRequestAsync() is not { } request)
            {
                return;
            }
            try
            {
                byte[] value = null == board ? throw new IOException("no board is offered") : await board.Read(characteristic).ConfigureAwait(false);
                if (request.Offset > value.Length)
                {
                    request.RespondWithProtocolError(InvalidOffset);
                }
                else
                {
                    request.RespondWithValue(value[(int)request.Offset..].AsBuffer());
                }
            }
            catch (AttributeException refused)
            {
                request.RespondWithProtocolError(refused.Code);
            }
            catch (IOException problem)
            {
                request.RespondWithProtocolError(UnlikelyError);
                Say($"A phone's request did not reach the board: {problem.Message}");
            }
        }
        catch (Exception problem)
        {
            Say($"Windows's Bluetooth reported a problem: {problem.Message.Trim()}");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void Write(BleCharacteristic characteristic, GattWriteRequestedEventArgs asked)
    {
        var deferral = asked.GetDeferral();
        try
        {
            Here(asked.Session);
            if (await asked.GetRequestAsync() is not { } request)
            {
                return;
            }
            bool answers = GattWriteOption.WriteWithResponse == request.Option;
            byte error = 0;
            try
            {
                await (null == board ? throw new IOException("no board is offered")
                    : board.Write(characteristic, request.Value.ToArray(), answers)).ConfigureAwait(false);
            }
            catch (AttributeException refused)
            {
                error = refused.Code;
            }
            catch (IOException problem)
            {
                error = UnlikelyError;
                Say($"A phone's request did not reach the board: {problem.Message}");
            }
            if (answers && 0 == error)
            {
                request.Respond();
            }
            else if (answers)
            {
                request.RespondWithProtocolError(error);
            }
        }
        catch (Exception problem)
        {
            Say($"Windows's Bluetooth reported a problem: {problem.Message.Trim()}");
        }
        finally
        {
            deferral.Complete();
        }
    }

    // A phone's session: the first says that a phone is here, the end of the last that it has gone.
    private void Here(GattSession session)
    {
        string id = session.DeviceId.Id;
        lock (gate)
        {
            if (!phones.TryAdd(id, session))
            {
                return;
            }
        }
        Say("A phone or another device is using the board's Bluetooth services.");
        session.SessionStatusChanged += (_, change) =>
        {
            if (GattSessionStatus.Closed != change.Status)
            {
                return;
            }
            bool last;
            lock (gate)
            {
                last = phones.Remove(id) && 0 == phones.Count;
            }
            if (last)
            {
                board?.Left();
                Say("The phone or other device has left.");
            }
        };
    }

    public void Notify(BleCharacteristic characteristic, byte[] value) => work.Writer.TryWrite(async () =>
    {
        GattLocalCharacteristic? local;
        lock (gate)
        {
            offered.TryGetValue(characteristic, out local);
        }
        if (null != local && 0 < local.SubscribedClients.Count)
        {
            await local.NotifyValueAsync(value.AsBuffer());
        }
    });

    public void Withdraw() => work.Writer.TryWrite(() =>
    {
        Clear();
        return Task.CompletedTask;
    });

    private void Clear()
    {
        lock (gate)
        {
            board = null;
            foreach (var provider in providers)
            {
                if (provider.AdvertisementStatus is GattServiceProviderAdvertisementStatus.Started or GattServiceProviderAdvertisementStatus.Aborted)
                {
                    provider.StopAdvertising();
                }
            }
            providers.Clear();
            offered.Clear();
            subscribed.Clear();
            phones.Clear();
        }
    }

    public void Dispose()
    {
        Withdraw();
        work.Writer.TryComplete();
    }
}
