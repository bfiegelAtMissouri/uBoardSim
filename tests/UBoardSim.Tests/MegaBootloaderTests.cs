// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Tests;

/// <summary>
/// The Arduino Mega 2560's STK500v2 boot loader (ArduinoCore-avr bootloaders/stk500v2/stk500boot_v2_mega2560.hex), with
/// the Mega's fuses (high 0xD8: BOOTRST programmed, a 4096-word boot loader section), and uploads through it with the
/// <see cref="Stk500v2Programmer"/> part. The boot loader is GPL software and is not part of this repository. The tests
/// take the HEX file from the environment variable UBOARDSIM_MEGA_BOOTLOADER_HEX if it is set. Otherwise they download it
/// on first use from the bfiegelAtMissouri fork of ArduinoCore-avr at a fixed commit, check its SHA-256 digest, and keep
/// it in a uBoardSim/test-files folder in the user's local application data. If the file cannot be had, the tests that
/// need it are skipped.
/// </summary>
public class MegaBootloaderTests
{
    private const string HexVariable = "UBOARDSIM_MEGA_BOOTLOADER_HEX";

    /// <summary>The boot loader as published in the fork of ArduinoCore-avr, at the commit of release 1.8.6.</summary>
    private static readonly FirmwareFile Bootloader = new(
        "stk500boot_v2_mega2560.hex",
        "the Arduino Mega 2560 STK500v2 boot loader",
        new Uri("https://raw.githubusercontent.com/bfiegelAtMissouri/ArduinoCore-avr/"
            + "42fa4a1ea1b1b11d1cc0a60298e529d37f9d14bd/bootloaders/stk500v2/stk500boot_v2_mega2560.hex"),
        null,
        "081bd53f385df747b03bdafe7e154c1f72589f490be8138f3c4cc5517c93253b");

    private static readonly Lazy<string?> BootloaderText = new(LoadBootloader);

    /// <summary>The HEX file's text from UBOARDSIM_MEGA_BOOTLOADER_HEX, the cache, or a download; null if none works.
    /// </summary>
    private static string? LoadBootloader()
    {
        string? path = Environment.GetEnvironmentVariable(HexVariable);
        if (null != path) return File.Exists(path) ? File.ReadAllText(path) : null;
        var store = new FirmwareStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uBoardSim", "test-files"), "");
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            return System.Text.Encoding.ASCII.GetString(store.GetAsync(Bootloader, client).GetAwaiter().GetResult());
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException
            or TaskCanceledException or IOException)
        {
            return null;
        }
    }

    /// <summary>A Mega with the boot loader in its boot loader section and the Mega's fuses, powered on.</summary>
    private static ArduinoMega2560 Start()
    {
        string? text = BootloaderText.Value;
        Assert.SkipUnless(null != text, $"The boot loader could not be downloaded and {HexVariable} is not set.");
        var mega = new ArduinoMega2560(fuses: AvrFuses.Atmega2560 with { High = 0xD8 });
        mega.LoadHex(text!);
        mega.PowerOn();
        return mega;
    }

    private static byte[] Assemble(string source)
    {
        var result = AvrAssembler.Assemble(source, ArduinoMega2560.FlashBytes);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        return result.ToBinary();
    }

    /// <summary>A program that sets r20 to 0x5A and r21 to its last word, past the first two 256-byte pages.</summary>
    private static readonly string MarkerProgram = """
              jmp start
              .org 0x200
        start:
              ldi r20, 0x5A
              ldi r30, lo8(last)
              ldi r31, hi8(last)
              lpm r21, Z
        done:
              rjmp done
              .org 0x2FE
        last:
              .byte 0xA5, 0x00
        """;

    [Fact(DisplayName = "Mega boot loader: with no upload, it starts the program at address 0 after its time-out")]
    public void StartsProgramAfterTimeout()
    {
        var mega = Start();
        Assert.Equal(0x1F000, mega.Cpu.PC);
        mega.LoadProgram(Assemble(MarkerProgram));
        double startedAt = -1;
        for (int step = 0; 300 > step && 0 > startedAt; ++step)
        {
            mega.RunMilliseconds(10);
            if (0x5A == mega.Cpu.Data[20])
            {
                startedAt = mega.TimeSeconds;
            }
        }
        // The boot loader waits for a byte on the serial line for about a second (its time-out counts loop passes).
        Assert.InRange(startedAt, 0.5, 1.5);
        Assert.Equal(0xA5, mega.Cpu.Data[21]);
    }

    [Fact(DisplayName = "Mega boot loader: an upload signs on, reads 1E 98 01, writes and verifies the pages, and starts the program")]
    public void Upload()
    {
        var mega = Start();
        IBoard board = mega;
        byte[] image = Assemble(MarkerProgram);
        var programmer = new Stk500v2Programmer(board, board.Pin("D1"), board.Pin("D0"), mega.PressReset);
        programmer.Upload(image);
        for (int step = 0; 300 > step && !programmer.Finished; ++step)
        {
            mega.RunMilliseconds(10);
        }
        Assert.True(programmer.Finished);
        Assert.Null(programmer.Error);
        Assert.Equal([0x1E, 0x98, 0x01], programmer.Signature);
        for (int index = 0; image.Length > index; index += 2)
        {
            Assert.Equal(image[index] | (image[index + 1] << 8), mega.Cpu.ProgramMemory[index / 2]);
        }
        mega.RunMilliseconds(150);
        Assert.Equal(0x5A, mega.Cpu.Data[20]); // started after CMD_LEAVE_PROGMODE_ISP
        Assert.Equal(0xA5, mega.Cpu.Data[21]);
    }

    [Fact(DisplayName = "Mega boot loader: after a watchdog reset its EICALL (EIND = 1) reaches word 0x10000, so the program restarts only after the time-out")]
    public void WatchdogReset()
    {
        // The boot loader checks MCUSR.WDRF to start the program at once after a watchdog reset (its fix for issue
        // 181), with EICALL to the address in Z, 0. Its startup code sets EIND to 1 (the boot loader section is above
        // 128 KB), so EICALL goes to word 0x10000: erased flash, through which the CPU runs into the boot loader section
        // again. MCUSR is 0 by then, so the boot loader waits for its time-out, and the program starts after it.
        var mega = Start();
        // The program counts its starts at 0x1000 in SRAM (which a reset keeps) and lets the watchdog reset the chip
        // after 16 ms.
        mega.LoadProgram(Assemble("""
              jmp start
              .org 0x200
        start:
              lds r16, 0x1000
              inc r16
              sts 0x1000, r16
              ldi r16, 0x18       ; WDCE | WDE
              sts 0x60, r16
              ldi r16, 0x08       ; WDE, 16 ms
              sts 0x60, r16
        done:
              rjmp done
        """));
        while (0 == mega.Cpu.Data[0x1000] && 2.0 > mega.TimeSeconds)
        {
            mega.Step();
        }
        Assert.Equal(1, mega.Cpu.Data[0x1000]);
        bool reachedUpperFlash = false;
        while (!reachedUpperFlash && 3.0 > mega.TimeSeconds)
        {
            mega.Step();
            reachedUpperFlash = 0x10000 <= mega.Cpu.PC && 0x1F000 > mega.Cpu.PC;
        }
        Assert.True(reachedUpperFlash);
        mega.RunMilliseconds(100);
        Assert.Equal(1, mega.Cpu.Data[0x1000]); // not restarted 16 ms after the reset
        mega.RunMilliseconds(1000);
        Assert.Equal(2, mega.Cpu.Data[0x1000]); // restarted after the boot loader's time-out
    }

    [Fact(DisplayName = "Mega boot loader: an upload above 64 KB uses the extended address; the page at 0x10000 is written")]
    public void UploadAbove64Kilobytes()
    {
        var mega = Start();
        IBoard board = mega;
        byte[] program = Assemble(MarkerProgram);
        var image = Enumerable.Repeat((byte)0xFF, 0x10100).ToArray();
        program.CopyTo(image, 0);
        for (int index = 0; 0x100 > index; ++index)
        {
            image[0x10000 + index] = (byte)index;
        }
        var programmer = new Stk500v2Programmer(board, board.Pin("D1"), board.Pin("D0"), mega.PressReset);
        programmer.Upload(image);
        for (int step = 0; 2000 > step && !programmer.Finished; ++step)
        {
            mega.RunMilliseconds(10);
        }
        Assert.Null(programmer.Error);
        Assert.Equal(0x0100, mega.Cpu.ProgramMemory[0x8000]); // bytes 0x10000 and 0x10001: 0x00, 0x01
        Assert.Equal(0xFFFE, mega.Cpu.ProgramMemory[0x807F]);
    }

    [Fact(DisplayName = "Mega boot loader: with BLB02:01 forbidding SPM writes to the application section, verification fails")]
    public void VerificationFailsWithLockedApplication()
    {
        string? text = BootloaderText.Value;
        Assert.SkipUnless(null != text, $"The boot loader could not be downloaded and {HexVariable} is not set.");
        var mega = new ArduinoMega2560(fuses: AvrFuses.Atmega2560 with { High = 0xD8, Lock = 0xFB });
        mega.LoadHex(text!);
        mega.PowerOn();
        IBoard board = mega;
        var programmer = new Stk500v2Programmer(board, board.Pin("D1"), board.Pin("D0"), mega.PressReset);
        programmer.Upload(Assemble(MarkerProgram));
        for (int step = 0; 300 > step && !programmer.Finished; ++step)
        {
            mega.RunMilliseconds(10);
        }
        Assert.Equal("verification failed at byte address 0x0", programmer.Error);
    }

    [Fact(DisplayName = "STK500v2 programmer: without a boot loader, the upload fails with no answer to the sign-on")]
    public void NoBootloader()
    {
        var mega = new ArduinoMega2560();
        IBoard board = mega;
        var programmer = new Stk500v2Programmer(board, board.Pin("D1"), board.Pin("D0"), mega.PressReset);
        programmer.Upload([0x00, 0x00]);
        mega.RunMilliseconds(1500);
        Assert.True(programmer.Finished);
        Assert.Equal("no answer to command 0x01", programmer.Error);
    }

    [Fact(DisplayName = "STK500v2 programmer: an answer with a wrong checksum fails the upload")]
    public void WrongChecksum()
    {
        // A program in place of a boot loader: after the 7 bytes of the sign-on message, it sends a sign-on answer
        // whose checksum is wrong.
        var mega = new ArduinoMega2560();
        mega.LoadProgram(Assemble("""
              jmp start
              .org 0x200
        start:
              ldi r16, 0x02
              sts 0xC0, r16       ; UCSR0A: U2X0
              ldi r16, 16
              sts 0xC4, r16       ; UBRR0L: 115200 baud (117,647)
              ldi r16, 0x18
              sts 0xC1, r16       ; UCSR0B: RXEN0, TXEN0
              ldi r17, 7
        receive:
              lds r16, 0xC0
              sbrs r16, 7         ; RXC0
              rjmp receive
              lds r16, 0xC6
              dec r17
              brne receive
              ldi r30, lo8(answer)
              ldi r31, hi8(answer)
              ldi r17, 9
        send:
              lds r16, 0xC0
              sbrs r16, 5         ; UDRE0
              rjmp send
              lpm r16, Z+
              sts 0xC6, r16
              dec r17
              brne send
        done:
              rjmp done
        answer:
              .byte 0x1B, 0x01, 0x00, 0x02, 0x0E, 0x01, 0x00, 0x00, 0x00
        """));
        IBoard board = mega;
        // The programmer's reset restarts the program, which then waits for the sign-on message.
        var programmer = new Stk500v2Programmer(board, board.Pin("D1"), board.Pin("D0"), mega.PressReset);
        programmer.Upload([0x00, 0x00]);
        mega.RunMilliseconds(300);
        Assert.True(programmer.Finished);
        Assert.Equal("a malformed answer", programmer.Error);
    }
}

