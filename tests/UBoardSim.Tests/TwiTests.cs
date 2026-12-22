// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/twi.spec.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

public class TwiTests
{
    private const long Freq16MHz = 16_000_000;

    // CPU registers
    private const int R17 = 17;
    private const int SREG = 95;

    // TWI registers
    private const int TWBR = 0xB8, TWSR = 0xB9, TWDR = 0xBB, TWCR = 0xBC;

    // Register bit names
    private const byte TWIE = 1;
    private const byte TWEN = 4;
    private const byte TWWC = 8;
    private const byte TWSTO = 0x10;
    private const byte TWSTA = 0x20;
    private const byte TWEA = 0x40;
    private const byte TWINT = 0x80;

    /// <summary>Records each bus action, like the vitest spies, without completing it.</summary>
    private sealed class RecordingHandler : ITwiEventHandler
    {
        public readonly List<string> Calls = [];

        public void Start(bool repeated) => Calls.Add($"start({repeated})");

        public void Stop() => Calls.Add("stop");

        public void ConnectToSlave(byte address, bool write) => Calls.Add($"connect(0x{address:X2},{write})");

        public void WriteByte(byte value) => Calls.Add($"write(0x{value:X2})");

        public void ReadByte(bool ack) => Calls.Add($"read({ack})");
    }

    /// <summary>Like RecordingHandler, but passes each action on to another handler.</summary>
    private sealed class SpyHandler(ITwiEventHandler inner) : ITwiEventHandler
    {
        public readonly List<string> Calls = [];

        public void Start(bool repeated)
        {
            Calls.Add($"start({repeated})");
            inner.Start(repeated);
        }

        public void Stop()
        {
            Calls.Add("stop");
            inner.Stop();
        }

        public void ConnectToSlave(byte address, bool write)
        {
            Calls.Add($"connect(0x{address:X2},{write})");
            inner.ConnectToSlave(address, write);
        }

        public void WriteByte(byte value)
        {
            Calls.Add($"write(0x{value:X2})");
            inner.WriteByte(value);
        }

        public void ReadByte(bool ack)
        {
            Calls.Add($"read({ack})");
            inner.ReadByte(ack);
        }
    }

    private static (AvrCpu Cpu, AvrTwi Twi) Create()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        return (cpu, new AvrTwi(cpu, AvrTwiConfigs.Twi, Freq16MHz));
    }

    [Fact(DisplayName = "TWI: should correctly calculate the sclFrequency from TWBR")]
    public void SclFrequency()
    {
        var (cpu, twi) = Create();
        cpu.WriteData(TWBR, 0x48);
        cpu.WriteData(TWSR, 0); // prescaler: 1
        Assert.Equal(100000, twi.SclFrequency);
    }

    [Fact(DisplayName = "TWI: should take the prescaler into consideration when calculating sclFrequency")]
    public void SclFrequencyWithPrescaler()
    {
        var (cpu, twi) = Create();
        cpu.WriteData(TWBR, 0x03);
        cpu.WriteData(TWSR, 0x01); // prescaler: 4
        Assert.Equal(400000, twi.SclFrequency);
    }

    [Fact(DisplayName = "TWI: should trigger data an interrupt if TWINT is set")]
    public void InterruptOnTwint()
    {
        var (cpu, twi) = Create();
        cpu.WriteData(TWCR, TWIE);
        cpu.Data[SREG] = 0x80; // SREG: I-------
        twi.CompleteStart(); // This will set the TWINT flag
        cpu.Tick();
        Assert.Equal(0x30, cpu.PC); // 2-wire Serial Interface Vector
        Assert.Equal(4, cpu.Cycles); // avr8js: 2; the datasheet's interrupt response time is 4 cycles
        // avr8js clears TWINT here; the datasheet: TWINT "is not automatically cleared by hardware when executing the
        // interrupt routine". The program clears it by writing 1.
        Assert.Equal(TWINT, cpu.Data[TWCR] & TWINT);
    }

    [Fact(DisplayName = "TWI Master mode: should call the startEvent handler when TWSTA bit is written 1")]
    public void StartEvent()
    {
        var (cpu, twi) = Create();
        var spy = new SpyHandler(twi.EventHandler);
        twi.EventHandler = spy;
        cpu.WriteData(TWCR, TWINT | TWSTA | TWEN);
        ++cpu.Cycles;
        cpu.Tick();
        Assert.Equal(["start(False)"], spy.Calls);
    }

    [Fact(DisplayName = "TWI Master mode: should connect successfully in case of repeated start (issue #91)")]
    public void RepeatedStart()
    {
        var (cpu, twi) = Create();
        var spy = new SpyHandler(twi.EventHandler);
        twi.EventHandler = spy;

        // Start condition
        cpu.WriteData(TWCR, TWINT | TWSTA | TWEN);
        ++cpu.Cycles;
        cpu.Tick();

        // Repeated start
        cpu.WriteData(TWCR, TWINT | TWSTA | TWEN);
        ++cpu.Cycles;
        cpu.Tick();
        Assert.Equal("start(True)", spy.Calls[^1]);

        // Now try to connect...
        cpu.WriteData(TWDR, 0x80); // Address 0x40, write mode
        cpu.WriteData(TWCR, TWINT | TWEN);
        ++cpu.Cycles;
        cpu.Tick();
        Assert.Equal("connect(0x40,True)", spy.Calls[^1]);
    }

    // The avr8js programs waited for TWINT after the STOP condition. The datasheet says TWINT is not set after a
    // STOP; a program waits for TWSTO to clear instead, so these programs do.
    private static readonly string StopAndFinish = """
            ; Transmit STOP condition
            ldi r16, TWINT
            sbr r16, TWEN
            sbr r16, TWSTO
            sts TWCR, r16

            ; Wait for TWSTO to clear. This indicates that the STOP condition has been sent
            call wait_for_twsto

            ; Check value of TWI Status Register. The masked value should be 0xf8 once done
            lds r16, TWSR
            andi r16, 0xf8
            cpi r16, 0xf8
            brne error

            ; Indicate success by loading 0x42 into r17
            ldi r17, 0x42

            loop:
            jmp loop

            ; Busy-waits for the TWINT flag to be set
            wait_for_twint:
            lds r16, TWCR
            andi r16, TWINT
            breq wait_for_twint
            ret

            ; Busy-waits for the TWSTO flag to clear
            wait_for_twsto:
            lds r16, TWCR
            andi r16, TWSTO
            brne wait_for_twsto
            ret

            ; In case of an error, toggle a breakpoint
            error:
            break
        """;

    [Fact(DisplayName = "TWI Master mode: should successfully transmit a byte to a slave")]
    public void TransmitByte()
    {
        // Based on the master transmitter example in the datasheet section "Using the TWI".
        var (program, _, _, _) = TestUtilities.AsmProgram($"""
            ; register addresses
            _REPLACE TWSR, {TWSR}
            _REPLACE TWDR, {TWDR}
            _REPLACE TWCR, {TWCR}

            ; TWCR bits
            _REPLACE TWEN, {TWEN}
            _REPLACE TWSTO, {TWSTO}
            _REPLACE TWSTA, {TWSTA}
            _REPLACE TWINT, {TWINT}

            ; TWSR states
            _REPLACE START, 0x8         ; TWI start
            _REPLACE MT_SLA_ACK, 0x18   ; Slave Adresss ACK has been received
            _REPLACE MT_DATA_ACK, 0x28  ; Data ACK has been received

            ; Send start condition
            ldi r16, TWEN
            sbr r16, TWSTA
            sbr r16, TWINT
            sts TWCR, r16

            ; Wait for TWINT Flag set. This indicates that the START condition has been transmitted
            call wait_for_twint

            ; Check value of TWI Status Register. Mask prescaler bits. If status different from START go to ERROR
            lds r16, TWSR
            andi r16, 0xf8
            cpi r16, START
            brne error

            ; Load SLA_W into TWDR Register. Clear TWINT bit in TWCR to start transmission of address
            ; 0x44 = Address 0x22, write mode (R/W bit clear)
            _REPLACE SLA_W, 0x44
            ldi r16, SLA_W
            sts TWDR, r16
            ldi r16, TWINT
            sbr r16, TWEN
            sts TWCR, r16

            ; Wait for TWINT Flag set. This indicates that the SLA+W has been transmitted, and ACK/NACK has been received.
            call wait_for_twint

            ; Check value of TWI Status Register. Mask prescaler bits. If status different from MT_SLA_ACK go to ERROR
            lds r16, TWSR
            andi r16, 0xf8
            cpi r16, MT_SLA_ACK
            brne error

            ; Load DATA into TWDR Register. Clear TWINT bit in TWCR to start transmission of data
            _replace DATA, 0x55
            ldi r16, DATA
            sts TWDR, r16
            ldi r16, TWINT
            sbr r16, TWEN
            sts TWCR, r16

            ; Wait for TWINT Flag set. This indicates that the DATA has been transmitted, and ACK/NACK has been received
            call wait_for_twint

            ; Check value of TWI Status Register. Mask prescaler bits. If status different from MT_DATA_ACK go to ERROR
            lds r16, TWSR
            andi r16, 0xf8
            cpi r16, MT_DATA_ACK
            brne error
            {StopAndFinish}
            """);
        var cpu = new AvrCpu(program, new AvrDataSpace());
        var twi = new AvrTwi(cpu, AvrTwiConfigs.Twi, Freq16MHz);
        var runner = new TestProgramRunner(cpu);
        var handler = new RecordingHandler();
        twi.EventHandler = handler;

        // Step 1: wait for start condition
        runner.RunInstructions(4);
        Assert.Equal(["start(False)"], handler.Calls);

        runner.RunInstructions(16);
        twi.CompleteStart();

        // Step 2: wait for slave connect in write mode
        runner.RunInstructions(16);
        Assert.Equal("connect(0x22,True)", handler.Calls[^1]);

        runner.RunInstructions(16);
        twi.CompleteConnect(true);

        // Step 3: wait for first data byte
        runner.RunInstructions(16);
        Assert.Equal("write(0x55)", handler.Calls[^1]);

        runner.RunInstructions(16);
        twi.CompleteWrite(true);

        // Step 4: wait for stop condition
        runner.RunInstructions(16);
        Assert.Equal("stop", handler.Calls[^1]);

        runner.RunInstructions(16);
        twi.CompleteStop();

        // Step 5: wait for the assembly code to indicate success by settings r17 to 0x42
        runner.RunInstructions(16);
        Assert.Equal(0x42, cpu.Data[R17]);
    }

    [Fact(DisplayName = "TWI Master mode: should successfully receive a byte from a slave")]
    public void ReceiveByte()
    {
        var (program, _, _, _) = TestUtilities.AsmProgram($"""
            ; register addresses
            _REPLACE TWSR, {TWSR}
            _REPLACE TWDR, {TWDR}
            _REPLACE TWCR, {TWCR}

            ; TWCR bits
            _REPLACE TWEN, {TWEN}
            _REPLACE TWSTO, {TWSTO}
            _REPLACE TWSTA, {TWSTA}
            _REPLACE TWEA, {TWEA}
            _REPLACE TWINT, {TWINT}

            ; TWSR states
            _REPLACE START, 0x8         ; TWI start
            _REPLACE MT_SLAR_ACK, 0x40  ; Slave Adresss ACK has been received
            _REPLACE MT_DATA_RECV, 0x50 ; Data has been received
            _REPLACE MT_DATA_RECV_NACK, 0x58 ; Data has been received, NACK has been returned

            ; Send start condition
            ldi r16, TWEN
            sbr r16, TWSTA
            sbr r16, TWINT
            sts TWCR, r16

            ; Wait for TWINT Flag set. This indicates that the START condition has been transmitted
            call wait_for_twint

            ; Check value of TWI Status Register. Mask prescaler bits. If status different from START go to ERROR
            lds r16, TWSR
            andi r16, 0xf8
            ldi r18, START
            cpse r16, r18
            jmp error   ; only jump if r16 != r18 (START)

            ; Load SLA_R into TWDR Register. Clear TWINT bit in TWCR to start transmission of address
            ; 0xa1 = Address 0x50, read mode (R/W bit set)
            _REPLACE SLA_R, 0xa1
            ldi r16, SLA_R
            sts TWDR, r16
            ldi r16, TWINT
            sbr r16, TWEN
            sts TWCR, r16

            ; Wait for TWINT Flag set. This indicates that the SLA+W has been transmitted, and ACK/NACK has been received.
            call wait_for_twint

            ; Check value of TWI Status Register. Mask prescaler bits. If status different from MT_SLA_ACK go to ERROR
            lds r16, TWSR
            andi r16, 0xf8
            cpi r16, MT_SLAR_ACK
            brne error

            ; Clear TWINT bit in TWCR to receive the next byte, set TWEA to send ACK
            ldi r16, TWINT
            sbr r16, TWEA
            sbr r16, TWEN
            sts TWCR, r16

            ; Wait for TWINT Flag set. This indicates that the DATA has been received, and ACK has been transmitted
            call wait_for_twint

            ; Check value of TWI Status Register. Mask prescaler bits. If status different from MT_DATA_RECV go to ERROR
            lds r16, TWSR
            andi r16, 0xf8
            cpi r16, MT_DATA_RECV
            brne error

            ; Validate that we recieved the desired data - first byte should be 0x66
            lds r16, TWDR
            cpi r16, 0x66
            brne error

            ; Clear TWINT bit in TWCR to receive the next byte, this time we don't ACK
            ldi r16, TWINT
            sbr r16, TWEN
            sts TWCR, r16

            ; Wait for TWINT Flag set. This indicates that the DATA has been received, and NACK has been transmitted
            call wait_for_twint

            ; Check value of TWI Status Register. Mask prescaler bits. If status different from MT_DATA_RECV_NACK go to ERROR
            lds r16, TWSR
            andi r16, 0xf8
            cpi r16, MT_DATA_RECV_NACK
            brne error

            ; Validate that we recieved the desired data - second byte should be 0x77
            lds r16, TWDR
            cpi r16, 0x77
            brne error
            {StopAndFinish}
            """);
        var cpu = new AvrCpu(program, new AvrDataSpace());
        var twi = new AvrTwi(cpu, AvrTwiConfigs.Twi, Freq16MHz);
        var runner = new TestProgramRunner(cpu);
        var handler = new RecordingHandler();
        twi.EventHandler = handler;

        // Step 1: wait for start condition
        runner.RunInstructions(4);
        Assert.Equal(["start(False)"], handler.Calls);

        runner.RunInstructions(16);
        twi.CompleteStart();

        // Step 2: wait for slave connect in read mode
        runner.RunInstructions(16);
        Assert.Equal("connect(0x50,False)", handler.Calls[^1]);

        runner.RunInstructions(16);
        twi.CompleteConnect(true);

        // Step 3: send the first byte to the master, expect ack
        runner.RunInstructions(16);
        Assert.Equal("read(True)", handler.Calls[^1]);

        runner.RunInstructions(16);
        twi.CompleteRead(0x66);

        // Step 4: send the second byte to the master, expect nack
        runner.RunInstructions(16);
        Assert.Equal("read(False)", handler.Calls[^1]);

        runner.RunInstructions(16);
        twi.CompleteRead(0x77);

        // Step 5: wait for stop condition
        runner.RunInstructions(24);
        Assert.Equal("stop", handler.Calls[^1]);

        runner.RunInstructions(16);
        twi.CompleteStop();

        // Step 6: wait for the assembly code to indicate success by settings r17 to 0x42
        runner.RunInstructions(16);
        Assert.Equal(0x42, cpu.Data[R17]);
    }

    // Tests of the datasheet behavior where uBoardSim differs from avr8js.

    [Fact(DisplayName = "TWI (datasheet): after reset the status is 0xF8 with TWINT clear")]
    public void ResetState()
    {
        var (cpu, _) = Create();
        Assert.Equal(0xF8, cpu.Data[TWSR]);
        Assert.Equal(0, cpu.Data[TWCR] & TWINT);
    }

    [Fact(DisplayName = "TWI (datasheet): TWINT is not set after a STOP condition, and TWSTO clears")]
    public void NoTwintAfterStop()
    {
        var (cpu, twi) = Create();
        cpu.WriteData(TWCR, TWINT | TWSTA | TWEN);
        ++cpu.Cycles;
        cpu.Tick(); // the default handler completes the START
        Assert.Equal(TWINT, cpu.Data[TWCR] & TWINT);
        cpu.WriteData(TWCR, TWINT | TWSTO | TWEN);
        ++cpu.Cycles;
        cpu.Tick(); // and the STOP
        Assert.Equal(0, cpu.Data[TWCR] & (TWINT | TWSTO));
        Assert.Equal(AvrTwi.StatusIdle, twi.Status);
    }

    [Fact(DisplayName = "TWI (datasheet): writing 0 to TWINT leaves it set")]
    public void TwintWriteZeroKeeps()
    {
        var (cpu, twi) = Create();
        twi.CompleteStart();
        cpu.WriteData(TWCR, TWEN | TWEA);
        Assert.Equal(TWINT, cpu.Data[TWCR] & TWINT);
    }

    [Fact(DisplayName = "TWI (datasheet): the TWSR status bits are read only")]
    public void StatusReadOnly()
    {
        var (cpu, twi) = Create();
        twi.CompleteStart();
        cpu.WriteData(TWSR, 0x03);
        Assert.Equal(AvrTwi.StatusStart | 0x03, cpu.Data[TWSR]);
    }

    [Fact(DisplayName = "TWI (datasheet): writing TWDR while TWINT is clear sets TWWC and is ignored")]
    public void WriteCollision()
    {
        var (cpu, twi) = Create();
        twi.EventHandler = new RecordingHandler();
        cpu.WriteData(TWCR, TWINT | TWSTA | TWEN);
        ++cpu.Cycles;
        cpu.Tick(); // START in progress: TWINT clear
        cpu.WriteData(TWDR, 0x44);
        Assert.Equal(TWWC, cpu.Data[TWCR] & TWWC);
        Assert.Equal(0xFF, cpu.Data[TWDR]); // the reset value

        twi.CompleteStart();
        cpu.WriteData(TWDR, 0x44);
        Assert.Equal(0, cpu.Data[TWCR] & TWWC);
        Assert.Equal(0x44, cpu.Data[TWDR]);
    }
}
