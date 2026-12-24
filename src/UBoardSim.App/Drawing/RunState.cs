// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;

namespace UBoardSim.App.Drawing;

/// <summary>What the canvas draws from a running design: LEDs, digits, keys, screens, and net voltages.</summary>
public sealed class RunState(CircuitSimulation simulation)
{
    /// <summary>A screen's picture: its pixels (BGRA), how to paint them, and whether they need painting again.</summary>
    private sealed class Screen(int width, int height, Action<int[]> paint, bool everyRefresh)
    {
        public WriteableBitmap Image { get; } = new(new PixelSize(width, height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);

        public int[] Pixels { get; } = new int[width * height];

        public bool Stale { get; set; } = true;

        public bool EveryRefresh { get; } = everyRefresh;

        public void Update()
        {
            paint(Pixels);
            using var buffer = Image.Lock();
            for (int y = 0; height > y; ++y)
            {
                Marshal.Copy(Pixels, y * width, buffer.Address + y * buffer.RowBytes, width);
            }
            Stale = false;
        }
    }

    private readonly Dictionary<string, Screen?> screens = [];

    public CircuitSimulation Simulation { get; } = simulation;

    public double Volts(PinRef pin) => Simulation.Volts(pin);

    /// <summary>A pin's voltage for the status line.</summary>
    public string VoltsText(PinRef pin) => Simulation.IsUnknown(pin) ? "unknown voltage (see Messages)"
        : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Volts(pin):0.00} V");

    public Keypad? Keypad(string id) => Behavior<Keypad>(id);

    public PotentiometerState? Potentiometer(string id) => Behavior<PotentiometerState>(id);

    /// <summary>A pushbutton or keypad, whose contacts can bounce.</summary>
    public IBouncingPart? Bouncing(string id) => Behavior<IBouncingPart>(id);

    public PushbuttonState? Pushbutton(string id) => Behavior<PushbuttonState>(id);

    public LedState? Led(string id) => Behavior<LedState>(id);

    public SevenSegmentState? Digit(string id) => Behavior<SevenSegmentState>(id);

    /// <summary>A module's controls (switches, sliders, buttons), when it has them.</summary>
    public IPartControls? Controls(string id) => Behavior<IPartControls>(id);

    /// <summary>A part's behavior as <typeparamref name="T"/>, or null when it is not one.</summary>
    public T? Part<T>(string id) where T : class => Behavior<T>(id);

    /// <summary>The picture of a screen (a TFT, an OLED, or a character LCD) as the glass shows it, updated by
    /// <see cref="Refresh"/>; null for a part that is not one.</summary>
    public WriteableBitmap? ScreenImage(string id)
    {
        if (!screens.TryGetValue(id, out var screen))
        {
            screen = NewScreen(id);
            screens[id] = screen;
            screen?.Update();
        }
        return screen?.Image;
    }

    private Screen? NewScreen(string id)
    {
        if (Behavior<UBoardSim.Esp32.Boards.FeatherSession>(id) is { } feather)
        {
            // The backlight's PWM follows the run, so the picture is painted at every refresh.
            var board = feather.Board;
            int width = UBoardSim.Esp32.Boards.FeatherEsp32S3Tft.ScreenWidth;
            int height = UBoardSim.Esp32.Boards.FeatherEsp32S3Tft.ScreenHeight;
            return new Screen(width, height, pixels =>
            {
                double light = board.Backlight;
                for (int y = 0; height > y; ++y)
                {
                    for (int x = 0; width > x; ++x)
                    {
                        int color = board.GetScreenPixel(x, y);
                        int r = (int)((color >> 16 & 0xFF) * light), g = (int)((color >> 8 & 0xFF) * light);
                        int b = (int)((color & 0xFF) * light);
                        pixels[y * width + x] = unchecked((int)0xFF000000) | r << 16 | g << 8 | b;
                    }
                }
            }, true);
        }
        if (Behavior<St7789Display>(id) is { } tft)
        {
            var screen = new Screen(tft.Width, tft.Height, pixels =>
            {
                for (int y = 0; tft.Height > y; ++y)
                {
                    for (int x = 0; tft.Width > x; ++x)
                    {
                        pixels[y * tft.Width + x] = unchecked((int)0xFF000000) | tft.GetPixel(x, y);
                    }
                }
            }, false);
            tft.Changed += _ => screen.Stale = true;
            return screen;
        }
        if (Behavior<MonochromeOled>(id) is { } oled)
        {
            var screen = new Screen(oled.Width, oled.Height, pixels =>
            {
                for (int y = 0; oled.Height > y; ++y)
                {
                    for (int x = 0; oled.Width > x; ++x)
                    {
                        pixels[y * oled.Width + x] = oled.Pixel(x, y) ? OledLit : OledDark;
                    }
                }
            }, false);
            oled.Changed += () => screen.Stale = true;
            return screen;
        }
        if (Behavior<Ssd1680>(id) is { } epaper)
        {
            const int Width = Ssd1680.Width + 2, Height = Ssd1680.Height + 2;
            var screen = new Screen(Width, Height, pixels =>
            {
                for (int y = 0; Height > y; ++y)
                {
                    for (int x = 0; Width > x; ++x)
                    {
                        bool border = 0 == x || 0 == y || Width - 1 == x || Height - 1 == y;
                        pixels[y * Width + x] = PaperColors[(int)Math.Round((PaperColors.Length - 1) *
                            (border ? epaper.Glass.Border : epaper.Glass.Blackness(x - 1, y - 1)))];
                    }
                }
            }, false);
            epaper.Changed += () => screen.Stale = true;
            return screen;
        }
        if (Behavior<GlcdState>(id) is { } glcd)
        {
            // The backlight follows the run, so the picture is painted at every refresh.
            return new Screen(Pcd8544.Width, Pcd8544.Height, pixels =>
            {
                int background = glcd.Backlight ? unchecked((int)0xFFA8D8C0) : unchecked((int)0xFF8A9A80);
                for (int y = 0; Pcd8544.Height > y; ++y)
                {
                    for (int x = 0; Pcd8544.Width > x; ++x)
                    {
                        pixels[y * Pcd8544.Width + x] = glcd.Lcd.Pixel(x, y) ? unchecked((int)0xFF202818) : background;
                    }
                }
            }, true);
        }
        if (Behavior<CharacterLcdState>(id) is { } lcd)
        {
            // Each character is 5 x 8 dots with a dot's gap after it; the backlight and the blink follow the run, so
            // the picture is painted at every refresh.
            return new Screen(lcd.Lcd.Columns * 6 - 1, lcd.Lcd.Rows * 9 - 1, pixels => PaintLcd(lcd, pixels), true);
        }
        return null;
    }

    private static readonly int[] PaperColors = [.. Enumerable.Range(0, 256).Select(step => unchecked((int)PaperColor(step / 255.0)))];

    /// <summary>The color to draw an e-paper glass so black with: its reflectance, seen beside a white page of 75 %.</summary>
    public static uint PaperColor(double blackness)
    {
        const double PageLight = 0.75;
        double light = PageLight * ElectrophoreticPanel.Reflectance(blackness) / ElectrophoreticPanel.Reflectance(0);
        double coded = 0.0031308 >= light ? 12.92 * light : 1.055 * Math.Pow(light, 1 / 2.4) - 0.055; // sRGB
        uint level = (uint)Math.Round(255 * coded);
        return 0xFF000000 | level << 16 | level << 8 | level;
    }

    private const int OledLit = unchecked((int)0xFFE8F4FF), OledDark = unchecked((int)0xFF080810);

    private void PaintLcd(CharacterLcdState state, int[] pixels)
    {
        var lcd = state.Lcd;
        bool backlight = state.Backlight;
        int background = backlight ? unchecked((int)0xFF8EC63C) : unchecked((int)0xFF55702E);
        int dotOff = backlight ? unchecked((int)0xFF84BA38) : unchecked((int)0xFF506A2C);
        int dotOn = unchecked((int)0xFF1E2E10);
        int width = lcd.Columns * 6 - 1;
        Array.Fill(pixels, background);
        // The cursor blinks about twice a second (the controller's rate depends on its oscillator).
        bool blinkPhase = 0 == (int)(Simulation.Time * 2.5) % 2;
        var cursor = lcd.CursorPlace;
        Span<byte> glyph = stackalloc byte[8];
        for (int row = 0; lcd.Rows > row; ++row)
        {
            for (int column = 0; lcd.Columns > column; ++column)
            {
                lcd.Glyph(lcd.CharacterAt(row, column), glyph);
                bool here = cursor == (row, column);
                for (int dotRow = 0; 8 > dotRow; ++dotRow)
                {
                    for (int dot = 0; 5 > dot; ++dot)
                    {
                        bool on = lcd.DisplayOn && (0 != (glyph[dotRow] >> dot & 1) ||
                            (here && lcd.CursorOn && 7 == dotRow) || (here && lcd.BlinkOn && blinkPhase));
                        pixels[(row * 9 + dotRow) * width + column * 6 + dot] = on ? dotOn : dotOff;
                    }
                }
            }
        }
    }

    /// <summary>Paints the pictures of screens that changed since the last call.</summary>
    public void Refresh()
    {
        foreach (var screen in screens.Values)
        {
            if (null != screen && (screen.Stale || screen.EveryRefresh))
            {
                screen.Update();
            }
        }
    }

    private T? Behavior<T>(string id) where T : class
    {
        try
        {
            return Simulation.Part<T>(id);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
