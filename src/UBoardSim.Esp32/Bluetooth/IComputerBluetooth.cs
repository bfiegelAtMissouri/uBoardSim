// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Bluetooth;

/// <summary>
/// This computer's own Bluetooth, as the operating system lets a program use it: it offers a board's services to phones and
/// other devices nearby. Its calls to <see cref="IPhoneRequests"/> come on any thread.
/// </summary>
public interface IComputerBluetooth : IDisposable
{
    /// <summary>Something for the user to know: Bluetooth is off, a service was refused, a phone came.</summary>
    event Action<string>? Said;

    /// <summary>Offers services in place of any before, under a name if the system lets a program choose one.</summary>
    /// <param name="advertised">The services the board names in its advertisement.</param>
    void Offer(string name, IReadOnlyList<BleService> services, IReadOnlyList<Guid> advertised, IPhoneRequests board);

    /// <summary>Offers nothing more.</summary>
    void Withdraw();

    /// <summary>Sends a characteristic's new value to the phones that asked for it.</summary>
    void Notify(BleCharacteristic characteristic, byte[] value);
}

/// <summary>What phones ask of the services offered. A refusal is an <see cref="AttributeException"/>.</summary>
public interface IPhoneRequests
{
    Task<byte[]> Read(BleCharacteristic characteristic);

    Task Write(BleCharacteristic characteristic, byte[] value, bool withResponse);

    /// <summary>The first phone asked for a characteristic's notifications, or the last wants no more.</summary>
    void Subscribe(BleCharacteristic characteristic, bool on);

    /// <summary>The phone has gone.</summary>
    void Left();
}
