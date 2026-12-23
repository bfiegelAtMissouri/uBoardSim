// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The LCD and camera controller (LCD_CAM; ESP-IDF soc/esp32s3/include/soc/lcd_cam_reg.h), moving its data through the
/// GDMA channels bound to it (trigger 5; see <see cref="Esp32S3Bus"/>).
/// <list type="bullet">
/// <item>LCD in i80 mode: LCD_START runs a transaction at once: the command phase (LCD_CMD_VAL, one or two bus
/// cycles), then the data phase from DMA (LCD_DOUT_CYCLELEN + 1 bus cycles, or up to the DMA's EOF with
/// LCD_ALWAYS_OUT_EN), reported through <see cref="Transaction"/>, and LCD_TRANS_DONE is raised.</item>
/// <item>LCD in RGB mode (LCD_RGB_MODE_EN): frames of LCD_HA_WIDTH + 1 by LCD_VA_HEIGHT + 1 pixels (one bus cycle a
/// pixel; 2 bytes with LCD_2BYTE_EN) are read from DMA each (LCD_HT_WIDTH + 1) (LCD_VT_HEIGHT + 1) pixel clocks and
/// reported through <see cref="FrameSent"/>, raising LCD_VSYNC; one frame, or frames until stopped with
/// LCD_NEXT_FRAME_EN.</item>
/// <item>Camera: while CAM_START is set, <see cref="ReceiveCameraFrame"/> writes a frame's bytes to DMA, with an EOF
/// at the end of the frame (CAM_VS_EOF_EN) or every CAM_REC_DATA_BYTELEN + 1 bytes, and raises CAM_VSYNC.</item>
/// </list>
/// The pixel clock is the source (CLK_SEL 1 the 40 MHz crystal, 2 240 MHz, 3 160 MHz) over CLKM_DIV_NUM +
/// CLKM_DIV_B / CLKM_DIV_A, over LCD_CLKCNT_N + 1 unless LCD_CLK_EQU_SYSCLK. The YUV and RGB converters, the delay
/// modes, and the line interrupt are not modeled.
/// </summary>
public sealed class LcdCam : EspDevice
{
    const uint LcdClock = 0x00, CamControl = 0x04, CamControl1 = 0x08, LcdUser = 0x14, LcdMisc = 0x18, LcdRgbYuv = 0x10, LcdControl = 0x1C;
    const uint LcdControl1 = 0x20, LcdCommand = 0x28, IntEna = 0x64, IntRaw = 0x68, IntSt = 0x6C, IntClr = 0x70, Date = 0xFC;

    public const uint LcdVsync = 1, LcdTransDone = 2, CamVsync = 4;

    readonly RegRam registers = new();
    uint interruptRaw;
    double ticksToFrame;
    bool rgbRunning;

    /// <summary>Takes up to the given number of bytes from the LCD's GDMA OUT channel, stopping at an EOF when the
    /// argument is negative (its absolute value is then the limit).</summary>
    public Func<int, byte[]>? PullDma { get; set; }

    /// <summary>Hands camera bytes to the GDMA IN channel, with the EOF interval in bytes (0: at the end).</summary>
    public Action<byte[], int>? PushDma { get; set; }

    /// <summary>An i80 transaction: the command (null without a command phase) and the data bytes.</summary>
    public Action<uint?, byte[]>? Transaction { get; set; }

    /// <summary>An RGB frame: its bytes, width, and height in pixels.</summary>
    public Action<byte[], int, int>? FrameSent { get; set; }

    public override ClockDomain? Clock => ClockDomain.Apb;

    protected override void Clear()
    {
        registers.ModuleReset();
        interruptRaw = 0;
        rgbRunning = false;
    }

    public override ulong InterruptSources => 0 != (interruptRaw & registers.Read(IntEna)) ? 1ul : 0ul;

    /// <summary>Pixel clocks a second.</summary>
    public double PixelClock
    {
        get
        {
            uint clock = registers.Read(LcdClock);
            if (0 == (clock & (1u << 31))) return 0;
            double source = ((clock >> 29) & 3) switch { 1 => 40_000_000, 2 => 240_000_000, 3 => 160_000_000, _ => 0 };
            uint integer = (clock >> 9) & 0xFF, b = (clock >> 17) & 0x3F, a = (clock >> 23) & 0x3F;
            double divider = (0 == integer ? 256 : integer) + (0 == a ? 0 : (double)b / a);
            double lcd = source / divider;
            return 0 != (clock & (1u << 6)) ? lcd : lcd / ((clock & 0x3F) + 1);
        }
    }

    bool RgbMode => 0 != (registers.Read(LcdControl) & (1u << 31));

    int Width => (int)((registers.Read(LcdControl1) >> 8) & 0xFFF) + 1;

    int Height => (int)((registers.Read(LcdControl) >> 11) & 0x3FF) + 1;

    int BytesPerCycle => 0 != (registers.Read(LcdUser) & (1u << 23)) ? 2 : 1;

    double FrameTicks
    {
        get
        {
            double total = (((registers.Read(LcdControl1) >> 20) & 0xFFF) + 1.0) * (((registers.Read(LcdControl) >> 21) & 0x3FF) + 1);
            return 0 < PixelClock ? total / PixelClock * 80_000_000 : double.PositiveInfinity;
        }
    }

    public override ulong? NextDeadline => rgbRunning ? (ulong)Math.Max(1, Math.Ceiling(ticksToFrame)) : null;

    public override uint Read(uint offset) => offset switch
    {
        IntRaw => interruptRaw,
        IntSt => interruptRaw & registers.Read(IntEna),
        Date => 0x0200_3020,
        // START stays set while an RGB stream runs; UPDATE completes at once.
        LcdUser => (registers.Read(LcdUser) & ~(1u << 20 | 1u << 27)) | (rgbRunning ? 1u << 27 : 0),
        _ => registers.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case IntClr: interruptRaw &= ~value; break;
            case LcdUser:
                registers.Write(offset, value & ~(1u << 28));
                if (0 != (value & (1u << 28))) rgbRunning = false;   // LCD_RESET
                if (0 != (value & (1u << 27))) Start();
                else if (RgbMode) rgbRunning = false;
                break;
            case LcdRgbYuv: registers.Write(offset, value & 0xFFF0_0000); break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    void Start()
    {
        if (RgbMode)
        {
            rgbRunning = true;
            ticksToFrame = FrameTicks;
            return;
        }
        uint user = registers.Read(LcdUser);
        uint? command = null;
        if (0 != (user & (1u << 26)))
        {
            uint value = registers.Read(LcdCommand);
            // Two command cycles send the low half, then the high half, of LCD_CMD_VALUE.
            command = 0 != (user & (1u << 31)) ? value : value & (2 == BytesPerCycle ? 0xFFFFu : 0xFFu);
        }
        byte[] data = [];
        if (0 != (user & (1u << 24)))
        {
            bool always = 0 != (user & (1u << 13));
            int bytes = (int)((user & 0x1FFF) + 1) * BytesPerCycle;
            data = PullDma?.Invoke(always ? -(1 << 24) : bytes) ?? [];
        }
        registers.Write(LcdUser, user & ~(1u << 27));
        Transaction?.Invoke(command, data);
        interruptRaw |= LcdTransDone;
    }

    public override void Tick(ulong ticks)
    {
        if (!rgbRunning) return;
        ticksToFrame -= ticks;
        while (rgbRunning && 0 >= ticksToFrame)
        {
            int width = Width, height = Height;
            byte[] frame = PullDma?.Invoke(width * height * BytesPerCycle) ?? [];
            FrameSent?.Invoke(frame, width, height);
            interruptRaw |= LcdVsync;
            if (0 == (registers.Read(LcdMisc) & (1u << 25))) rgbRunning = false;   // LCD_NEXT_FRAME_EN
            ticksToFrame += FrameTicks;
        }
    }

    /// <summary>A frame from a camera on the data pins: written to DMA if CAM_START is set. Returns whether it was
    /// taken.</summary>
    public bool ReceiveCameraFrame(byte[] frame)
    {
        uint control1 = registers.Read(CamControl1);
        if (0 == (control1 & (1u << 29))) return false;
        bool eofAtFrame = 0 != (registers.Read(CamControl) & (1u << 8));
        PushDma?.Invoke(frame, eofAtFrame ? 0 : (int)(control1 & 0xFFFF) + 1);
        interruptRaw |= CamVsync;
        return true;
    }
}
