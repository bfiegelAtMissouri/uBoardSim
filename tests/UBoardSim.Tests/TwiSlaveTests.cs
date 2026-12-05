// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// The TWI's slave modes and arbitration on the Uno (SDA A4, SCL A5), with the <see cref="I2cMaster"/> part as the
/// bus master. Reference: ATmega328P datasheet section "TWI - 2-wire Serial Interface" (slave receiver and slave
/// transmitter modes, the status code tables, TWAR and TWAMR, and multi-master arbitration).
/// </summary>
public class TwiSlaveTests
{
    /// <summary>An Uno with pull-up resistors on SDA and SCL, as an I2C module wired to it would have (the Uno has
    /// none).</summary>
    private static ArduinoUno NewUno()
    {
        var uno = new ArduinoUno();
        uno.I2cBus!.PullUpResistors = true;
        return uno;
    }

    private const int Log = 0x0100, TransmitTable = 0x0200, DelayCount = 0x0280, TwcrTable = 0x0300;
    private const byte Continue = 0xC4; // TWINT | TWEA | TWEN
    private const byte LastOrNack = 0x84; // TWINT | TWEN: TWEA clear

    /// <summary>
    /// A slave that logs each TWSR status and TWDR at 0x0100, loads TWDR from 0x0200 in the slave transmitter mode,
    /// waits the count at 0x0280 (in units of about 3 cycles), and writes TWCR from the table at 0x0300.
    /// </summary>
    private static string SlaveProgram(byte twar, byte twamr = 0) => $"""
              ldi r16, {twar}
              sts 0xBA, r16       ; TWAR
              ldi r16, {twamr}
              sts 0xBD, r16       ; TWAMR
              ldi r26, 0x00
              ldi r27, 0x01       ; X: the log
              ldi r28, 0x00
              ldi r29, 0x02       ; Y: the bytes to send
              ldi r30, 0x00
              ldi r31, 0x03       ; Z: the TWCR values
              ldi r16, 0x44       ; TWEA | TWEN
              sts 0xBC, r16
        wait:
              lds r16, 0xBC
              sbrs r16, 7         ; TWINT
              rjmp wait
              lds r17, 0xB9       ; TWSR
              andi r17, 0xF8
              st X+, r17
              lds r18, 0xBB       ; TWDR
              st X+, r18
              cpi r17, 0xA8
              breq load
              cpi r17, 0xB0
              breq load
              cpi r17, 0xB8
              breq load
              rjmp delay_start
        load:
              ld r18, Y+
              sts 0xBB, r18
        delay_start:
              lds r24, 0x0280
        delay:
              tst r24
              breq resume
              dec r24
              rjmp delay
        resume:
              ld r19, Z+
              sts 0xBC, r19
              rjmp wait
        """;

    private static (ArduinoUno Uno, I2cMaster Master) Start(string program, byte[]? transmit = null,
        byte[]? twcr = null, byte delay = 0)
    {
        var uno = NewUno();
        var result = AvrAssembler.Assemble(program);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        for (int index = 0; 64 > index; ++index)
        {
            uno.Cpu.Data[TwcrTable + index] = null != twcr && index < twcr.Length ? twcr[index] : Continue;
            uno.Cpu.Data[TransmitTable + index] = null != transmit && index < transmit.Length ? transmit[index] : (byte)0;
        }
        uno.Cpu.Data[DelayCount] = delay;
        IBoard board = uno;
        var master = new I2cMaster(board, board.Pin("A4"), board.Pin("A5"));
        uno.RunCycles(200);
        return (uno, master);
    }

    /// <summary>The (status, TWDR) pairs the slave logged.</summary>
    private static List<(byte Status, byte Data)> Logged(ArduinoUno uno)
    {
        int end = uno.Cpu.Data[26] | (uno.Cpu.Data[27] << 8);
        var entries = new List<(byte, byte)>();
        for (int address = Log; end > address; address += 2)
        {
            entries.Add((uno.Cpu.Data[address], uno.Cpu.Data[address + 1]));
        }
        return entries;
    }

    private static void RunUntilIdle(ArduinoUno uno, I2cMaster master, double maxMilliseconds = 20)
    {
        for (int step = 0; maxMilliseconds * 10 > step && master.Busy; ++step)
        {
            uno.RunMilliseconds(0.1);
        }
        Assert.False(master.Busy);
        uno.RunMilliseconds(0.1);
    }

    [Fact(DisplayName = "TWI slave receiver: SLA+W, two bytes, and STOP give 0x60, 0x80, 0x80, 0xA0, and every byte is acknowledged")]
    public void SlaveReceiver()
    {
        var (uno, master) = Start(SlaveProgram(0x44)); // own address 0x22
        IReadOnlyList<bool>? acks = null;
        master.Write(0x22, [0x11, 0xEE], result => acks = result);
        RunUntilIdle(uno, master);
        Assert.Equal([true, true, true], acks);
        var log = Logged(uno);
        Assert.Equal([0x60, 0x80, 0x80, 0xA0], log.Select(entry => entry.Status));
        Assert.Equal(0x11, log[1].Data);
        Assert.Equal(0xEE, log[2].Data);
    }

    [Fact(DisplayName = "TWI slave receiver: with TWEA clear, the next byte gets NOT ACK (0x88), and the TWI is no longer addressed")]
    public void SlaveReceiverNack()
    {
        var (uno, master) = Start(SlaveProgram(0x44), twcr: [Continue, LastOrNack, Continue]);
        IReadOnlyList<bool>? acks = null;
        master.Write(0x22, [0x01, 0x02, 0x03], result => acks = result);
        RunUntilIdle(uno, master);
        Assert.Equal([true, true, false], acks);
        Assert.Equal([0x60, 0x80, 0x88], Logged(uno).Select(entry => entry.Status));
    }

    [Fact(DisplayName = "TWI slave: another address is not acknowledged, and TWINT stays clear")]
    public void OtherAddress()
    {
        var (uno, master) = Start(SlaveProgram(0x44));
        IReadOnlyList<bool>? acks = null;
        master.Write(0x23, [0x55], result => acks = result);
        RunUntilIdle(uno, master);
        Assert.Equal([false], acks);
        Assert.Empty(Logged(uno));
    }

    [Fact(DisplayName = "TWI slave: TWAMR masks address bits, and with TWEA clear the own address is not recognized")]
    public void AddressMask()
    {
        var (uno, master) = Start(SlaveProgram(0x44, 0x02)); // the mask ignores address bit 0
        IReadOnlyList<bool>? acks = null;
        master.Write(0x23, [0x55], result => acks = result);
        RunUntilIdle(uno, master);
        Assert.Equal([true, true], acks);
        Assert.Equal(0x60, Logged(uno)[0].Status);

        var (unoNoAck, masterNoAck) = Start(SlaveProgram(0x44).Replace("ldi r16, 0x44       ; TWEA | TWEN", "ldi r16, 0x04       ; TWEN"));
        masterNoAck.Write(0x22, [0x55], result => acks = result);
        RunUntilIdle(unoNoAck, masterNoAck);
        Assert.Equal([false], acks);
    }

    [Fact(DisplayName = "TWI slave: with TWGCE set, the general call gives 0x70 and 0x90; without it, no acknowledge")]
    public void GeneralCall()
    {
        var (uno, master) = Start(SlaveProgram(0x45)); // own address 0x22, TWGCE
        IReadOnlyList<bool>? acks = null;
        master.Write(0x00, [0x06], result => acks = result);
        RunUntilIdle(uno, master);
        Assert.Equal([true, true], acks);
        Assert.Equal([0x70, 0x90, 0xA0], Logged(uno).Select(entry => entry.Status));

        var (unoOff, masterOff) = Start(SlaveProgram(0x44));
        masterOff.Write(0x00, [0x06], result => acks = result);
        RunUntilIdle(unoOff, masterOff);
        Assert.Equal([false], acks);
    }

    [Fact(DisplayName = "TWI slave transmitter: SLA+R gives 0xA8, then 0xB8 for each acknowledged byte and 0xC0 for the master's NOT ACK")]
    public void SlaveTransmitter()
    {
        var (uno, master) = Start(SlaveProgram(0x44), transmit: [0xA1, 0xB2, 0xC3]);
        byte[]? bytes = null;
        master.Read(0x22, 3, result => bytes = result);
        RunUntilIdle(uno, master);
        Assert.Equal([0xA1, 0xB2, 0xC3], bytes);
        Assert.Equal([0xA8, 0xB8, 0xB8, 0xC0], Logged(uno).Select(entry => entry.Status));
    }

    [Fact(DisplayName = "TWI slave transmitter: a byte sent with TWEA clear is the last (0xC8), and further bytes read as 1s")]
    public void SlaveTransmitterLastByte()
    {
        var (uno, master) = Start(SlaveProgram(0x44), transmit: [0x12, 0x34], twcr: [Continue, LastOrNack, Continue]);
        byte[]? bytes = null;
        master.Read(0x22, 3, result => bytes = result);
        RunUntilIdle(uno, master);
        Assert.Equal([0x12, 0x34, 0xFF], bytes);
        Assert.Equal([0xA8, 0xB8, 0xC8], Logged(uno).Select(entry => entry.Status));
    }

    [Fact(DisplayName = "TWI slave: while TWINT is set, the TWI holds SCL low, and the master waits for it")]
    public void ClockStretching()
    {
        var (fast, fastMaster) = Start(SlaveProgram(0x44));
        fastMaster.Write(0x22, [0x11, 0x22]);
        long fastStart = fast.Cpu.Cycles;
        RunUntilIdle(fast, fastMaster);
        long fastCycles = fast.Cpu.Cycles - fastStart;

        var (slow, slowMaster) = Start(SlaveProgram(0x44), delay: 250); // about 750 cycles before TWINT is cleared
        IReadOnlyList<bool>? acks = null;
        slowMaster.Write(0x22, [0x11, 0x22], result => acks = result);
        long slowStart = slow.Cpu.Cycles;
        RunUntilIdle(slow, slowMaster);
        long slowCycles = slow.Cpu.Cycles - slowStart;
        Assert.Equal([true, true, true], acks);
        Assert.Equal(0x22, Logged(slow)[2].Data);
        Assert.True(slowCycles > fastCycles + 2 * 700, $"{slowCycles} cycles against {fastCycles}");
    }

    [Fact(DisplayName = "TWI slave: an address match wakes the CPU from power-down, and SCL is held low through the start-up")]
    public void WakesFromPowerDown()
    {
        var (uno, master) = Start($"""
              rjmp start
              .org 0x60           ; the TWI vector, word address 0x30
              rjmp twi
        start:
              ldi r16, 0x44
              sts 0xBA, r16       ; TWAR: own address 0x22
              ldi r16, 0x45       ; TWEA | TWEN | TWIE
              sts 0xBC, r16
              ldi r16, 0x05
              out 0x33, r16       ; SMCR: power-down, SE
              clr r20
              sei
        sleep_loop:
              sleep
              rjmp sleep_loop
        twi:
              lds r17, 0xB9
              andi r17, 0xF8
              inc r20
              mov r21, r17
              ldi r16, 0xC5       ; TWINT | TWEA | TWEN | TWIE
              sts 0xBC, r16
              reti
        """);
        Assert.True(uno.Cpu.Sleeping);
        IReadOnlyList<bool>? acks = null;
        master.Write(0x22, [0x42], result => acks = result);
        RunUntilIdle(uno, master);
        uno.RunMilliseconds(2); // each wake-up from power-down takes 16K CK
        Assert.Equal([true, true], acks);
        Assert.Equal(3, uno.Cpu.Data[20]); // 0x60, 0x80, and 0xA0
        Assert.Equal(0xA0, uno.Cpu.Data[21]);
    }

    /// <summary>
    /// Another master on the bus while the TWI is master: it drives SDA with the bits of <paramref name="address"/>
    /// (and W), on the TWI's clock, from the TWI's START until the acknowledge bit.
    /// </summary>
    private static void OtherMaster(ArduinoUno uno, byte address, bool read = false)
    {
        IBoard board = uno;
        var sda = board.Pin("A4");
        var scl = board.Pin("A5");
        int falling = -1;
        byte sent = (byte)((address << 1) | (read ? 1 : 0));
        bool sclHigh = true;
        sda.DriveChanged += pin =>
        {
            if (PinDrive.Low == pin.Drive && sclHigh && -1 == falling)
            {
                falling = 0; // the TWI's START
                sda.Apply(false);
            }
        };
        scl.DriveChanged += pin =>
        {
            sclHigh = PinDrive.Low != pin.Drive;
            if (sclHigh || -1 == falling)
            {
                return;
            }
            if (8 > falling)
            {
                sda.Apply(0 != (sent & (0x80 >> falling)));
            }
            else
            {
                sda.Apply(true); // the acknowledge bit and after: released
            }
            ++falling;
        };
    }

    /// <summary>A master that sends SLA+W for address 0x30, and logs TWSR in r20 after the address byte.</summary>
    private static string MasterProgram(byte twar) => $"""
              ldi r16, {twar}
              sts 0xBA, r16       ; TWAR
              ldi r16, 72
              sts 0xB8, r16       ; TWBR: 100 kHz
              ldi r16, 0xE4       ; TWINT | TWEA | TWSTA | TWEN
              sts 0xBC, r16
        wait_start:
              lds r16, 0xBC
              sbrs r16, 7
              rjmp wait_start
              ldi r16, 0x60       ; SLA+W, address 0x30
              sts 0xBB, r16
              ldi r16, 0xC4       ; TWINT | TWEA | TWEN
              sts 0xBC, r16
        wait_address:
              lds r16, 0xBC
              sbrs r16, 7
              rjmp wait_address
              lds r20, 0xB9
              andi r20, 0xF8
        idle:
              rjmp idle
        """;

    [Fact(DisplayName = "TWI arbitration: a master that sends a 1 while the line is low loses (0x38) and releases the bus")]
    public void ArbitrationLost()
    {
        var uno = NewUno();
        var result = AvrAssembler.Assemble(MasterProgram(0x02)); // own address 0x01
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        OtherMaster(uno, 0x10); // 0x20 against the TWI's 0x60: the second bit differs
        uno.RunMilliseconds(1);
        Assert.Equal(0x38, uno.Cpu.Data[20]);
        IBoard board = uno;
        Assert.NotEqual(PinDrive.Low, board.Pin("A4").Drive);
        Assert.NotEqual(PinDrive.Low, board.Pin("A5").Drive);
    }

    [Fact(DisplayName = "TWI arbitration: a master that loses to a master addressing it becomes the slave receiver (0x68)")]
    public void ArbitrationLostToOwnAddress()
    {
        var uno = NewUno();
        var result = AvrAssembler.Assemble(MasterProgram(0x20)); // own address 0x10
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        OtherMaster(uno, 0x10);
        uno.RunMilliseconds(1);
        Assert.Equal(0x68, uno.Cpu.Data[20]);
        IBoard board = uno;
        Assert.Equal(PinDrive.Low, board.Pin("A5").Drive); // TWINT is set: SCL is held low
    }

    [Fact(DisplayName = "TWI: a START requested while another master uses the bus waits for its STOP")]
    public void StartWaitsForBusFree()
    {
        var uno = NewUno();
        var result = AvrAssembler.Assemble("""
              ldi r16, 72
              sts 0xB8, r16       ; TWBR: 100 kHz
              ldi r16, 0x04
              sts 0xBC, r16       ; TWEN
        wait_request:
              lds r16, 0x0280
              tst r16
              breq wait_request
              ldi r16, 0xA4       ; TWINT | TWSTA | TWEN
              sts 0xBC, r16
        wait_start:
              lds r16, 0xBC
              sbrs r16, 7
              rjmp wait_start
              lds r20, 0xB9
              andi r20, 0xF8
        idle:
              rjmp idle
        """);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        IBoard board = uno;
        var master = new I2cMaster(board, board.Pin("A4"), board.Pin("A5"));
        uno.RunCycles(100);
        long stopAt = -1;
        master.Write(0x50, [0x01, 0x02], _ => stopAt = uno.Cpu.Cycles);
        uno.RunMilliseconds(0.1); // the other master's transfer is under way
        uno.Cpu.Data[0x0280] = 1; // the program asks for a START now
        long startAt = -1;
        uno.Cpu.InterruptFlagRaised += interrupt =>
        {
            if (0xBC == interrupt.FlagRegister && -1 == startAt)
            {
                startAt = uno.Cpu.Cycles;
            }
        };
        RunUntilIdle(uno, master);
        uno.RunMilliseconds(0.5);
        Assert.Equal(0x08, uno.Cpu.Data[20]);
        Assert.True(startAt > stopAt, $"START at {startAt}, STOP at {stopAt}");
    }

    [Fact(DisplayName = "TWI (datasheet): taking the TWI interrupt does not clear TWINT")]
    public void InterruptKeepsTwint()
    {
        var (uno, master) = Start("""
              rjmp start
              .org 0x60           ; the TWI vector
              lds r20, 0xBC       ; TWCR, with TWINT still set
              clr r16
              sts 0xBC, r16       ; TWIE off: the handler runs once
              reti
        start:
              ldi r16, 0x44
              sts 0xBA, r16       ; TWAR: own address 0x22
              ldi r16, 0x45       ; TWEA | TWEN | TWIE
              sts 0xBC, r16
              sei
        idle:
              rjmp idle
        """);
        master.Write(0x22, [0x01]);
        uno.RunMilliseconds(1);
        Assert.Equal(0x80, uno.Cpu.Data[20] & 0x80);
    }

    [Fact(DisplayName = "TWI arbitration: a master that loses to a master reading from it becomes the slave transmitter (0xB0)")]
    public void ArbitrationLostToOwnSlar()
    {
        var uno = NewUno();
        var result = AvrAssembler.Assemble(MasterProgram(0x20)); // own address 0x10
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        OtherMaster(uno, 0x10, read: true);
        uno.RunMilliseconds(1);
        Assert.Equal(0xB0, uno.Cpu.Data[20]);
    }

    [Fact(DisplayName = "TWI slave: a START in the middle of a byte while addressed is a bus error (0x00)")]
    public void BusError()
    {
        var (uno, _) = Start(SlaveProgram(0x44));
        IBoard board = uno;
        var sda = board.Pin("A4");
        var scl = board.Pin("A5");
        void Clock(bool bit)
        {
            sda.Apply(bit);
            uno.RunCycles(40);
            scl.Apply(true);
            uno.RunCycles(40);
            scl.Apply(false);
        }
        sda.Apply(false); // START
        uno.RunCycles(40);
        scl.Apply(false);
        foreach (bool bit in new[] { false, true, false, false, false, true, false, false })
        {
            Clock(bit); // SLA+W for 0x22
        }
        Clock(true); // the acknowledge bit (the TWI drives SDA low)
        uno.RunCycles(400); // the program clears TWINT
        Clock(true);
        Clock(false); // two bits of a data byte
        sda.Apply(true);
        uno.RunCycles(40);
        scl.Apply(true);
        uno.RunCycles(40);
        sda.Apply(false); // a START in the high period of the third bit
        uno.RunCycles(400);
        var statuses = Logged(uno).Select(entry => entry.Status).ToList();
        Assert.Equal([0x60, 0x00], statuses);
    }
}
