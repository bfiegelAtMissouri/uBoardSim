// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The camera's half: at each edge of CAM_PCLK it takes the data lines while DE is high (with CAM_VH_DE_MODE_EN, HSYNC too). A frame begins
/// where VSYNC rises, and the next rise ends it with CAM_VSYNC and, with CAM_VS_EOF_EN, the DMA's EOF; without that bit an EOF comes every
/// CAM_REC_DATA_BYTELEN + 1 bytes.
/// </summary>
public sealed partial class LcdCam
{
    // The clocks that the settings take to reach the camera's clock, that a frame's first VSYNC takes to begin the capture, and the bytes
    // that go to memory at once.
    const int SettleClocks = 5, BeginClocks = 2, BurstBytes = 8;

    bool cameraClock, frameSyncBefore, lineBefore, capturing, cameraFull;
    int cameraClocks, beginning, frameSyncClocks, lines, sinceEof;
    bool enableLine, syncLine;
    uint dataLines;
    readonly List<byte> taken = [];
    ColorConverter? cameraConverter;

    /// <summary>Hands camera bytes to the GDMA IN channel, with an EOF after them if the argument is true. Returns false when the channel
    /// had no descriptor for them.</summary>
    public Func<byte[], bool, bool>? PushDma { get; set; }

    void StopCamera()
    {
        capturing = cameraFull = false;
        taken.Clear();
    }

    void StartCamera()
    {
        StopCamera();
        cameraClocks = beginning = frameSyncClocks = lines = sinceEof = 0;
        frameSyncBefore = true; // a level from before the start is no edge
        lineBefore = false;
        cameraClock = Input(CameraClockInput);
        BeginConversion();
    }

    void BeginConversion()
    {
        uint setting = registers.Read(CamRgbYuv);
        cameraConverter = ColorConverter.Enabled(setting) ? new ColorConverter(setting, 0 != (setting & 1u << 21)) : null;
    }

    bool Input(uint signal) => pins?.InputSignal(signal, false) ?? false;

    /// <summary>A pin's level has changed. CAM_PCLK takes VSYNC and counts where it rises; the data, DE, and HSYNC are taken there too, or
    /// where it falls with CAM_CLK_INV.</summary>
    internal void PinChanged()
    {
        if (!Has(CamControl1, 29) || cameraFull) return;
        bool level = Input(CameraClockInput);
        if (level == cameraClock) return;
        cameraClock = level;
        if (level != Has(CamControl1, 22)) TakeLines();
        if (level) Sample();
    }

    void TakeLines()
    {
        (enableLine, syncLine, dataLines) = (Input(CameraEnableInput), Input(CameraLineInput), 0);
        for (int bit = 0; 16 > bit; ++bit)
            if (Input(FirstSignal + FirstData + (uint)bit)) dataLines |= 1u << bit;
    }

    void Sample()
    {
        bool settled = SettleClocks < ++cameraClocks;
        // On the chip bit 25, which the header names CAM_DE_INV, inverts VSYNC, and bit 27, CAM_VSYNC_INV, inverts DE.
        bool frameSync = Input(CameraFrameInput) ^ (settled && Has(CamControl1, 25));
        frameSyncClocks = frameSync ? frameSyncClocks + 1 : 0;
        if (Has(CamControl1, 23)) frameSync = Math.Max(2, Field(CamControl, 1, 3)) <= frameSyncClocks;
        bool begins = frameSync && !frameSyncBefore && settled;
        frameSyncBefore = frameSync;
        if (begins) FrameBegins();
        bool enable = enableLine ^ Has(CamControl1, 27), line = enable;
        if (Has(CamControl1, 28))
        {
            line = syncLine ^ Has(CamControl1, 26);
            enable &= line;
        }
        if (capturing && 0 < beginning) --beginning;
        else if (capturing && enable) TakeData();
        if (capturing && lineBefore && !line) LineEnds();
        lineBefore = line;
    }

    void FrameBegins()
    {
        if (capturing) FrameEnds();
        else beginning = BeginClocks;
        capturing = !cameraFull;
        lines = 0;
        BeginConversion();
    }

    void FrameEnds()
    {
        interruptRaw |= CamVsync;
        if (Has(CamControl, 8)) Push(true);
    }

    void LineEnds()
    {
        if (!Has(CamControl, 7) || ++lines <= Field(CamControl1, 16, 6)) return;
        lines = 0;
        interruptRaw |= CamLine;
        Push(true);
    }

    void TakeData()
    {
        bool wide = Has(CamControl1, 24);
        uint low = dataLines & 0xFF, high = dataLines >> 8;
        if (Has(CamControl, 5)) (low, high) = (high, low);
        uint value = wide ? high << 8 | low : low;
        if (Has(CamControl, 6)) value = Reversed(value, wide ? 16 : 8);
        TakeBytes(wide ? [(byte)value, (byte)(value >> 8)] : [(byte)value]);
    }

    void TakeBytes(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> converted = null == cameraConverter ? bytes : cameraConverter.Convert(bytes);
        bool byLength = !Has(CamControl, 8);
        foreach (byte value in converted)
        {
            taken.Add(value);
            if (byLength && Field(CamControl1, 0, 16) < ++sinceEof) Push(true);
            else if (BurstBytes <= taken.Count) Push(false);
        }
    }

    void Push(bool endOfFrame)
    {
        if (endOfFrame) sinceEof = 0;
        bool written = PushDma?.Invoke(taken.ToArray(), endOfFrame) ?? true;
        taken.Clear();
        // CAM_STOP_EN: the camera stops when its data finds no room.
        if (!written && Has(CamControl, 0)) (capturing, cameraFull) = (false, true);
    }

    /// <summary>A whole frame from a camera, as its bytes on the data pins: written to DMA if CAM_START is set. Returns whether it was
    /// taken.</summary>
    public bool ReceiveCameraFrame(byte[] frame)
    {
        if (!Has(CamControl1, 29) || cameraFull) return false;
        BeginConversion();
        TakeBytes(frame);
        FrameEnds();
        return true;
    }
}
