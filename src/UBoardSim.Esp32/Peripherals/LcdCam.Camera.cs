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
        if (level) Sample(Input(CameraFrameInput));
    }

    /// <summary>
    /// Clocks from a camera whose lines go to this chip alone, all at once: a camera's pixel clock is too fast to send each of its edges through a
    /// circuit. The lines reach the controller through the pins and the GPIO matrix as the edges would.
    /// </summary>
    /// <param name="lineOfPin">What each pin is wired to: the camera's data line 0 to 7, <see cref="FrameSyncLine"/>, <see cref="LineSyncLine"/>,
    /// or <see cref="PixelClockLine"/>, or -1.</param>
    /// <param name="data">The data lines at each clock.</param>
    /// <param name="idle">The clocks after them, or without any the clocks, with the data lines low.</param>
    public void TakeClocks(ReadOnlySpan<sbyte> lineOfPin, bool frameSync, bool lineSync, ReadOnlySpan<byte> data, int idle)
    {
        if (!Has(CamControl1, 29) || cameraFull || PixelClockLine != Follow(CameraClockInput, lineOfPin).Line) return;
        int steady = (frameSync ? 1 << FrameSyncLine : 0) | (lineSync ? 1 << LineSyncLine : 0);
        var frame = Follow(CameraFrameInput, lineOfPin);
        var enable = Follow(CameraEnableInput, lineOfPin);
        var line = Follow(CameraLineInput, lineOfPin);
        Span<(int Line, bool Flip)> bits = stackalloc (int, bool)[16];
        for (int bit = 0; 16 > bit; ++bit) bits[bit] = Follow(FirstSignal + FirstData + (uint)bit, lineOfPin);
        for (int clock = 0; data.Length + idle > clock && !cameraFull; ++clock)
        {
            int levels = steady | (data.Length > clock ? data[clock] : 0);
            (enableLine, syncLine, dataLines) = (Level(enable, levels), Level(line, levels), 0);
            for (int bit = 0; 16 > bit; ++bit)
                if (Level(bits[bit], levels)) dataLines |= 1u << bit;
            Sample(Level(frame, levels));
        }
    }

    /// <summary>The clocks after which a resting input has passed the filter and the beginning of a capture.</summary>
    const int RestingClocks = 16;

    sbyte[]? restingPins;
    bool restingFrameSync, restingLineSync;

    /// <summary>Tells the levels of a camera whose clock runs on without <see cref="TakeClocks"/>, between its lines, or with null that they
    /// change. Espressif's camera driver begins a capture between frames by inverting VSYNC in the matrix for 10 us.</summary>
    public void Rest(sbyte[]? lineOfPin, bool frameSync, bool lineSync)
    {
        if (null == lineOfPin) TakeRestingClocks();
        (restingPins, restingFrameSync, restingLineSync) = (lineOfPin, frameSync, lineSync);
    }

    void TakeRestingClocks()
    {
        if (null != restingPins) TakeClocks(restingPins, restingFrameSync, restingLineSync, [], RestingClocks);
    }

    public const sbyte FrameSyncLine = 8, LineSyncLine = 9, PixelClockLine = 10;

    static bool Level((int Line, bool Flip) source, int levels) => 0 <= source.Line && 0 != (levels & 1 << source.Line) != source.Flip ||
        0 > source.Line && source.Flip;

    /// <summary>The camera's line that an input signal follows, and whether the matrix inverts it; for another source -1 and its level.
    /// </summary>
    (int Line, bool Flip) Follow(uint signal, ReadOnlySpan<sbyte> lineOfPin)
    {
        int pin = pins?.SignalPin((int)signal) ?? -1;
        return 0 <= pin && lineOfPin.Length > pin && 0 <= lineOfPin[pin] && pins!.InputEnabled(pin)
            ? (lineOfPin[pin], pins.InputInverted((int)signal)) : (-1, Input(signal));
    }

    void TakeLines()
    {
        (enableLine, syncLine, dataLines) = (Input(CameraEnableInput), Input(CameraLineInput), 0);
        for (int bit = 0; 16 > bit; ++bit)
            if (Input(FirstSignal + FirstData + (uint)bit)) dataLines |= 1u << bit;
    }

    void Sample(bool frameLevel)
    {
        bool settled = SettleClocks < ++cameraClocks;
        // On the chip bit 25, which the header names CAM_DE_INV, inverts VSYNC, and bit 27, CAM_VSYNC_INV, inverts DE.
        bool frameSync = frameLevel ^ (settled && Has(CamControl1, 25));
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
