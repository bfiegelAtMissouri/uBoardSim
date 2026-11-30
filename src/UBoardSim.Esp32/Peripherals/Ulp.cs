// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The ultra-low-power coprocessors, which run from the 8 KB RTC slow memory on the RTC fast clock (17.5 MHz) while the
/// main cores sleep or run. RTC_CNTL_COCPU_CTRL COCPU_SEL picks one: 1 the finite state machine (ULP-FSM), 0 the RISC-V
/// core (ULP-RISC-V). The ULP timer (RTC_CNTL_ULP_CP_TIMER SLP_TIMER_EN) starts the coprocessor at once and again
/// ULP_CP_TIMER_SLP_CYCLE slow-clock cycles after each halt; the FSM starts at ULP_CP_PC_INIT, the RISC-V core at
/// address 0. Instruction times follow ESP-IDF's ULP instruction set guide for the FSM (2 to 4 cycles to execute
/// and 2 or 4 to fetch) and are fitted to measurements for RISC-V; the ADC, temperature sensor, and I2C
/// instructions take fixed times, not the hardware's.
/// <para>
/// The RISC-V core takes interrupts as ESP-IDF's ulp_riscv_vectors.S and ulp_riscv_interrupt_ops.h use them (the
/// PicoRV32 scheme): an unmasked pending interrupt saves the return address in q0 and the pending bits in q1, masks
/// further interrupts, and jumps to the vector at 0x10; getq, setq, retirq, maskirq, waitirq, and timer are the custom
/// instructions (opcode 0x0B, picked by funct7). Interrupt 1 is ECALL, EBREAK, or an illegal instruction, 2 a bad
/// memory access, and 31 the RTC peripherals (<see cref="PeripheralInterrupt"/>), a level that latches only outside a
/// handler. The core timer (the timer instruction) counts down cycles but raises no interrupt 0, as on a Feather
/// ESP32-S3 TFT. An exception whose interrupt is masked, or that comes inside a handler, traps instead. At each start
/// all interrupts are masked. Instruction times are approximate (see SimpleCycles).
/// </para>
/// </summary>
public sealed class Ulp
{
    public const double ClockHz = 17_500_000;

    /// <summary>The RTC slow memory the coprocessors run from.</summary>
    public byte[] Memory { get; set; } = new byte[0x2000];

    /// <summary>Reads a register of the RTC block (RTC_CNTL at 0x000, RTC_IO at 0x400, SENS at 0x800, RTC_I2C at
    /// 0xC00), by offset.</summary>
    public Func<uint, uint> ReadRegister { get; set; } = _ => 0;

    public Action<uint, uint> WriteRegister { get; set; } = (_, _) => { };

    /// <summary>The FSM's WAKE instruction.</summary>
    public Action? Wake { get; set; }

    /// <summary>The ADC code for a unit (0 or 1) and channel.</summary>
    public Func<int, int, uint> AdcCode { get; set; } = (_, _) => 0;

    /// <summary>The temperature sensor's code.</summary>
    public Func<uint> TemperatureCode { get; set; } = () => 0;

    /// <summary>The devices on the RTC I2C bus.</summary>
    public Func<IEnumerable<II2cDevice>> I2cDevices { get; set; } = () => [];

    /// <summary>The RISC-V core hit an exception (ECALL, EBREAK, or an illegal instruction or address) it could not
    /// take as an interrupt.</summary>
    public Action? Trap { get; set; }

    /// <summary>The RTC peripherals' interrupt line to the RISC-V core (interrupt 31), a level.</summary>
    public Func<bool> PeripheralInterrupt { get; set; } = () => false;

    // RISC-V interrupt numbers.
    public const uint InterruptTimer = 1u << 0, InterruptException = 1u << 1, InterruptBusError = 1u << 2,
        InterruptPeripheral = 1u << 31;
    const uint InterruptVector = 0x10;

    public bool Running { get; private set; }

    public bool RiscV { get; private set; }

    double owedCycles;
    public ulong Cycles { get; private set; }

    // FSM state.
    readonly ushort[] r = new ushort[4];
    uint pc;
    byte stage;
    bool zero, overflow;
    int storeOffset;
    bool storeHigh;

    // RISC-V state.
    readonly uint[] x = new uint[32];
    readonly uint[] q = new uint[4];
    uint interruptMask = ~0u, interruptPending, timer;
    bool inHandler;

    /// <summary>The RISC-V core's interrupts that are pending and not yet taken.</summary>
    public uint InterruptsPending => interruptPending;

    /// <summary>Starts the coprocessor: the FSM at <paramref name="entry"/> (in words), the RISC-V core at 0 with its
    /// registers cleared.</summary>
    public void Start(bool riscV, uint entry)
    {
        RiscV = riscV;
        Running = true;
        owedCycles = 0;
        if (riscV)
        {
            Array.Clear(x);
            Array.Clear(q);
            pc = 0;
            interruptMask = ~0u;
            interruptPending = 0;
            timer = 0;
            inHandler = false;
        }
        else pc = entry & 0x7FF;
    }

    public void Halt() => Running = false;

    /// <summary>Runs for <paramref name="cycles"/> RTC fast clock cycles.</summary>
    public void Run(double cycles)
    {
        owedCycles += cycles;
        int guard = 0;
        while (Running && 0 < owedCycles && 10_000_000 > ++guard)
        {
            int used = RiscV ? StepRiscV() : StepFsm();
            owedCycles -= used;
            Cycles += (ulong)used;
        }
        if (!Running) owedCycles = 0;
    }

    uint Word(uint wordAddress) => BitConverter.ToUInt32(Memory, (int)(wordAddress & 0x7FF) * 4);

    void SetWord(uint wordAddress, uint value) => BitConverter.TryWriteBytes(Memory.AsSpan((int)(wordAddress & 0x7FF) * 4), value);

    /// <summary>One ULP-FSM instruction; returns the cycles it took.</summary>
    int StepFsm()
    {
        uint instruction = Word(pc);
        uint here = pc;
        pc = (pc + 1) & 0x7FF;
        uint opcode = instruction >> 28;
        int dreg = (int)(instruction & 3), sreg = (int)((instruction >> 2) & 3), treg = (int)((instruction >> 4) & 3);
        switch (opcode)
        {
            case 1:
            {
                // REG_WR: register[high:low] = data.
                uint offset = RegisterOffset(instruction);
                int low = (int)((instruction >> 18) & 0x1F), high = (int)((instruction >> 23) & 0x1F);
                uint mask = high >= low ? (uint)((1ul << (high - low + 1)) - 1) << low : 0;
                uint value = ReadRegister(offset);
                WriteRegister(offset, (value & ~mask) | ((((instruction >> 10) & 0xFF) << low) & mask));
                return 12;
            }
            case 2:
            {
                // REG_RD: R0 = register[high:low].
                uint offset = RegisterOffset(instruction);
                int low = (int)((instruction >> 18) & 0x1F), high = (int)((instruction >> 23) & 0x1F);
                uint value = ReadRegister(offset) >> low;
                r[0] = (ushort)(high >= low ? value & (uint)((1ul << (high - low + 1)) - 1) : 0);
                return 12;
            }
            case 3: return I2c(instruction);
            case 4: return 6 + (int)(instruction & 0xFFFF);           // WAIT
            case 5:
            {
                // ADC: the unit in bit 6, the pad (channel + 1) in bits 2 to 5.
                int channel = (int)((instruction >> 2) & 0xF) - 1;
                r[dreg] = (ushort)AdcCode((int)((instruction >> 6) & 1), Math.Max(0, channel));
                return 6 + 1000;
            }
            case 6: return Store(instruction, here);
            case 7: return Alu(instruction, dreg, sreg, treg);
            case 8: return Branch(instruction, here);
            case 9:
                // END: WAKE (sub-opcode 0, bit 0 set) wakes the chip; SLEEP (sub-opcode 1) only selects a timer.
                if (0 == ((instruction >> 26) & 3) && 0 != (instruction & 1)) Wake?.Invoke();
                return 6;
            case 10:
                r[dreg] = (ushort)TemperatureCode();
                return 6 + (int)((instruction >> 2) & 0x3FFF);
            case 11:
                Running = false;
                return 6;
            case 13:
            {
                // LD: the low half-word, or the high with RD_UPPER (bit 27).
                uint address = r[sreg] + SignedOffset(instruction);
                uint word = Word(address);
                r[dreg] = (ushort)(0 != (instruction & (1u << 27)) ? word >> 16 : word);
                return 8;
            }
            default: return 6;
        }
    }

    /// <summary>The register's offset in the RTC block: PERIPH_SEL (0 RTC_CNTL, 1 RTC_IO, 2 SENS, 3 RTC_I2C) and the
    /// word address.</summary>
    static uint RegisterOffset(uint instruction) => ((instruction >> 8) & 3) * 0x400 + (instruction & 0xFF) * 4;

    /// <summary>The 11-bit signed word offset in bits 10 to 20.</summary>
    static uint SignedOffset(uint instruction) => (uint)((int)(instruction << 11) >> 21);

    int Store(uint instruction, uint here)
    {
        uint sub = (instruction >> 25) & 7;
        if (3 == sub)
        {
            // STO: the offset register.
            storeOffset = (int)SignedOffset(instruction);
            storeHigh = false;
            return 6;
        }
        int data = (int)(instruction & 3), addressRegister = (int)((instruction >> 2) & 3);
        uint label = (instruction >> 4) & 3, way = (instruction >> 7) & 3;
        bool upper = 0 != (instruction & (1u << 6));
        uint address;
        if (1 == sub)
        {
            address = (uint)(r[addressRegister] + storeOffset);
            if (0 != way) upper = storeHigh;
        }
        else address = r[addressRegister] + SignedOffset(instruction);
        ushort value = r[data];
        uint word = Word(address);
        if (0 == way) word = here << 21 | label << 16 | value;
        else
        {
            uint half = 1 == way ? label << 14 | (value & 0x3FFFu) : value;
            word = upper ? (word & 0xFFFF) | half << 16 : (word & 0xFFFF_0000) | half;
        }
        SetWord(address, word);
        if (1 == sub)
        {
            // STI32 moves on a word each time; STI after writing both halves.
            if (0 == way) ++storeOffset;
            else
            {
                if (storeHigh) ++storeOffset;
                storeHigh = !storeHigh;
            }
        }
        return 8;
    }

    int Alu(uint instruction, int dreg, int sreg, int treg)
    {
        uint sub = (instruction >> 26) & 3, select = (instruction >> 21) & 0xF;
        if (2 == sub)
        {
            byte immediate = (byte)((instruction >> 4) & 0xFF);
            stage = select switch { 0 => (byte)(stage + immediate), 1 => (byte)(stage - immediate), _ => 0 };
            return 6;
        }
        uint a = r[sreg];
        uint b = 0 == sub ? r[treg] : (instruction >> 4) & 0xFFFF;
        uint result = select switch
        {
            0 => a + b,
            1 => a - b,
            2 => a & b,
            3 => a | b,
            4 => b,
            5 => 16 > b ? a << (int)b : 0,
            6 => 16 > b ? a >> (int)b : 0,
            _ => r[dreg],
        };
        if (1 >= select) overflow = 0 != (result & 0xFFFF_0000);
        zero = 0 == (result & 0xFFFF);
        r[dreg] = (ushort)result;
        return 6;
    }

    int Branch(uint instruction, uint here)
    {
        uint sub = (instruction >> 26) & 3;
        if (1 == sub)
        {
            // JUMP: to an address in words, or in a register; when zero or on overflow if the type says.
            uint type = (instruction >> 22) & 7;
            bool taken = type switch { 0 => true, 1 => zero, 2 => overflow, _ => false };
            if (taken) pc = (0 != (instruction & (1u << 21)) ? r[instruction & 3] : (instruction >> 2) & 0x7FF) & 0x7FF;
            return 6;
        }
        uint immediate = instruction & 0xFFFF, compare = (instruction >> 16) & 3;
        int offset = (int)((instruction >> 18) & 0x7F) * (0 != (instruction & (1u << 25)) ? -1 : 1);
        bool jump = 0 == sub
            ? compare switch { 0 => r[0] < immediate, 1 => r[0] > immediate, 2 => r[0] == immediate, _ => false }
            : compare switch { 0 => stage < (immediate & 0xFF), 1 => stage >= (immediate & 0xFF), 2 => stage <= (immediate & 0xFF), _ => false };
        if (jump) pc = (uint)(here + offset) & 0x7FF;
        return 4;
    }

    /// <summary>The I2C instruction: SENS_I2C_SLAVE_ADDRn (n = I2C_SEL) names the device; a write sends the register
    /// address and the data shifted into bits high:low of the byte, a read puts bits high:low of the byte it reads in
    /// R0.</summary>
    int I2c(uint instruction)
    {
        int select = (int)((instruction >> 22) & 0xF);
        uint slaveRegister = ReadRegister(0x840 + (uint)(select / 2) * 4);
        byte address = (byte)((0 == select % 2 ? slaveRegister >> 11 : slaveRegister) & 0x7F);
        byte register = (byte)(instruction & 0xFF);
        int low = (int)((instruction >> 16) & 7), high = (int)((instruction >> 19) & 7);
        uint mask = (uint)((1 << (high - low + 1)) - 1) << low;
        var device = I2cDevices().FirstOrDefault(d => address == d.Address);
        bool write = 0 != (instruction & (1u << 27));
        if (null != device && device.Connect(false) && device.Write(register))
        {
            if (write) device.Write((byte)((((instruction >> 8) & 0xFF) << low) & mask));
            else
            {
                device.Stop();
                if (device.Connect(true)) r[0] = (ushort)((device.Read(false) & mask) >> low);
            }
        }
        device?.Stop();
        return 6 + 7000;
    }

    // ULP-RISC-V: RV32IMC. An access outside the RTC slow memory and the RTC registers, or not aligned to its size,
    // throws IndexOutOfRangeException (a bus error); an illegal instruction throws InvalidOperationException.

    /// <summary>
    /// The RTC register (an offset from 0x60008000) at a ULP-RISC-V address, or null. The core decodes the low 16 bits
    /// of the address, as ESP-IDF's RISCV_REG_CONV encodes them: 0x8000 and up are the registers, bits 13 and 14 pick
    /// the 1 KB block (RTC_CNTL, RTC_IO, SENS, RTC_I2C), and bits 0 to 9 the register in it. So SENS_SAR_COCPU_INT_ENA
    /// (0x600088EC) is at 0xC8EC, and 0x600088EC itself reaches RTC_CNTL's 0xEC, as on a Feather ESP32-S3 TFT.
    /// </summary>
    static uint? RegisterAt(uint address)
    {
        uint low = address & 0xFFFF;
        if (0x8000 > low) return null;
        return ((low >> 13) & 3) * 0x400 + (low & 0x3FF);
    }

    uint Load(uint address, int bytes)
    {
        if (0 != (address & (uint)(bytes - 1))) throw new IndexOutOfRangeException();
        if (0x2000 > address && 0x2000 >= address + (uint)bytes)
        {
            uint value = 0;
            for (int i = 0; bytes > i; ++i) value |= (uint)Memory[address + i] << (8 * i);
            return value;
        }
        if (RegisterAt(address) is uint register) return ReadRegister(register & ~3u) >> (int)(8 * (address & 3));
        throw new IndexOutOfRangeException();
    }

    void StoreBytes(uint address, uint value, int bytes)
    {
        if (0 != (address & (uint)(bytes - 1))) throw new IndexOutOfRangeException();
        if (0x2000 > address && 0x2000 >= address + (uint)bytes)
        {
            for (int i = 0; bytes > i; ++i) Memory[address + i] = (byte)(value >> (8 * i));
            return;
        }
        if (RegisterAt(address) is uint register)
        {
            uint offset = register & ~3u;
            if (4 == bytes) WriteRegister(offset, value);
            else
            {
                int shift = 8 * (int)(address & 3);
                uint mask = (2 == bytes ? 0xFFFFu : 0xFFu) << shift;
                WriteRegister(offset, (ReadRegister(offset) & ~mask) | ((value << shift) & mask));
            }
            return;
        }
        throw new IndexOutOfRangeException();
    }

    int StepRiscV()
    {
        // The peripheral line latches only outside a handler: a handler that clears its source before RETIRQ runs once
        // per event, and one that does not is entered again after RETIRQ (both measured on a Feather ESP32-S3 TFT).
        if (!inHandler && PeripheralInterrupt()) interruptPending |= InterruptPeripheral;
        uint taken = interruptPending & ~interruptMask;
        if (!inHandler && 0 != taken)
        {
            EnterInterrupt(pc, taken);
            return SimpleCycles;
        }
        stepCycles = SimpleCycles;
        uint length = 4;
        try
        {
            uint low = Load(pc, 2);
            if (3 == (low & 3))
            {
                Execute(low | Load(pc + 2, 2) << 16, 4);
            }
            else
            {
                length = 2;
                Execute(Expand((ushort)low), 2);
            }
        }
        catch (InvalidOperationException)
        {
            Fault(InterruptException, length);
        }
        catch (IndexOutOfRangeException)
        {
            Fault(InterruptBusError, length);
        }
        x[0] = 0;
        // The core timer counts down cycles; on a Feather ESP32-S3 TFT it reaching 0 raised no interrupt.
        timer = stepCycles >= timer ? 0 : timer - (uint)stepCycles;
        return stepCycles;
    }

    // Cycles an instruction takes, fitted to two measurements on a Feather ESP32-S3 TFT (a loop of two loads, a
    // store, an add, and a taken branch took about 41 cycles; the core timer showed about 14 cycles across two NOPs):
    // approximate, and not measured for multiplication and division, which take the simple time here.
    const int SimpleCycles = 4, MemoryCycles = 10, TakenBranchCycles = 7;
    int stepCycles;

    /// <summary>Saves the return address in q0 and the interrupts taken in q1, and jumps to the vector.</summary>
    void EnterInterrupt(uint returnAddress, uint taken)
    {
        q[0] = returnAddress;
        q[1] = taken;
        interruptPending &= ~taken;
        inHandler = true;
        pc = InterruptVector;
    }

    /// <summary>
    /// An exception at pc: taken as interrupt 1 (ECALL, EBREAK, an illegal instruction) or 2 (a bad memory access)
    /// with q0 the next instruction's address, its bit 0 set after a compressed instruction; or, masked or inside a
    /// handler, a trap that halts the core.
    /// </summary>
    void Fault(uint interrupt, uint length)
    {
        if (inHandler || 0 != (interruptMask & interrupt))
        {
            Running = false;
            Trap?.Invoke();
            return;
        }
        EnterInterrupt((pc + length) | (2 == length ? 1u : 0), interrupt);
    }

    static int SignExtend(uint value, int bits) => (int)(value << (32 - bits)) >> (32 - bits);

    void Execute(uint i, uint length)
    {
        uint opcode = i & 0x7F, rd = (i >> 7) & 0x1F, funct3 = (i >> 12) & 7, rs1 = (i >> 15) & 0x1F, rs2 = (i >> 20) & 0x1F;
        uint funct7 = i >> 25;
        int immI = (int)i >> 20;
        int immS = ((int)i >> 25 << 5) | (int)((i >> 7) & 0x1F);
        int immB = SignExtend((i >> 31) << 12 | ((i >> 7) & 1) << 11 | ((i >> 25) & 0x3F) << 5 | ((i >> 8) & 0xF) << 1, 13);
        int immJ = SignExtend((i >> 31) << 20 | ((i >> 12) & 0xFF) << 12 | ((i >> 20) & 1) << 11 | ((i >> 21) & 0x3FF) << 1, 21);
        uint a = x[rs1], b = x[rs2];
        uint next = pc + length;
        switch (opcode)
        {
            case 0x37: x[rd] = i & 0xFFFF_F000; break;
            case 0x17: x[rd] = pc + (i & 0xFFFF_F000); break;
            case 0x6F:
                stepCycles = TakenBranchCycles;
                x[rd] = next;
                next = pc + (uint)immJ;
                break;
            case 0x67:
                stepCycles = TakenBranchCycles;
                next = (a + (uint)immI) & ~1u;
                x[rd] = pc + length;
                break;
            case 0x63:
            {
                bool taken = funct3 switch
                {
                    0 => a == b, 1 => a != b, 4 => (int)a < (int)b, 5 => (int)a >= (int)b, 6 => a < b, 7 => a >= b,
                    _ => throw new InvalidOperationException(),
                };
                if (taken)
                {
                    next = pc + (uint)immB;
                    stepCycles = TakenBranchCycles;
                }
                break;
            }
            case 0x03:
            {
                stepCycles = MemoryCycles;
                uint address = a + (uint)immI;
                x[rd] = funct3 switch
                {
                    0 => (uint)(sbyte)Load(address, 1),
                    1 => (uint)(short)Load(address, 2),
                    2 => Load(address, 4),
                    4 => Load(address, 1) & 0xFF,
                    5 => Load(address, 2) & 0xFFFF,
                    _ => throw new InvalidOperationException(),
                };
                break;
            }
            case 0x23:
                stepCycles = MemoryCycles;
                StoreBytes(a + (uint)immS, b, funct3 switch { 0 => 1, 1 => 2, 2 => 4, _ => throw new InvalidOperationException() });
                break;
            case 0x13:
            {
                uint immediate = (uint)immI;
                int shift = (int)(rs2 & 0x1F);
                x[rd] = funct3 switch
                {
                    0 => a + immediate,
                    1 => a << shift,
                    2 => (int)a < immI ? 1u : 0,
                    3 => a < immediate ? 1u : 0,
                    4 => a ^ immediate,
                    5 => 0 != (funct7 & 0x20) ? (uint)((int)a >> shift) : a >> shift,
                    6 => a | immediate,
                    _ => a & immediate,
                };
                break;
            }
            case 0x33:
                x[rd] = 1 == funct7 ? MultiplyDivide(funct3, a, b) : funct3 switch
                {
                    0 => 0 != (funct7 & 0x20) ? a - b : a + b,
                    1 => a << (int)(b & 0x1F),
                    2 => (int)a < (int)b ? 1u : 0,
                    3 => a < b ? 1u : 0,
                    4 => a ^ b,
                    5 => 0 != (funct7 & 0x20) ? (uint)((int)a >> (int)(b & 0x1F)) : a >> (int)(b & 0x1F),
                    6 => a | b,
                    _ => a & b,
                };
                break;
            case 0x0F: break;                              // FENCE
            case 0x73:
                if (0 == funct3)
                {
                    // ECALL and EBREAK trap; WFI (0x10500073) waits as a NOP.
                    if (0x1050_0073 != i) throw new InvalidOperationException();
                    break;
                }
                // CSRs: only the cycle counters (cycle, mcycle, and their high halves) read; writes are ignored.
                uint csr = i >> 20;
                x[rd] = csr switch
                {
                    0xC00 or 0xB00 => (uint)Cycles,
                    0xC80 or 0xB80 => (uint)(Cycles >> 32),
                    _ => 0,
                };
                break;
            case 0x0B:
                switch (funct7)
                {
                    case 0: x[rd] = q[rs1 & 3]; break;                          // getq rd, qs
                    case 1: q[rd & 3] = a; break;                               // setq qd, rs
                    case 2:                                                     // retirq
                        next = q[0] & ~1u;
                        inHandler = false;
                        break;
                    case 3:                                                     // maskirq rd, rs
                        x[rd] = interruptMask;
                        interruptMask = a;
                        break;
                    case 4:                                                     // waitirq rd
                        if (0 == interruptPending) next = pc;
                        else x[rd] = interruptPending;
                        break;
                    case 5:                                                     // timer rd, rs
                        x[rd] = timer;
                        timer = a;
                        break;
                    default: throw new InvalidOperationException();
                }
                break;
            case 0x2B:
                // The custom-1 opcode: no operation.
                break;
            default: throw new InvalidOperationException();
        }
        pc = next;
    }

    static uint MultiplyDivide(uint funct3, uint a, uint b) => funct3 switch
    {
        0 => a * b,
        1 => (uint)((long)(int)a * (int)b >> 32),
        2 => (uint)((long)(int)a * b >> 32),
        3 => (uint)((ulong)a * b >> 32),
        4 => 0 == b ? uint.MaxValue : (int)a == int.MinValue && (int)b == -1 ? a : (uint)((int)a / (int)b),
        5 => 0 == b ? uint.MaxValue : a / b,
        6 => 0 == b ? a : (int)a == int.MinValue && (int)b == -1 ? 0 : (uint)((int)a % (int)b),
        _ => 0 == b ? a : a % b,
    };

    /// <summary>A compressed (RVC) instruction as its 32-bit equivalent.</summary>
    static uint Expand(ushort c)
    {
        uint op = c & 3u, funct3 = (uint)c >> 13;
        uint rdFull = ((uint)c >> 7) & 0x1F, rs2Full = ((uint)c >> 2) & 0x1F;
        uint rdPrime = 8 + (((uint)c >> 2) & 7), rs1Prime = 8 + (((uint)c >> 7) & 7);
        uint Bit(int n) => ((uint)c >> n) & 1;
        uint IType(int imm, uint rs1, uint f3, uint rd, uint opc) => (uint)imm << 20 | rs1 << 15 | f3 << 12 | rd << 7 | opc;
        uint SType(int imm, uint rs2, uint rs1, uint f3, uint opc) =>
            ((uint)imm >> 5 & 0x7F) << 25 | rs2 << 20 | rs1 << 15 | f3 << 12 | ((uint)imm & 0x1F) << 7 | opc;
        uint RType(uint f7, uint rs2, uint rs1, uint f3, uint rd, uint opc) => f7 << 25 | rs2 << 20 | rs1 << 15 | f3 << 12 | rd << 7 | opc;
        uint BType(int imm, uint rs2, uint rs1, uint f3) =>
            ((uint)imm >> 12 & 1) << 31 | ((uint)imm >> 5 & 0x3F) << 25 | rs2 << 20 | rs1 << 15 | f3 << 12
            | ((uint)imm >> 1 & 0xF) << 8 | ((uint)imm >> 11 & 1) << 7 | 0x63;
        uint JType(int imm, uint rd) =>
            ((uint)imm >> 20 & 1) << 31 | ((uint)imm >> 1 & 0x3FF) << 21 | ((uint)imm >> 11 & 1) << 20
            | ((uint)imm >> 12 & 0xFF) << 12 | rd << 7 | 0x6F;
        int Imm6() => SignExtend(Bit(12) << 5 | ((uint)c >> 2 & 0x1F), 6);
        int JumpOffset() => SignExtend(Bit(12) << 11 | Bit(8) << 10 | ((uint)c >> 9 & 3) << 8 | Bit(6) << 7 | Bit(7) << 6
            | Bit(2) << 5 | Bit(11) << 4 | ((uint)c >> 3 & 7) << 1, 12);
        switch (op)
        {
            case 0:
                switch (funct3)
                {
                    case 0:
                    {
                        uint imm = ((uint)c >> 7 & 0xF) << 6 | ((uint)c >> 11 & 3) << 4 | Bit(5) << 3 | Bit(6) << 2;
                        if (0 == imm) throw new InvalidOperationException();
                        return IType((int)imm, 2, 0, rdPrime, 0x13);        // C.ADDI4SPN
                    }
                    case 2: return IType((int)(Bit(5) << 6 | ((uint)c >> 10 & 7) << 3 | Bit(6) << 2), rs1Prime, 2, rdPrime, 0x03);
                    case 6: return SType((int)(Bit(5) << 6 | ((uint)c >> 10 & 7) << 3 | Bit(6) << 2), rdPrime, rs1Prime, 2, 0x23);
                }
                break;
            case 1:
                switch (funct3)
                {
                    case 0: return IType(Imm6(), rdFull, 0, rdFull, 0x13);   // C.ADDI (C.NOP)
                    case 1: return JType(JumpOffset(), 1);                   // C.JAL
                    case 2: return IType(Imm6(), 0, 0, rdFull, 0x13);        // C.LI
                    case 3:
                        if (2 == rdFull)
                        {
                            int imm = SignExtend(Bit(12) << 9 | Bit(4) << 8 | Bit(3) << 7 | Bit(5) << 6 | Bit(2) << 5 | Bit(6) << 4, 10);
                            return IType(imm, 2, 0, 2, 0x13);                 // C.ADDI16SP
                        }
                        return (uint)(Imm6() << 12) | rdFull << 7 | 0x37;    // C.LUI
                    case 4:
                    {
                        uint kind = (uint)c >> 10 & 3;
                        if (0 == kind) return RType(0, (uint)(Imm6() & 0x1F), rs1Prime, 5, rs1Prime, 0x13);      // C.SRLI
                        if (1 == kind) return RType(0x20, (uint)(Imm6() & 0x1F), rs1Prime, 5, rs1Prime, 0x13);   // C.SRAI
                        if (2 == kind) return IType(Imm6(), rs1Prime, 7, rs1Prime, 0x13);                         // C.ANDI
                        uint rs2 = 8 + ((uint)c >> 2 & 7);
                        return ((uint)c >> 5 & 3) switch
                        {
                            0 => RType(0x20, rs2, rs1Prime, 0, rs1Prime, 0x33),   // C.SUB
                            1 => RType(0, rs2, rs1Prime, 4, rs1Prime, 0x33),      // C.XOR
                            2 => RType(0, rs2, rs1Prime, 6, rs1Prime, 0x33),      // C.OR
                            _ => RType(0, rs2, rs1Prime, 7, rs1Prime, 0x33),      // C.AND
                        };
                    }
                    case 5: return JType(JumpOffset(), 0);                   // C.J
                    case 6:
                    case 7:
                    {
                        int offset = SignExtend(Bit(12) << 8 | ((uint)c >> 5 & 3) << 6 | Bit(2) << 5 | ((uint)c >> 10 & 3) << 3 | ((uint)c >> 3 & 3) << 1, 9);
                        return BType(offset, 0, rs1Prime, 6 == funct3 ? 0u : 1u);   // C.BEQZ, C.BNEZ
                    }
                }
                break;
            case 2:
                switch (funct3)
                {
                    case 0: return RType(0, (uint)(Imm6() & 0x1F), rdFull, 1, rdFull, 0x13);   // C.SLLI
                    case 2:
                        return IType((int)(Bit(12) << 5 | ((uint)c >> 4 & 7) << 2 | ((uint)c >> 2 & 3) << 6), 2, 2, rdFull, 0x03);  // C.LWSP
                    case 4:
                        if (0 == Bit(12))
                            return 0 == rs2Full ? IType(0, rdFull, 0, 0, 0x67) : RType(0, rs2Full, 0, 0, rdFull, 0x33);   // C.JR, C.MV
                        if (0 == rdFull && 0 == rs2Full) return 0x0010_0073;                                              // C.EBREAK
                        return 0 == rs2Full ? IType(0, rdFull, 0, 1, 0x67) : RType(0, rs2Full, rdFull, 0, rdFull, 0x33);  // C.JALR, C.ADD
                    case 6:
                        return SType((int)(((uint)c >> 9 & 0xF) << 2 | ((uint)c >> 7 & 3) << 6), rs2Full, 2, 2, 0x23);    // C.SWSP
                }
                break;
        }
        throw new InvalidOperationException();
    }
}
