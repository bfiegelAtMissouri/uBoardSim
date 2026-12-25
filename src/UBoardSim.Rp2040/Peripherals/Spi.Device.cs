// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 4.4 (SPI, an Arm PrimeCell PL022); RP2350 Datasheet, section 12.3.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The block as a device (SSPCR1.MS), which follows CSn, SCK, and RX and answers on TX edge by edge, as a Pico and a Pico 2 W do
/// (tools/measurements/rp_spi_device):
/// <list type="bullet">
/// <item>Motorola: as CSn falls, the block takes the next value from the transmit FIFO, or 0 from an empty one, and puts its first bit
/// on TX; a value written later waits. With SPH 0 it takes one frame, then ignores SCK until CSn has been high; with SPH 1 the frames may
/// follow one another with CSn low, each taking its value at its first edge. A frame that CSn cuts short is lost, and its value too.</item>
/// <item>TI: a fall of SCK with CSn high starts a frame, and the next rise takes its value.</item>
/// <item>Microwire: 8 control bits go to the receive FIFO, and the fall of the clock after them takes the value to send.</item>
/// </list>
/// An RP2040 drives TX all the time, chosen or not, and whatever SSPCR1.SOD says; an RP2350 drives it while the frame needs it and SOD is
/// clear. With SOD the value stays in the FIFO.
/// </summary>
public sealed partial class Spi
{
    const uint OutputDisable = 8;
    bool selectSeen = true, clockSeen, deviceActive, deviceDrives, frameStarts, frameDone, following;
    int selectPin = -1, clockPin = -1, deviceBit, microwireClocks;
    ushort deviceValue, deviceReceived;

    /// <summary>The cycle of clk_sys in which the last frame ended, from which its timeout counts.</summary>
    ulong receivedCycle;

    /// <summary>Whether the device is chosen or in a frame.</summary>
    bool DeviceBusy => deviceActive || frameStarts;

    void FollowPins()
    {
        if (!following) return;
        bool select = pins!.Input(selectPin), clock = pins.Input(clockPin);
        bool selectMoved = select != selectSeen, clockMoved = clock != clockSeen;
        if (!selectMoved && !clockMoved) return;
        (selectSeen, clockSeen) = (select, clock);
        bool drove = deviceDrives, level = transmitLine;
        if (selectMoved && FrameFormat.Ti != Format) Select(!select);
        if (clockMoved)
        {
            switch (Format)
            {
                case FrameFormat.Ti:
                    TiEdge(clock, select);
                    break;
                case FrameFormat.Microwire when deviceActive:
                    MicrowireEdge(clock);
                    break;
                case FrameFormat.Motorola when deviceActive && !frameDone:
                    MotorolaEdge(clock != Polarity);
                    break;
            }
        }
        if (drove != deviceDrives || level != transmitLine) pins.Update(pinMask);
    }

    void Select(bool selected)
    {
        deviceActive = selected;
        frameStarts = frameDone = false;
        deviceBit = microwireClocks = 0;
        transmitLine = false;
        deviceDrives = selected && FrameFormat.Motorola == Format;
        if (deviceDrives) TakeValue();
    }

    /// <summary>Takes the value to send and puts its first bit on TX.</summary>
    void TakeValue()
    {
        deviceValue = 0 == transmit.Count ? (ushort)0 : 0 != (control1 & OutputDisable) ? transmit.Peek() : transmit.Dequeue();
        deviceReceived = 0;
        deviceBit = 0;
        PutBit();
    }

    void PutBit() => transmitLine = 0 != (deviceValue >> (Bits - 1 - deviceBit) & 1);

    /// <summary>Samples RX. Returns whether the frame has all its <paramref name="bits"/>.</summary>
    bool TakeBit(int bits)
    {
        deviceReceived = (ushort)(deviceReceived << 1 | (0 <= rxPin && pins!.Input(rxPin) ? 1 : 0));
        if (bits > ++deviceBit) return false;
        Receive(deviceReceived);
        EndTimeout();
        receivedCycle = pins!.CycleCount;
        return true;
    }

    void MotorolaEdge(bool leading)
    {
        if (leading == Phase)
        {
            // The edge that changes the data: with SPH 1, the first after CSn's fall leaves the first bit.
            if (frameStarts)
            {
                frameStarts = false;
                TakeValue();
            }
            else PutBit();
            return;
        }
        if (!TakeBit(Bits)) return;
        // TX keeps the last bit.
        deviceBit = Bits - 1;
        if (Phase) frameStarts = true;
        else frameDone = true;
    }

    void TiEdge(bool rises, bool select)
    {
        if (rises)
        {
            if (frameStarts)
            {
                frameStarts = false;
                deviceActive = true;
                TakeValue();
            }
            else if (deviceActive) PutBit();
            return;
        }
        if (deviceActive && TakeBit(Bits)) deviceActive = false;
        if (select)
        {
            frameStarts = deviceDrives = true;
            deviceActive = false;
        }
        else if (!deviceActive) transmitLine = deviceDrives = false;
    }

    void MicrowireEdge(bool rises)
    {
        const int first = ControlBits + TurnaroundBits;
        if (rises)
        {
            if (ControlBits <= microwireClocks) return;
            if (0 == microwireClocks) (deviceBit, deviceReceived) = (0, 0);
            deviceDrives = TakeBit(ControlBits);
            return;
        }
        ++microwireClocks;
        if (first == microwireClocks) TakeValue();
        else if (first + Bits == microwireClocks)
        {
            microwireClocks = 0;
            transmitLine = false;
        }
        else if (first < microwireClocks)
        {
            ++deviceBit;
            PutBit();
        }
    }

    /// <summary>Begins or ends following the pins, as the program sets the mode, the block's enable, or a pin's function.</summary>
    void FollowDevicePins()
    {
        if (null == pins) return;
        FindPins();
        bool follows = Peripheral && Enabled && 0 <= selectPin && 0 <= clockPin;
        pins.Watch(this, follows ? pinMask : 0, FollowPins);
        if (follows != following)
        {
            following = follows;
            (selectSeen, clockSeen) = (true, follows && pins.Input(clockPin));
            deviceActive = deviceDrives = frameStarts = frameDone = transmitLine = false;
        }
        FollowPins();
    }
}
