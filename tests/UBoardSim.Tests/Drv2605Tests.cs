// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;

namespace UBoardSim.Tests;

/// <summary>
/// The DRV2605L haptic motor driver through its registers, with no microcontroller: the writes the Adafruit_DRV2605
/// library makes (version 1.2.4), the waveform sequencer and its timing, real-time playback, standby, and the IN/TRIG
/// trigger modes. The clock is set by hand.
/// </summary>
public class Drv2605Tests
{
    sealed class Clock
    {
        public double Now;
    }

    static void Write(II2cDevice device, params byte[] bytes)
    {
        Assert.True(device.Connect(false));
        foreach (byte b in bytes) Assert.True(device.Write(b));
        device.Stop();
    }

    static byte ReadRegister(II2cDevice device, byte register)
    {
        Assert.True(device.Connect(false));
        device.Write(register);
        Assert.True(device.Connect(true));
        byte value = device.Read(false);
        device.Stop();
        return value;
    }

    /// <summary>What Adafruit_DRV2605's begin() writes: MODE out of standby, RTP_INPUT 0, a strong click (effect 1)
    /// then the end of the sequence, the time offsets 0, ATH_MAX_INPUT 0x64, then N_ERM_LRA cleared (ERM) and
    /// ERM_OPEN_LOOP set, each by a read, modify, and write.</summary>
    static void Begin(Drv2605 chip)
    {
        // Adafruit_I2CDevice::begin() checks for the device with an address-only write.
        Assert.True(chip.Connect(false));
        chip.Stop();
        Write(chip, 0x01, 0x00);
        Write(chip, 0x02, 0x00);
        Write(chip, 0x04, 1);
        Write(chip, 0x05, 0);
        Write(chip, 0x0D, 0);
        Write(chip, 0x0E, 0);
        Write(chip, 0x0F, 0);
        Write(chip, 0x10, 0);
        Write(chip, 0x13, 0x64);
        Write(chip, 0x1A, (byte)(ReadRegister(chip, 0x1A) & 0x7F));
        Write(chip, 0x1D, (byte)(ReadRegister(chip, 0x1D) | 0x20));
    }

    [Fact(DisplayName = "DRV2605L: reset values, DEVICE_ID 7, and STANDBY at power-up")]
    public void ResetValues()
    {
        var clock = new Clock();
        var chip = new Drv2605(() => clock.Now);
        Assert.Equal(0x5A, chip.Address);
        Assert.Equal(0xE0, ReadRegister(chip, 0x00));      // DEVICE_ID 7: DRV2605L
        Assert.Equal(7, ReadRegister(chip, 0x00) >> 5);
        Assert.Equal(0x40, ReadRegister(chip, 0x01));      // STANDBY, internal trigger
        Assert.Equal(0x01, ReadRegister(chip, 0x03));      // library A
        Assert.Equal(0x01, ReadRegister(chip, 0x04));
        Assert.Equal(0x3E, ReadRegister(chip, 0x16));      // RATED_VOLTAGE
        Assert.Equal(0x8C, ReadRegister(chip, 0x17));      // OD_CLAMP
        Assert.Equal(0x36, ReadRegister(chip, 0x1A));      // N_ERM_LRA 0: ERM
        Assert.Equal(0xA0, ReadRegister(chip, 0x1D));      // ERM_OPEN_LOOP, signed RTP
        Assert.True(chip.Standby);
        Assert.False(chip.Lra);
        Write(chip, 0x00, 0x00);                           // STATUS is read-only
        Assert.Equal(0xE0, ReadRegister(chip, 0x00));
        // A multi-byte write fills consecutive registers.
        Write(chip, 0x04, 0x0E, 0x8A, 0x2F);
        Assert.Equal(0x2F, ReadRegister(chip, 0x06));
        // DEV_RESET restores the reset values and clears itself.
        Write(chip, 0x01, 0x80);
        Assert.Equal(0x40, ReadRegister(chip, 0x01));
        Assert.Equal(0x01, ReadRegister(chip, 0x04));
        Assert.Equal(0x00, ReadRegister(chip, 0x06));
    }

    [Fact(DisplayName = "DRV2605L: Adafruit_DRV2605 begin, selectLibrary(1), INTTRIG, a strong click, and go; GO clears when it ends")]
    public void AdafruitStrongClick()
    {
        var clock = new Clock();
        var chip = new Drv2605(() => clock.Now);
        Assert.Equal(0xE0, ReadRegister(chip, 0x00));
        Begin(chip);
        Assert.False(chip.Standby);
        Assert.False(chip.Lra);
        Assert.Equal(0xA0, ReadRegister(chip, 0x1D) & 0xA0);
        Write(chip, 0x03, 1);                              // selectLibrary(1)
        Write(chip, 0x01, 0x00);                           // setMode(DRV2605_MODE_INTTRIG)
        Write(chip, 0x04, 1);                              // setWaveform(0, 1): strong click, 100 %
        Write(chip, 0x05, 0);                              // setWaveform(1, 0): end
        Assert.Equal(0, chip.DriveLevel);
        Assert.Equal(0, ReadRegister(chip, 0x0C));
        clock.Now = 1.0;
        Write(chip, 0x0C, 1);                              // go()
        Assert.Equal(1, ReadRegister(chip, 0x0C));
        Assert.True(chip.Playing);
        double length = Drv2605.EffectSeconds(1);
        Assert.Equal(0.0685, length, 0.001);
        Assert.Equal(1.0 + length, chip.NextChange!.Value, 1e-9);
        clock.Now = 1.0 + length / 2;
        Assert.Equal(1.0, chip.DriveLevel);                // driven during the click
        Assert.Equal(1, ReadRegister(chip, 0x0C));
        clock.Now = 1.0 + length + 0.001;
        Assert.Equal(0, ReadRegister(chip, 0x0C));         // GO clears itself at the end
        Assert.Equal(0, chip.DriveLevel);
        Assert.Null(chip.NextChange);

        // go() again plays it again; stop() (GO 0) cancels it.
        clock.Now = 2.0;
        Write(chip, 0x0C, 1);
        clock.Now = 2.01;
        Assert.Equal(1.0, chip.DriveLevel);
        Write(chip, 0x0C, 0);
        Assert.Equal(0, chip.DriveLevel);
        Assert.Equal(0, ReadRegister(chip, 0x0C));
    }

    [Fact(DisplayName = "DRV2605L: the sequencer plays effects and waits in order, at each effect's strength; library 0 is empty")]
    public void Sequence()
    {
        var clock = new Clock();
        var chip = new Drv2605(() => clock.Now);
        Begin(chip);
        // Strong click 30 % (3), a 100 ms wait, Buzz 1 (47, 200 ms), then a ramp down from 100 % (77, 1 s).
        Write(chip, 0x04, 3, 0x80 | 10, 47, 77, 0);
        Write(chip, 0x0C, 1);
        const double Tick = Drv2605.TickSeconds;           // 5 ms by the chip's clock
        const double Wait = 14 * Tick, Buzz = Wait + 20 * Tick, Ramp = Buzz + 40 * Tick, End = Ramp + 200 * Tick;
        clock.Now = 0.025;
        Assert.Equal(0.3, chip.DriveLevel, 1e-9);
        clock.Now = 0.100;
        Assert.Equal(0, chip.DriveLevel);                  // the wait
        Assert.Equal(1, ReadRegister(chip, 0x0C));
        clock.Now = Buzz + 0.010;
        Assert.Equal(1.0, chip.DriveLevel);                // the buzz
        clock.Now = Ramp + 100 * Tick;
        Assert.Equal(0.5, chip.DriveLevel, 1e-9);          // halfway down the ramp
        // While a ramp plays, the next change is a ramp step away.
        Assert.Equal(clock.Now + Drv2605.RampStepSeconds, chip.NextChange!.Value, 1e-9);
        clock.Now = End - 0.001;
        Assert.Equal(1, ReadRegister(chip, 0x0C));
        clock.Now = End + 0.001;
        Assert.Equal(0, ReadRegister(chip, 0x0C));

        // With the empty library, the sequence ends at once.
        Write(chip, 0x03, 0);
        Write(chip, 0x04, 1, 0);
        Write(chip, 0x0C, 1);
        Assert.Equal(0, ReadRegister(chip, 0x0C));
        Assert.Equal(0, chip.DriveLevel);
    }

    [Fact(DisplayName = "DRV2605L: real-time playback drives the RTP_INPUT level, signed or unsigned")]
    public void RealTimePlayback()
    {
        var clock = new Clock();
        var chip = new Drv2605(() => clock.Now);
        Begin(chip);
        Write(chip, 0x01, 0x05);                           // setMode(DRV2605_MODE_REALTIME)
        Assert.Equal(0, chip.DriveLevel);
        Write(chip, 0x02, 0x7F);                           // setRealtimeValue: full scale, signed
        Assert.Equal(1.0, chip.DriveLevel, 1e-9);
        Write(chip, 0x02, 0x40);
        Assert.Equal(64 / 127.0, chip.DriveLevel, 1e-9);
        Write(chip, 0x02, 0x80);                           // negative: braking, no forward drive
        Assert.Equal(0, chip.DriveLevel);
        Write(chip, 0x1D, (byte)(ReadRegister(chip, 0x1D) | 0x08));  // DATA_FORMAT_RTP: unsigned
        Assert.Equal(128 / 255.0, chip.DriveLevel, 1e-9);
        Write(chip, 0x02, 0x00);
        Assert.Equal(0, chip.DriveLevel);
    }

    [Fact(DisplayName = "DRV2605L: standby stops the drive and ignores GO; N_ERM_LRA selects an LRA")]
    public void StandbyGating()
    {
        var clock = new Clock();
        var chip = new Drv2605(() => clock.Now);
        // At power-up, in standby: RTP and GO do nothing.
        Write(chip, 0x01, 0x45);                           // standby, RTP
        Write(chip, 0x02, 0x7F);
        Assert.Equal(0, chip.DriveLevel);
        Write(chip, 0x01, 0x05);                           // out of standby
        Assert.Equal(1.0, chip.DriveLevel, 1e-9);
        Write(chip, 0x01, 0x45);                           // back into standby
        Assert.Equal(0, chip.DriveLevel);
        Write(chip, 0x01, 0x40);                           // standby, internal trigger
        Write(chip, 0x0C, 1);
        Assert.Equal(0, ReadRegister(chip, 0x0C));
        Assert.False(chip.Playing);
        // Entering standby cancels a sequence.
        Write(chip, 0x01, 0x00);
        Write(chip, 0x0C, 1);
        clock.Now = 0.01;
        Assert.Equal(1.0, chip.DriveLevel);
        Write(chip, 0x01, 0x40);
        Assert.Equal(0, chip.DriveLevel);
        Assert.Equal(0, ReadRegister(chip, 0x0C));
        // useLRA()
        Write(chip, 0x1A, (byte)(ReadRegister(chip, 0x1A) | 0x80));
        Assert.True(chip.Lra);
    }

    [Fact(DisplayName = "DRV2605L: IN/TRIG starts and cancels the sequence in the edge and level trigger modes; diagnostics and auto-calibration clear GO")]
    public void ExternalTrigger()
    {
        var clock = new Clock();
        var chip = new Drv2605(() => clock.Now);
        Begin(chip);
        Write(chip, 0x04, 14, 0);                          // Strong Buzz, 200 ms
        Write(chip, 0x01, 0x01);                           // external trigger, edge
        chip.SetTrigger(true);
        clock.Now = 0.1;
        Assert.Equal(1.0, chip.DriveLevel);
        chip.SetTrigger(false);                            // a falling edge does nothing
        Assert.Equal(1.0, chip.DriveLevel);
        chip.SetTrigger(true);                             // a second rising edge cancels it
        Assert.Equal(0, chip.DriveLevel);
        Assert.Equal(0, ReadRegister(chip, 0x0C));
        chip.SetTrigger(false);

        Write(chip, 0x01, 0x02);                           // external trigger, level
        clock.Now = 1.0;
        chip.SetTrigger(true);
        clock.Now = 1.1;
        Assert.Equal(1.0, chip.DriveLevel);
        Assert.Equal(1, ReadRegister(chip, 0x0C));
        chip.SetTrigger(false);                            // a falling edge cancels it
        Assert.Equal(0, chip.DriveLevel);
        Assert.Equal(0, ReadRegister(chip, 0x0C));

        Write(chip, 0x01, 0x07);                           // auto-calibration
        clock.Now = 2.0;
        Write(chip, 0x0C, 1);
        Assert.Equal(1, ReadRegister(chip, 0x0C));
        clock.Now = 2.0 + 0.705 + 0.001;                   // AUTO_CAL_TIME 2 at reset
        Assert.Equal(0, ReadRegister(chip, 0x0C));
        Assert.Equal(0, ReadRegister(chip, 0x00) & 0x08);  // DIAG_RESULT: passed
    }

    [Fact(DisplayName = "DRV2605L: the effects list's strengths, and each library's times as measured on Adafruit's breakout")]
    public void EffectTable()
    {
        // The times GO read 1, in ms, less the 0.7 ms that polling it adds: tools/measurements/feather_i2c_boards/measured_drv2605l_go.txt.
        foreach (var (library, effect, measured) in new[]
                 {
                     (1, 1, 69.2), (1, 14, 196.6), (1, 15, 734.8), (1, 16, 979.8), (1, 47, 196.4), (1, 58, 490.3), (1, 70, 1468.8),
                     (1, 81, 196.5), (1, 118, 9783.8), (2, 1, 59.7), (3, 1, 64.5), (4, 1, 79.0), (5, 58, 505.0), (7, 52, 480.9), (7, 112, 715.0),
                 })
            Assert.Equal(measured - 0.7, 1000 * Drv2605.EffectSeconds(effect, library), 1.5);
        var triple = Drv2605.Effect(12);                        // Triple Click 100 %: three pulses, two pauses
        Assert.Equal(5, triple.Count);
        Assert.Equal(Drv2605.EffectSeconds(12), triple.Sum(piece => piece.Seconds), 1e-9);
        Assert.Equal(0.6, Drv2605.Effect(2)[0].From, 1e-9);     // Strong Click 60 %
        Assert.Equal(0.1, Drv2605.Effect(69)[0].From, 1e-9);    // Transition Hum 6, 10 %
        var down = Drv2605.Effect(70)[0];                       // Ramp Down Long Smooth 1, 100 to 0 %
        Assert.Equal((Math.Round(300 * Drv2605.TickSeconds, 9), 1.0, 0.0), (Math.Round(down.Seconds, 9), down.From, down.To));
        var up = Drv2605.Effect(117)[0];                        // Ramp Up Short Sharp 2, 0 to 50 %
        Assert.Equal((Math.Round(40 * Drv2605.TickSeconds, 9), 0.0, 0.5), (Math.Round(up.Seconds, 9), up.From, up.To));
        Assert.Equal(0.1, Drv2605.Effect(123)[0].From, 1e-9);   // Smooth Hum 5, 10 %
        Assert.Empty(Drv2605.Effect(124));
        for (int effect = 1; 123 >= effect; ++effect) Assert.True(0 < Drv2605.EffectSeconds(effect));
    }
}
