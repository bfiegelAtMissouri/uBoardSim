// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// What Windows lets a program do with the computer's Bluetooth, for uBoardSim's Bluetooth LE: whether the radio can be a
// peripheral, which services may be offered, and what a phone or a board then hears. It offers a made-up service for as
// long as it runs, changes no setting, and writes what it found to BluetoothCheck.txt beside it.

using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

var report = new StringBuilder();
void Say(string line)
{
    lock (report)
    {
        Console.WriteLine(line);
        report.AppendLine(line);
    }
}
void Save()
{
    lock (report)
    {
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "BluetoothCheck.txt"), report.ToString());
    }
}
Guid Own(int n) => new($"5b1d000{n}-7a3e-4c55-9e0b-1f2a3b4c5d6e");
Guid Standard(ushort n) => BluetoothUuidHelper.FromShortId(n);

var providers = new List<GattServiceProvider>();
try
{
    Say($"Windows {Environment.OSVersion.Version}, {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}");
    if (await BluetoothAdapter.GetDefaultAsync() is not { } adapter)
    {
        Say("There is no Bluetooth adapter, or it is off.");
        return;
    }
    Say($"adapter: low energy {adapter.IsLowEnergySupported}, central {adapter.IsCentralRoleSupported}, peripheral {adapter.IsPeripheralRoleSupported}, " +
        $"advertisement offload {adapter.IsAdvertisementOffloadSupported}, extended advertising {adapter.IsExtendedAdvertisingSupported}, " +
        $"longest advertisement {adapter.MaxAdvertisementDataLength}");

    foreach (var (uuid, name) in new (Guid, string)[]
    {
        (Standard(0x1800), "Generic Access"), (Standard(0x1801), "Generic Attribute"), (Standard(0x180A), "Device Information"),
        (Standard(0x180F), "Battery"), (Standard(0x180D), "Heart Rate"), (Standard(0x181A), "Environmental Sensing"),
        (Standard(0x1812), "Human Interface Device"), (Standard(0x1805), "Current Time"), (Standard(0x1809), "Health Thermometer"),
        (new("6e400001-b5a3-f393-e0a9-e50e24dcca9e"), "Nordic UART"), (new("adaf0001-c332-42a8-93bd-25e905756cb8"), "Adafruit"),
    })
    {
        try
        {
            var result = await GattServiceProvider.CreateAsync(uuid);
            Say($"service {name}: {result.Error}");
        }
        catch (Exception exception)
        {
            Say($"service {name}: {exception.GetType().Name} {exception.HResult:x8} {exception.Message.Trim()}");
        }
    }

    // The sketch BleBoards' service, so that a board that runs it can be the phone; and a second one.
    var first = await Offer(Own(1));
    var second = await Offer(Standard(0x181A));
    if (first is null)
    {
        return;
    }
    var counter = (await first.Service.CreateCharacteristicAsync(Own(2), new()
    {
        CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify, UserDescription = "A counter",
    })).Characteristic;
    var echo = (await first.Service.CreateCharacteristicAsync(Own(3), new()
    {
        CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Write
            | GattCharacteristicProperties.WriteWithoutResponse | GattCharacteristicProperties.Notify,
    })).Characteristic;
    int count = 0;
    byte[] last = [];
    counter.ReadRequested += async (_, request) =>
    {
        using var deferral = request.GetDeferral();
        if (await request.GetRequestAsync() is { } read)
        {
            Say($"{DateTime.Now:HH:mm:ss.fff} read of the counter, offset {read.Offset}, at most {read.Length} bytes, by {request.Session.DeviceId.Id[^17..]}");
            read.RespondWithValue(Encoding.ASCII.GetBytes(count.ToString()).AsBuffer());
        }
    };
    echo.ReadRequested += async (_, request) =>
    {
        using var deferral = request.GetDeferral();
        (await request.GetRequestAsync())?.RespondWithValue(last.AsBuffer());
    };
    echo.WriteRequested += async (_, request) =>
    {
        using var deferral = request.GetDeferral();
        if (await request.GetRequestAsync() is not { } write)
        {
            return;
        }
        last = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(write.Value.ToArray()).ToUpperInvariant());
        Say($"{DateTime.Now:HH:mm:ss.fff} write of \"{Encoding.ASCII.GetString(write.Value.ToArray())}\", {write.Option}, longest packet {request.Session.MaxPduSize}");
        if (GattWriteOption.WriteWithResponse == write.Option)
        {
            write.Respond();
        }
        await echo.NotifyValueAsync(last.AsBuffer());
    };
    counter.SubscribedClientsChanged += (_, _) => Say($"{DateTime.Now:HH:mm:ss.fff} subscribed to the counter: {counter.SubscribedClients.Count}" +
        string.Concat(counter.SubscribedClients.Select(client => $", up to {client.MaxNotificationSize} bytes")));

    foreach (var provider in new[] { first, second })
    {
        if (provider is null)
        {
            continue;
        }
        provider.AdvertisementStatusChanged += (_, change) => Say($"advertising {provider.Service.Uuid}: {change.Status} {change.Error}");
        provider.StartAdvertising(new GattServiceProviderAdvertisingParameters { IsConnectable = true, IsDiscoverable = true });
    }

    // Whether a program may send a name or a manufacturer's data of its own.
    foreach (var (what, set) in new (string, Action<BluetoothLEAdvertisement>)[]
    {
        ("a name", advertisement => advertisement.LocalName = "uB one"),
        ("a manufacturer's data", advertisement => advertisement.ManufacturerData.Add(new(0xFFFF, new byte[] { 1, 2, 3 }.AsBuffer()))),
    })
    {
        try
        {
            var advertisement = new BluetoothLEAdvertisement();
            set(advertisement);
            var publisher = new BluetoothLEAdvertisementPublisher(advertisement);
            publisher.StatusChanged += (_, change) => Say($"own advertisement with {what}: {change.Status} {change.Error}");
            publisher.Start();
            await Task.Delay(3000);
            publisher.Stop();
        }
        catch (Exception exception)
        {
            Say($"own advertisement with {what}: {exception.GetType().Name} {exception.HResult:x8} {exception.Message.Trim()}");
        }
    }

    Save();
    Say("Now offering the service 5b1d0001-... Look for it with a phone's Bluetooth scanner (nRF Connect or LightBlue): note the name it");
    Say("shows, connect, read the counter, turn on its notifications, and write to the echo. Press Enter here to finish.");
    var finished = Task.Run(Console.ReadLine);
    while (!finished.IsCompleted)
    {
        await Task.WhenAny(finished, Task.Delay(500));
        ++count;
        if (0 < counter.SubscribedClients.Count)
        {
            await counter.NotifyValueAsync(Encoding.ASCII.GetBytes(count.ToString()).AsBuffer());
        }
    }
}
catch (Exception exception)
{
    Say($"stopped: {exception}");
}
finally
{
    foreach (var provider in providers)
    {
        try
        {
            provider.StopAdvertising();
        }
        catch (Exception)
        {
            // It was not advertising.
        }
    }
    Save();
    Console.WriteLine($"The report is in {Path.Combine(AppContext.BaseDirectory, "BluetoothCheck.txt")}");
}

async Task<GattServiceProvider?> Offer(Guid uuid)
{
    var result = await GattServiceProvider.CreateAsync(uuid);
    Say($"offering {uuid}: {result.Error}");
    if (BluetoothError.Success != result.Error)
    {
        return null;
    }
    providers.Add(result.ServiceProvider);
    return result.ServiceProvider;
}
