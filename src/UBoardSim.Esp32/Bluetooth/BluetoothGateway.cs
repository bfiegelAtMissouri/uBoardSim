// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.Concurrent;

namespace UBoardSim.Esp32.Bluetooth;

/// <summary>
/// Offers a simulated board's Bluetooth services through this computer's own Bluetooth, so that a phone nearby uses them. It
/// listens on the boards' air. The first board that advertises and can be connected to is the one offered, one at a time.
/// The gateway connects to it once to learn its services, and leaves; after that it connects when a phone asks for
/// something and leaves when the phone does, so the program sees a phone's coming and going. A program that does not
/// advertise again after the first look is started again, since it would wait for ever.
/// </summary>
/// <remarks>Everything but what <see cref="IPhoneRequests"/> takes happens on the thread that runs the design. So the waits here and in
/// <see cref="BleConnection"/> do not use ConfigureAwait(false), which, on a window's thread, would go on beside the design.</remarks>
public sealed class BluetoothGateway : IPhoneRequests, IDisposable
{
    // How long a board may take to advertise again, and to take a connection, in its own time.
    private const double AdvertiseAgainSeconds = 3, ConnectSeconds = 10;

    private static readonly Guid GenericAccess = BleUuid.From(0x1800), GenericAttribute = BleUuid.From(0x1801), DeviceName = BleUuid.From(0x2A00);

    private readonly BleHost host;
    private readonly IComputerBluetooth computer;
    private readonly Action<BleAddress> restart;
    private readonly ConcurrentQueue<Action> asked = new();
    private readonly HashSet<ushort> subscribed = [];
    private BleDevice? offered;
    private IReadOnlyList<BleService> services = [];
    private bool learning, advertisesAgain;
    private double now, restartAt = double.PositiveInfinity, giveUpAt = double.PositiveInfinity;
    private BleConnection? connection;
    private Task<BleConnection>? connecting;

    /// <summary>Something for the user to know.</summary>
    public event Action<string>? Said;

    /// <summary>Whether a board's services are offered.</summary>
    public bool Offering => null != offered && !learning;

    /// <summary>Whether a phone's connection to the board is open.</summary>
    public bool PhoneConnected => !learning && null != connection;

    /// <param name="restart">Starts the board with an address again, as its RESET button does.</param>
    public BluetoothGateway(BleAir air, IComputerBluetooth computer, Action<BleAddress> restart)
    {
        this.computer = computer;
        this.restart = restart;
        host = new BleHost(air, [0x01, 0x00, 0x00, 0x5B, 0x5B, 0x02]); // a locally administered address
        host.Heard += Heard;
        computer.Said += Say;
        host.Scan(true);
    }

    private void Say(string text) => Said?.Invoke(text);

    /// <summary>Runs up to <paramref name="seconds"/> of the design's time. Called about every millisecond of it.</summary>
    public void Run(double seconds)
    {
        now = seconds;
        while (asked.TryDequeue(out var action))
        {
            action();
        }
        host.Run(seconds);
        if (now >= restartAt)
        {
            restartAt = double.PositiveInfinity;
            if (!advertisesAgain && null != offered)
            {
                Say("The program does not advertise again after a disconnection, so the board was started again. (The computer had connected to it " +
                    "to learn its services.)");
                restart(offered.Address);
            }
        }
        if (now >= giveUpAt)
        {
            giveUpAt = double.PositiveInfinity;
            host.CancelConnect();
        }
    }

    private void Heard(BleDevice device)
    {
        if (null == offered && !learning && device.Connectable)
        {
            offered = device;
            Learn(device);
        }
        else if (offered?.Address == device.Address)
        {
            offered = device; // its name may have come with a scan response
            advertisesAgain |= device.Connectable && null == connection;
        }
    }

    private async void Learn(BleDevice device)
    {
        learning = true;
        try
        {
            var link = await Connect(device.Address);
            await link.ExchangeMtu();
            var found = await link.Discover();
            string name = offered?.Name ?? device.Name ?? "";
            if (0 == name.Length && found.SelectMany(service => service.Characteristics).FirstOrDefault(entry => DeviceName == entry.Uuid) is { } entry)
            {
                name = System.Text.Encoding.UTF8.GetString(await link.Read(entry.Handle));
            }
            services = [.. found.Where(service => GenericAccess != service.Uuid && GenericAttribute != service.Uuid)];
            advertisesAgain = false;
            link.Disconnect();
            host.Scan(true); // everything heard from now on is reported anew
            restartAt = now + AdvertiseAgainSeconds;
            if (0 == services.Count)
            {
                Say($"\"{name}\" has no Bluetooth services to offer.");
                return;
            }
            computer.Offer(name, services, device.Services, this);
        }
        catch (Exception problem) when (problem is IOException or AttributeException)
        {
            Say($"The board's Bluetooth services could not be read: {problem.Message}");
            offered = null; // the next advertisement tries again
        }
        catch (Exception problem)
        {
            // It would fail the same way again.
            Say($"The board's Bluetooth services could not be offered: {problem.GetType().Name}: {problem.Message}");
        }
        finally
        {
            learning = false;
        }
    }

    private async Task<BleConnection> Connect(BleAddress address)
    {
        if (null != connection)
        {
            return connection;
        }
        if (null == connecting)
        {
            giveUpAt = now + ConnectSeconds;
            connecting = host.Connect(address);
        }
        try
        {
            var link = await connecting;
            if (connection != link)
            {
                connection = link;
                link.Ended += () =>
                {
                    connection = null;
                    subscribed.Clear();
                };
                link.Notified += Notified;
            }
            return link;
        }
        finally
        {
            connecting = null;
            giveUpAt = double.PositiveInfinity;
        }
    }

    private void Notified(ushort handle, byte[] value)
    {
        if (services.SelectMany(service => service.Characteristics).FirstOrDefault(entry => handle == entry.Handle) is { } characteristic)
        {
            computer.Notify(characteristic, value);
        }
    }

    // A phone's requests, taken to the thread the design runs on.

    private Task<T> OnBoard<T>(Func<BleConnection, Task<T>> use)
    {
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        asked.Enqueue(async () =>
        {
            try
            {
                if (offered is not { } board)
                {
                    throw new IOException("No board is offered.");
                }
                bool came = null == connection;
                var link = await Connect(board.Address);
                if (came && 23 == link.Mtu)
                {
                    await link.ExchangeMtu();
                }
                answer.TrySetResult(await use(link));
            }
            catch (Exception problem)
            {
                answer.TrySetException(problem);
            }
        });
        return answer.Task;
    }

    public Task<byte[]> Read(BleCharacteristic characteristic) => OnBoard(link => link.Read(characteristic.Handle));

    public Task Write(BleCharacteristic characteristic, byte[] value, bool withResponse) => OnBoard(async link =>
    {
        if (withResponse || 0 == (characteristic.Properties & BleProperties.WriteWithoutResponse))
        {
            await link.Write(characteristic.Handle, value);
        }
        else
        {
            link.WriteWithoutResponse(characteristic.Handle, value);
        }
        return true;
    });

    public async void Subscribe(BleCharacteristic characteristic, bool on)
    {
        try
        {
            await OnBoard(async link =>
            {
                if (on ? subscribed.Add(characteristic.Handle) : subscribed.Remove(characteristic.Handle))
                {
                    await link.Subscribe(characteristic, on);
                }
                return true;
            });
        }
        catch (Exception problem)
        {
            Say($"The board did not take a phone's request for notifications: {problem.Message}");
        }
    }

    public void Left() => asked.Enqueue(() =>
    {
        if (!learning)
        {
            connection?.Disconnect();
        }
    });

    public bool Disposed { get; private set; }

    public void Dispose()
    {
        Disposed = true;
        computer.Said -= Say;
        computer.Dispose();
    }
}
