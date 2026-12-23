// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;
using UBoardSim.Rp2040;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Tests;

/// <summary>A paused DMA channel and its count of requests, as measured on a Pico 2 W
/// (tools/measurements/rp2350_shared).</summary>
public class RpDmaPauseTests
{
    const uint Read = 0x00, Write = 0x04, Count = 0x08, ControlTrigger = 0x0C, ControlOnly = 0x10, RequestCount = 0x800;
    const uint Source = ArmTestBus.RamBase, Target = ArmTestBus.RamBase + 0x1000;

    [Theory(DisplayName = "DMA: a channel paused by EN stays busy and counts its requests, which it uses when EN is set again")]
    [InlineData(false)]
    [InlineData(true)]
    public void Pause(bool rp2350)
    {
        int request = rp2350 ? 32 : 24;                 // PWM slice 0's wrap
        uint busy = 1u << (rp2350 ? 26 : 24);
        uint control = 1 | 2u << 2 | (uint)request << (rp2350 ? 17 : 15);
        var dma = new Dma(new ArmTestBus(), rp2350);

        // Requests are counted while the channel is idle, once its DREQ is selected, and a start clears them.
        dma.Write(ControlOnly, control);
        for (int i = 0; 5 > i; ++i) dma.Pulse(request);
        Assert.Equal(5u, dma.Read(RequestCount));
        dma.Write(Read, Source);
        dma.Write(Write, Target);
        dma.Write(Count, 60);
        dma.Write(ControlTrigger, control);
        Assert.Equal(0u, dma.Read(RequestCount));
        dma.Tick(100);
        Assert.Equal(60u, dma.Read(Count));

        dma.Write(ControlOnly, control & ~1u);
        for (int i = 0; 20 > i; ++i) dma.Pulse(request);
        dma.Tick(1000);
        Assert.Equal((60u, busy, 20u), (dma.Read(Count), dma.Read(ControlOnly) & busy, dma.Read(RequestCount)));
        dma.Write(ControlOnly, control);
        dma.Tick(100);
        Assert.Equal((40u, busy, 0u), (dma.Read(Count), dma.Read(ControlOnly) & busy, dma.Read(RequestCount)));
        dma.Pulse(request);
        dma.Tick(10);
        Assert.Equal(39u, dma.Read(Count));
    }

    [Fact(DisplayName = "DMA: two channels paced by one DREQ each take every request, and a write to CTDREQ clears a channel's")]
    public void SharedRequest()
    {
        const int request = 24;
        const uint control = 1 | 2u << 2 | (uint)request << 15, channelSize = 0x40;
        var dma = new Dma(new ArmTestBus(), false);
        for (uint channel = 0; 2 > channel; ++channel)
        {
            dma.Write(channel * channelSize + Read, Source);
            dma.Write(channel * channelSize + Write, Target);
            dma.Write(channel * channelSize + Count, 10);
            dma.Write(channel * channelSize + ControlTrigger, control);
        }
        for (int i = 0; 3 > i; ++i) dma.Pulse(request);
        dma.Write(channelSize + RequestCount, 0);
        dma.Tick(100);
        Assert.Equal((7u, 10u), (dma.Read(Count), dma.Read(channelSize + Count)));
    }
}
