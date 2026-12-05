// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: UM10204 I2C-bus specification and user manual, revision 7.0 (NXP), section 3.1.

using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// An I2C device on a circuit's SDA and SCL wires: it watches the two lines and answers as the device
/// (<see cref="II2cDevice"/>) would. A START is SDA falling while SCL is high, and a STOP SDA rising while SCL is high.
/// The device reads each bit as SCL rises, and drives SDA (open drain: low, or released to the pull-up) only while SCL
/// is low: the acknowledge after its address and each byte written to it, and the bits of each byte read from it.
/// It answers only while its supply is on, and does not stretch the clock. A line reads low at 1.0 V or less and high
/// at 2.3 V or more (0.3 and 0.7 of 3.3 V), so a bus at 3.3 V or 5 V works.
/// </summary>
public sealed class WireI2cSlave
{
    private static readonly LogicFamily I2cFamily = new("I2C", 1.0, 2.3);

    private enum Phase
    {
        Idle,
        Address,
        Write,
        Read,
        Ignore,
    }

    private readonly II2cDevice device;
    private readonly Driver sdaDriver;
    private readonly DigitalSignal sda, scl;
    private readonly Func<bool> powered;
    private Phase phase;
    private int clocks;
    private int shift;
    private bool selected, reading, masterAck;
    private byte outgoing;

    /// <param name="powered">True while the device's supply is on.</param>
    public WireI2cSlave(ElectricalNetwork network, Node sdaNode, Node sclNode, II2cDevice device, Func<bool> powered)
    {
        this.device = device;
        this.powered = powered;
        sdaDriver = network.Add(new Driver(sdaNode));
        sda = I2cFamily.Input(sdaNode);
        scl = I2cFamily.Input(sclNode);
        sda.Changed += _ => SdaChanged();
        scl.Changed += _ => SclChanged();
    }

    public II2cDevice Device => device;

    private void Pull() => sdaDriver.Drive(0, 20);

    private void Release() => sdaDriver.Release();

    private void SdaChanged()
    {
        if (!scl.Level)
        {
            return;
        }
        if (sda.Level)
        {
            Stop();
        }
        else if (powered())
        {
            Start();
        }
    }

    private void Start()
    {
        Release();
        phase = Phase.Address;
        clocks = 0;
        shift = 0;
    }

    private void Stop()
    {
        Release();
        if (selected)
        {
            device.Stop();
        }
        selected = false;
        phase = Phase.Idle;
    }

    private void SclChanged()
    {
        if (scl.Level)
        {
            Rise();
        }
        else
        {
            Fall();
        }
    }

    /// <summary>SCL rose: the bit on SDA is valid.</summary>
    private void Rise()
    {
        switch (phase)
        {
            case Phase.Address or Phase.Write when 8 > clocks:
                shift = shift << 1 | (sda.Level ? 1 : 0);
                break;
            case Phase.Read when 8 == clocks:
                masterAck = !sda.Level;
                break;
        }
        if (Phase.Idle != phase && Phase.Ignore != phase)
        {
            ++clocks;
        }
    }

    /// <summary>SCL fell: the device may change SDA.</summary>
    private void Fall()
    {
        switch (phase)
        {
            case Phase.Address when 8 == clocks:
                if (device.Address != shift >> 1)
                {
                    phase = Phase.Ignore;
                    return;
                }
                reading = 0 != (shift & 1);
                selected = true;
                Acknowledge(device.Connect(reading));
                break;
            case Phase.Write when 8 == clocks:
                Acknowledge(device.Write((byte)shift));
                break;
            case Phase.Address or Phase.Write when 9 == clocks:
                Release();
                clocks = 0;
                shift = 0;
                if (Phase.Address == phase && reading)
                {
                    phase = Phase.Read;
                    NextByte();
                }
                else
                {
                    phase = Phase.Write;
                }
                break;
            case Phase.Read when 8 > clocks:
                Send(outgoing >> (7 - clocks) & 1);
                break;
            case Phase.Read when 8 == clocks:
                // The controller drives the acknowledge.
                Release();
                break;
            case Phase.Read when 9 == clocks:
                clocks = 0;
                if (masterAck)
                {
                    NextByte();
                }
                else
                {
                    // The last byte: wait for a STOP or a repeated START.
                    phase = Phase.Ignore;
                }
                break;
        }
    }

    private void Acknowledge(bool ack)
    {
        if (ack)
        {
            Pull();
        }
        else
        {
            Release();
            phase = Phase.Ignore;
            // A device that refuses its address or a byte still sees the STOP that follows.
        }
    }

    /// <summary>Takes the next byte from the device and puts its first bit (the most significant) on SDA.</summary>
    private void NextByte()
    {
        // The controller's acknowledge for this byte is not known yet; the device is told one follows.
        outgoing = device.Read(true);
        Send(outgoing >> 7 & 1);
    }

    private void Send(int bit)
    {
        if (0 == bit)
        {
            Pull();
        }
        else
        {
            Release();
        }
    }
}
