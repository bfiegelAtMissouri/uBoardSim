// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using System.Numerics;
using System.Security.Cryptography;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

public class Esp32S3BlockTests
{
    static readonly byte[] Mac = [0x7C, 0xDF, 0xA1, 0, 0, 1];

    static byte[] Little(BigInteger value, int length)
    {
        var bytes = new byte[length];
        value.ToByteArray(isUnsigned: true).CopyTo(bytes, 0);
        return bytes;
    }

    static void WriteBytes(EspDevice device, uint offset, ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; bytes.Length > i; i += 4) device.Write(offset + (uint)i, BitConverter.ToUInt32(bytes[i..]));
    }

    static byte[] ReadBytes(EspDevice device, uint offset, int count)
    {
        var bytes = new byte[count];
        for (int i = 0; count > i; i += 4) BitConverter.TryWriteBytes(bytes.AsSpan(i), device.Read(offset + (uint)i));
        return bytes;
    }

    [Fact(DisplayName = "ESP32-S3: eFuse program and read commands burn bits into a block, which only reads back after a read command")]
    public void EfuseProgramAndRead()
    {
        var efuse = new Efuse(Mac);
        Assert.Equal(0x7CDFu, efuse.Read(0x48) & 0xFFFF);  // the MAC address in BLOCK1
        efuse.Write(0x00, 0x1234_0000);                    // PGM_DATA0
        efuse.Write(0x04, 0x0000_00F0);
        efuse.Write(0x1CC, 0x5A5A);                        // program
        efuse.Write(0x1D4, 2 | 3u << 2);                   // PGM_CMD, BLOCK3 (user data)
        Assert.Equal(0u, efuse.Read(0x7C));                // not read yet
        efuse.Write(0x1CC, 0x5AA5);
        efuse.Write(0x1D4, 1);                             // READ_CMD
        Assert.Equal(0x1234_0000u, efuse.Read(0x7C));
        Assert.Equal(0xF0u, efuse.Read(0x80));
        efuse.Write(0x00, 0x0000_0001);                    // bits only go from 0 to 1
        efuse.Write(0x04, 0);
        efuse.Write(0x1CC, 0x5A5A);
        efuse.Write(0x1D4, 2 | 3u << 2);
        efuse.Write(0x1CC, 0x5AA5);
        efuse.Write(0x1D4, 1);
        Assert.Equal(0x1234_0001u, efuse.Read(0x7C));
        Assert.Equal(0xF0u, efuse.Read(0x80));
        Assert.Equal(3u, efuse.Read(0x1D8));               // read and program done
    }

    [Fact(DisplayName = "ESP32-S3: the HMAC block computes HMAC-SHA256 with an eFuse key whose purpose is HMAC_UP, and refuses other keys")]
    public void HmacUpstream()
    {
        var efuse = new Efuse(Mac);
        byte[] key = Enumerable.Range(0, 32).Select(i => (byte)(3 * i + 1)).ToArray();
        efuse.BurnKey(2, key, Hmac.PurposeUp);
        efuse.BurnKey(3, key, Hmac.PurposeDownDigitalSignature);
        var hmac = new Hmac(efuse);
        byte[] message = "hello, simulated world"u8.ToArray();
        // ESP-IDF pads the message in software, counting the 64-byte inner key block in the length.
        var block = new byte[64];
        message.CopyTo(block, 0);
        block[message.Length] = 0x80;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(block.AsSpan(56), (ulong)(64 + message.Length) * 8);

        hmac.Write(0x40, 1);                               // START
        hmac.Write(0x44, Hmac.PurposeUp);
        hmac.Write(0x48, 3);                               // KEY3: wrong purpose
        hmac.Write(0x4C, 1);
        Assert.Equal(1u, hmac.Read(0x68));                 // QUERY_ERROR
        hmac.Write(0x40, 1);
        hmac.Write(0x44, Hmac.PurposeUp);
        hmac.Write(0x48, 2);
        hmac.Write(0x4C, 1);
        Assert.Equal(0u, hmac.Read(0x68));
        WriteBytes(hmac, 0x80, block);
        hmac.Write(0x50, 1);                               // SET_MESSAGE_ONE
        hmac.Write(0xF4, 1);                               // ONE_BLOCK
        Assert.Equal(HMACSHA256.HashData(key, message), ReadBytes(hmac, 0xC0, 32));
    }

    [Fact(DisplayName = "ESP32-S3: the digital signature block signs with parameters encrypted as configure_ds.py does, and flags a wrong digest")]
    public void DigitalSignatureSigns()
    {
        using var rsa = RSA.Create(1024);
        var parameters = rsa.ExportParameters(true);
        var n = new BigInteger(parameters.Modulus, isUnsigned: true, isBigEndian: true);
        var d = new BigInteger(parameters.D, isUnsigned: true, isBigEndian: true);
        const int Bits = 1024, MaxBytes = 512;
        var rinv = (BigInteger.One << (2 * Bits)) % n;
        uint mprime = (uint)((BigInteger.One << 32) - ModInverse(n % (BigInteger.One << 32), BigInteger.One << 32));
        uint length = Bits / 32 - 1;
        byte[] hmacKey = Enumerable.Range(0, 32).Select(i => (byte)(255 - i)).ToArray();
        byte[] iv = Enumerable.Range(0, 16).Select(i => (byte)(i * 7)).ToArray();
        byte[] aesKey = HMACSHA256.HashData(hmacKey, Enumerable.Repeat((byte)0xFF, 32).ToArray());
        byte[] packed = [.. BitConverter.GetBytes(mprime), .. BitConverter.GetBytes(length)];
        byte[] numbers = [.. Little(d, MaxBytes), .. Little(n, MaxBytes), .. Little(rinv, MaxBytes)];
        byte[] md = SHA256.HashData([.. numbers, .. packed, .. iv]);
        byte[] plain = [.. numbers, .. md, .. packed, .. Enumerable.Repeat((byte)8, 8)];
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = aesKey;
        byte[] c = aes.EncryptCbc(plain, iv, PaddingMode.None);

        var efuse = new Efuse(Mac);
        efuse.BurnKey(1, hmacKey, Hmac.PurposeDownDigitalSignature);
        var hmac = new Hmac(efuse);
        var ds = new DigitalSignature(hmac);
        ds.Write(0xE00, 1);                                // START without a key
        Assert.Equal(1u, ds.Read(0xE0C));                  // busy: ESP-IDF reports an HMAC failure
        ds.Write(0xE08, 1);
        hmac.Write(0x40, 1);
        hmac.Write(0x44, Hmac.PurposeDownDigitalSignature);
        hmac.Write(0x48, 1);
        hmac.Write(0x4C, 1);
        ds.Write(0xE00, 1);
        Assert.Equal(0u, ds.Read(0xE0C));
        var x = new BigInteger(RandomNumberGenerator.GetBytes(100), isUnsigned: true) % n;
        WriteBytes(ds, 0x630, iv);
        WriteBytes(ds, 0x800, Little(x, Bits / 8));
        WriteBytes(ds, 0x000, c);
        ds.Write(0xE04, 1);                                // SET_ME
        Assert.Equal(0u, ds.Read(0xE14));                  // QUERY_CHECK: digest and padding valid
        Assert.Equal(BigInteger.ModPow(x, d, n), new BigInteger(ReadBytes(ds, 0xA00, Bits / 8), isUnsigned: true));
        c[5] ^= 1;                                         // corrupt Y: its digest no longer matches
        WriteBytes(ds, 0x000, c);
        ds.Write(0xE04, 1);
        Assert.Equal(1u, ds.Read(0xE14) & 1);
    }

    static BigInteger ModInverse(BigInteger a, BigInteger m) => BigInteger.ModPow(a, Totient(m) - 1, m);

    /// <summary>Euler's totient of a power of two.</summary>
    static BigInteger Totient(BigInteger powerOfTwo) => powerOfTwo / 2;

    [Fact(DisplayName = "ESP32-S3: the SHA accelerator's DMA mode hashes the blocks it is given, continuing across calls")]
    public void ShaDma()
    {
        var sha = new Sha();
        byte[] message = Enumerable.Range(0, 200).Select(i => (byte)i).ToArray();
        byte[] padded = new byte[256];
        message.CopyTo(padded, 0);
        padded[200] = 0x80;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(padded.AsSpan(248), 200 * 8);
        sha.Write(0x00, 2);                                // SHA-256
        sha.Write(0x0C, 2);                                // DMA_BLOCK_NUM
        sha.Write(0x1C, 1);                                // DMA_START
        Assert.Equal(128, sha.DmaBytesPending);
        sha.RunDma(padded[..128]);
        sha.Write(0x0C, 2);
        sha.Write(0x20, 1);                                // DMA_CONTINUE
        sha.RunDma(padded[128..]);
        Assert.Equal(SHA256.HashData(message), ReadBytes(sha, 0x40, 32));
        sha.Write(0x00, 6);                                // SHA-512/256 of "abc", from FIPS 180-4's examples
        sha.Write(0x0C, 1);
        sha.Write(0x1C, 1);
        var abc = new byte[128];
        "abc"u8.CopyTo(abc);
        abc[3] = 0x80;
        abc[127] = 24;
        sha.RunDma(abc);
        Assert.Equal(Convert.FromHexString("53048E2681941EF99B2E29B76B4C7DABE4C2D0C634FC6D46E0E2F13107E7AF23"), ReadBytes(sha, 0x40, 32));
    }

    [Fact(DisplayName = "ESP32-S3: TWAI sends a frame at its bit rate, retries without an acknowledgment, and filters received frames")]
    public void TwaiFrames()
    {
        var twai = new Twai();
        EspDevice device = twai;
        var sent = new List<TwaiFrame>();
        twai.FrameSent = sent.Add;
        bool nodes = false;
        twai.Acknowledged = () => nodes;
        // 500 kbit/s: BRP register 7 (16 APB cycles a quantum), TSEG1 6 and TSEG2 1 (10 quanta a bit).
        twai.Write(0x18, 7);
        twai.Write(0x1C, 6 | 1u << 4);
        Assert.Equal(2e-6, twai.BitSeconds, 12);
        // Accept only standard ID 0x123 (single filter on the ID and RTR bits).
        twai.Write(0x00, 1 | 8);                           // reset mode, single filter
        twai.Write(0x40, 0x123 >> 3);
        twai.Write(0x44, (0x123 & 7) << 5);
        twai.Write(0x50, 0);
        twai.Write(0x54, 0x0F);
        twai.Write(0x58, 0xFF);
        twai.Write(0x5C, 0xFF);
        twai.Write(0x10, 0xFF);                            // all interrupts
        twai.Write(0x00, 8);                               // operating mode
        // Transmit standard frame 0x321 with two data bytes.
        twai.Write(0x40, 2);
        twai.Write(0x44, 0x321 >> 3);
        twai.Write(0x48, (0x321 & 7) << 5);
        twai.Write(0x4C, 0xAB);
        twai.Write(0x50, 0xCD);
        twai.Write(0x04, 1);                               // TR
        const ulong ApbPerBit = 160;
        device.Tick(60 * ApbPerBit);                       // 44 + 16 bits, no node to acknowledge
        Assert.Empty(sent);
        Assert.Equal(8u, twai.Read(0x3C));                 // TX error counter
        Assert.Equal(0x80u, twai.Read(0x0C) & 0x80);       // bus error interrupt (read clears it)
        nodes = true;
        device.Tick(60 * ApbPerBit);
        Assert.Equal([new TwaiFrame(0x321, false, false, [0xAB, 0xCD])], sent);
        Assert.Equal(2u, twai.Read(0x0C) & 2);             // transmit interrupt
        Assert.Equal(7u, twai.Read(0x3C));                 // a success counts the error counter down
        Assert.False(twai.Receive(new TwaiFrame(0x124, false, false, [1])));
        Assert.True(twai.Receive(new TwaiFrame(0x123, false, false, [9, 8, 7])));
        Assert.Equal(1u, twai.Read(0x08) & 1);             // RX buffer status
        Assert.Equal(3u, twai.Read(0x40));                 // DLC
        Assert.Equal(9u, twai.Read(0x4C));                 // first data byte
        twai.Write(0x04, 4);                               // release the receive buffer
        Assert.Equal(0u, twai.Read(0x08) & 1);
    }
}

public class Esp32S3MoreBlockTests
{
    /// <summary>A flat memory for a DMA engine, at address 0x3FC8_0000.</summary>
    sealed class FlatMemory : UBoardSim.Xtensa.IXtensaBus
    {
        public const uint Base = 0x3FC8_0000;
        public readonly byte[] Bytes = new byte[0x10000];
        public byte Read8(uint address) => Bytes[address - Base];
        public ushort Read16(uint address) => BitConverter.ToUInt16(Bytes, (int)(address - Base));
        public uint Read32(uint address) => BitConverter.ToUInt32(Bytes, (int)(address - Base));
        public void Write8(uint address, byte value) => Bytes[address - Base] = value;
        public void Write16(uint address, ushort value) => BitConverter.TryWriteBytes(Bytes.AsSpan((int)(address - Base)), value);
        public void Write32(uint address, uint value) => BitConverter.TryWriteBytes(Bytes.AsSpan((int)(address - Base)), value);
        public uint Fetch(uint address) => Read32(address);
    }

    [Fact(DisplayName = "ESP32-S3: the SD host enumerates an SD card and reads and writes blocks through its DMA descriptors")]
    public void SdHostReadsAndWrites()
    {
        var image = new byte[1024 * 1024];
        for (int i = 0; image.Length > i; ++i) image[i] = (byte)(i * 7 + (i >> 9));
        var card = new UBoardSim.Components.SdCard(image);
        var memory = new FlatMemory();
        var host = new SdHost { Memory = memory };
        host.Cards[0] = card;
        Assert.Equal(2u, host.Read(0x50));                // CDETECT: slot 0 has a card
        uint[] Send(int index, uint argument, uint flags)
        {
            host.Write(0x44, 0xFFFF_FFFF);
            host.Write(0x28, argument);
            host.Write(0x2C, 1u << 31 | flags | (uint)index);
            return [host.Read(0x30), host.Read(0x34), host.Read(0x38), host.Read(0x3C)];
        }
        const uint Response = 1u << 6, Long = 1u << 7, DataExpected = 1u << 9, Write = 1u << 10;
        Send(0, 0, 0);
        Assert.Equal(0x1AAu, Send(8, 0x1AA, Response)[0]);
        Send(5, 0, Response);
        Assert.Equal(1u << 8, host.Read(0x44) & (1u << 8)); // CMD5 (SDIO) times out
        Send(55, 0, Response);
        Assert.Equal(0xC0FF_8000u, Send(41, 0x4030_0000, Response)[0]);
        Send(2, 0, Response | Long);
        uint rca = Send(3, 0, Response)[0] >> 16;
        uint[] csd = Send(9, rca << 16, Response | Long);
        var csdValue = (UInt128)csd[3] << 96 | (UInt128)csd[2] << 64 | (UInt128)csd[1] << 32 | csd[0];
        Assert.Equal(1u, (uint)(csdValue >> 126));         // CSD version 2.0
        Assert.Equal((ulong)(image.Length / 512 / 1024 - 1), (ulong)(csdValue >> 48) & 0x3F_FFFF);
        Send(7, rca << 16, Response);

        // Read blocks 2 and 3 into two chained descriptors of 512 bytes.
        const uint Descriptors = FlatMemory.Base, Buffer = FlatMemory.Base + 0x1000;
        void Describe(uint at, uint buffer, bool last, uint next)
        {
            memory.Write32(at, 1u << 31 | 1u << 4 | (last ? 1u << 2 : 0));
            memory.Write32(at + 4, 512);
            memory.Write32(at + 8, buffer);
            memory.Write32(at + 12, next);
        }
        Describe(Descriptors, Buffer, false, Descriptors + 16);
        Describe(Descriptors + 16, Buffer + 512, true, 0);
        host.Write(0x80, 1u << 7);                         // BMOD: internal DMA on
        host.Write(0x88, Descriptors);
        host.Write(0x1C, 512);
        host.Write(0x20, 1024);
        Send(18, 2, Response | DataExpected | 1u << 12);   // with auto stop
        Assert.Equal(image.AsSpan(1024, 1024).ToArray(), memory.Bytes.AsSpan(0x1000, 1024).ToArray());
        Assert.Equal(1u << 3 | 1u << 14, host.Read(0x44) & (1u << 3 | 1u << 14)); // data over, auto command done
        Assert.Equal(2u, host.Read(0x8C) & 2);             // IDSTS RI
        Assert.Equal(0u, memory.Read32(Descriptors) >> 31); // the CPU owns the descriptor again

        // Write one block from the buffer to block 5.
        for (int i = 0; 512 > i; ++i) memory.Bytes[0x1000 + i] = (byte)(255 - i);
        Describe(Descriptors, Buffer, true, 0);
        host.Write(0x88, Descriptors);
        host.Write(0x20, 512);
        Send(24, 5, Response | DataExpected | Write);
        Assert.Equal(memory.Bytes.AsSpan(0x1000, 512).ToArray(), image.AsSpan(5 * 512, 512).ToArray());
        Assert.Equal(1u, host.Read(0x8C) & 1);             // IDSTS TI
    }

    sealed class SelectPin : UBoardSim.Components.IDigitalPin
    {
        public string Name => "CS";
        public UBoardSim.Components.PinDrive Drive { get; set; } = UBoardSim.Components.PinDrive.High;
        public event Action<UBoardSim.Components.IDigitalPin>? DriveChanged;
        public void Apply(bool high) { }
        public void Set(UBoardSim.Components.PinDrive drive)
        {
            Drive = drive;
            DriveChanged?.Invoke(this);
        }
    }

    sealed class Bus : UBoardSim.Components.ISpiBus
    {
        public UBoardSim.Components.ISpiDevice? Device;
        public void AddDevice(UBoardSim.Components.ISpiDevice device) => Device = device;
        public void RemoveDevice(UBoardSim.Components.ISpiDevice device) => Device = null;
    }

    [Fact(DisplayName = "SD card: SPI mode initializes, reads a block, and writes a block as the SD Simplified Specification describes")]
    public void SdCardSpiMode()
    {
        var image = new byte[512 * 1024];
        image[512 * 3] = 0xA5;
        var bus = new Bus();
        var cs = new SelectPin();
        var card = new UBoardSim.Components.SdCard(image, bus, cs);
        byte Exchange(byte b) => bus.Device!.Transfer(b) ?? 0xFF;
        byte Command(int index, uint argument, int extra = 0)
        {
            foreach (byte b in new[] { (byte)(0x40 | index), (byte)(argument >> 24), (byte)(argument >> 16), (byte)(argument >> 8), (byte)argument, (byte)0x95 })
                Exchange(b);
            for (int i = 0; 8 > i; ++i)
            {
                byte reply = Exchange(0xFF);
                if (0xFF != reply) return reply;
            }
            return 0xFF;
        }
        cs.Set(UBoardSim.Components.PinDrive.Low);
        Assert.Equal(1, Command(0, 0));                    // idle
        Assert.Equal(1, Command(8, 0x1AA));
        Assert.Equal(new byte[] { 0, 0, 1, 0xAA }, new[] { Exchange(0xFF), Exchange(0xFF), Exchange(0xFF), Exchange(0xFF) });
        Assert.Equal(1, Command(55, 0));
        Assert.Equal(0, Command(41, 0x4000_0000));         // ready
        Assert.Equal(0, Command(17, 3));
        while (0xFE != Exchange(0xFF)) { }
        Assert.Equal(0xA5, Exchange(0xFF));
        for (int i = 1; 514 > i; ++i) Exchange(0xFF);
        Assert.Equal(0, Command(24, 7));
        Exchange(0xFF);
        Exchange(0xFE);
        for (int i = 0; 512 > i; ++i) Exchange((byte)i);
        Exchange(0xFF);
        Exchange(0xFF);
        Assert.Equal(0x05, Exchange(0xFF) & 0x1F);         // data accepted
        Assert.Equal(0x10, image[512 * 7 + 0x10]);
    }

    [Fact(DisplayName = "ESP32-S3: the ULP-FSM loops with the stage counter, stores, loads, branches, drives an RTC GPIO, wakes the CPU, and halts")]
    public void UlpFsm()
    {
        static uint AluImm(uint select, int dreg, int sreg, uint imm) => 7u << 28 | 1u << 26 | select << 21 | imm << 4 | (uint)sreg << 2 | (uint)dreg;
        static uint Stage(uint select, uint imm) => 7u << 28 | 2u << 26 | select << 21 | imm << 4;
        static uint WriteReg(uint periph, uint address, int bit) =>
            1u << 28 | (uint)bit << 23 | (uint)bit << 18 | 1u << 10 | periph << 8 | address;
        uint[] program =
        [
            AluImm(4, 0, 0, 0),                            // 0: MOVE R0, 0
            Stage(2, 0),                                   // 1: STAGE_RST
            AluImm(0, 0, 0, 3),                            // 2: ADD R0, R0, 3
            Stage(0, 1),                                   // 3: STAGE_INC 1
            8u << 28 | 2u << 26 | 1u << 25 | 2u << 18 | 0u << 16 | 4, // 4: JUMPS -2, 4, LT
            AluImm(4, 1, 0, 100),                          // 5: MOVE R1, 100
            6u << 28 | 4u << 25 | 0u << 7 | 1u << 4 | 1u << 2 | 0, // 6: ST32 R0, R1, 0, label 1
            13u << 28 | 1u << 2 | 2,                       // 7: LD R2, R1, 0
            6u << 28 | 4u << 25 | 1u << 10 | 3u << 7 | 1u << 6 | 1u << 2 | 2, // 8: STH R2, R1, 4
            8u << 28 | 2u << 18 | 2u << 16 | 12,           // 9: JUMPR +2 if R0 == 12
            11u << 28,                                     // 10: HALT (skipped)
            WriteReg(1, 4, 13),                            // 11: RTC_GPIO_ENABLE_W1TS pad 3
            WriteReg(1, 1, 13),                            // 12: RTC_GPIO_OUT_W1TS pad 3
            9u << 28 | 1,                                  // 13: WAKE
            11u << 28,                                     // 14: HALT
        ];
        var rtc = new RtcControl();
        var memory = new byte[0x2000];
        rtc.Ulp.Memory = memory;
        for (int i = 0; program.Length > i; ++i) BitConverter.TryWriteBytes(memory.AsSpan(4 * i), program[i]);
        var gpio = new Gpio();
        rtc.RtcGpioDrive = gpio.SetRtcDrive;
        EspDevice device = rtc;
        rtc.Write(0x104, 1u << 23);                        // COCPU_SEL: the FSM
        rtc.Write(0x134, 1000u << 8);                      // 1000 slow cycles between runs
        rtc.Write(0xFC, 1u << 31);                         // ULP timer on, PC 0
        device.Tick(5);                                    // 583 cycles of the 17.5 MHz clock
        Assert.False(rtc.Ulp.Running);
        Assert.Equal(6u << 21 | 1u << 16 | 12, BitConverter.ToUInt32(memory, 400));
        Assert.Equal(12u << 16, BitConverter.ToUInt32(memory, 404));
        Assert.Equal(1ul << 3, gpio.Output & gpio.Enable & (1ul << 3));
        Assert.Equal(1u << 5, rtc.Read(0x44) & (1u << 5)); // ULP_CP interrupt
        BitConverter.TryWriteBytes(memory.AsSpan(400), 0u);
        device.Tick(990);
        Assert.Equal(0u, BitConverter.ToUInt32(memory, 400));
        device.Tick(20);
        Assert.NotEqual(0u, BitConverter.ToUInt32(memory, 400)); // ran again after the sleep period
    }

    [Fact(DisplayName = "ESP32-S3: the ULP-RISC-V runs RV32IMC code (llvm-mc built) from RTC slow memory and halts with COCPU_DONE")]
    public void UlpRiscV()
    {
        // tests: loop, MUL, DIV, REMU, stores, and the compressed instructions; see the assembly in the commit notes.
        byte[] code = Convert.FromHexString(
            "1301F001131181001305000093055000130515009385F5FFE39C05FE1303D0FF93037000330E7302B34E6E0233FF6302"
            + "2320A0102322C0112328D011232AE0119307801025460D0690C394439206858236873297118F799B49643D713AC29244"
            + "2800292091C1814421A0854481458280232C9010232E80102320A012F32E00C02326D011B78200609382421003AF0200"
            + "B70F0002336FFF0123A0E2016F000000");
        var rtc = new RtcControl();
        var memory = new byte[0x2000];
        code.CopyTo(memory, 0);
        rtc.Ulp.Memory = memory;
        EspDevice device = rtc;
        rtc.Write(0xFC, 1u << 31);                         // ULP timer on; COCPU_SEL 0: RISC-V
        device.Tick(20);
        Assert.False(rtc.Ulp.Running);
        Assert.Equal(5u, BitConverter.ToUInt32(memory, 0x100));
        Assert.Equal(unchecked((uint)-21), BitConverter.ToUInt32(memory, 0x104));
        Assert.Equal(12u, BitConverter.ToUInt32(memory, 0x108));
        Assert.NotEqual(0u, BitConverter.ToUInt32(memory, 0x10C)); // rdcycle
        Assert.Equal(7u, BitConverter.ToUInt32(memory, 0x110));    // -21 / -3
        Assert.Equal(7u, BitConverter.ToUInt32(memory, 0x114));    // 7 % 0xFFFFFFFD
        Assert.Equal(96u, BitConverter.ToUInt32(memory, 0x118));   // through the compressed ALU, stack, and jumps
        Assert.Equal(0x12000u, BitConverter.ToUInt32(memory, 0x11C)); // C.LUI
        Assert.Equal(0x1EE8u, BitConverter.ToUInt32(memory, 0x120)); // C.ADDI16SP and C.ADDI4SPN
        Assert.Equal(1u << 25, rtc.Read(0x104) & (1u << 25));
    }

    [Fact(DisplayName = "ESP32-S3: the RTC I2C controller reads a register a byte at a time, as ulp_riscv_i2c does")]
    public void RtcI2cRead()
    {
        var rtc = new RtcControl();
        var sensor = new UBoardSim.Components.Bme280();
        rtc.I2cDevices = () => [sensor];
        rtc.Write(0xC40, 2u << 11 | 1);                    // CMD2: READ 1 byte
        rtc.Write(0x858, 0x77 | 0xD0u << 11);              // the BME280's ID register
        rtc.Write(0x858, 0x77 | 0xD0u << 11 | 1u << 28 | 1u << 29);
        Assert.Equal(1u << 6, rtc.Read(0xC28) & (1u << 6)); // RX_DATA
        Assert.Equal(0x60u, rtc.Read(0xC34) & 0xFF);
    }

    [Fact(DisplayName = "ESP32-S3: the LCD controller runs an i80 transaction from DMA, and the digital ADC streams pattern-table conversions")]
    public void LcdAndDigitalAdc()
    {
        var lcd = new LcdCam();
        var transactions = new List<(uint?, byte[])>();
        lcd.Transaction = (command, data) => transactions.Add((command, data));
        lcd.PullDma = wanted => Enumerable.Range(1, Math.Min(Math.Abs(wanted), 6)).Select(i => (byte)i).ToArray();
        lcd.Write(0x28, 0x2C);                             // LCD_CMD_VALUE: RAMWR
        lcd.Write(0x14, 1u << 26 | 1u << 24 | 3 | 1u << 27); // command and data phases, 4 cycles, start
        Assert.Single(transactions);
        Assert.Equal(0x2Cu, transactions[0].Item1);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, transactions[0].Item2);
        Assert.Equal(LcdCam.LcdTransDone, lcd.Read(0x68) & LcdCam.LcdTransDone);

        var adc = new DigitalAdc { PinVolts = gpio => 3 == gpio ? 1.0 : 0 };
        var conversions = new List<byte>();
        int eof = -1;
        adc.PushDma = (data, every) =>
        {
            conversions.AddRange(data);
            eof = every;
        };
        adc.Write(0x18, (2u << 2 | 3) << 18);              // pattern 0: ADC1 channel 2 (GPIO3), 12 dB
        adc.Write(0x00, 0);                                // single mode, ADC1, one-item table
        adc.Write(0x70, 15 | 2u << 21);                    // 80 MHz / 16 = 5 MHz
        adc.Write(0x04, 250u << 12 | 1u << 24);            // 5 MHz / 2 / 250 = 10 kHz
        adc.Write(0x6C, 8 | 1u << 31);                     // DMA, EOF every 8 conversions
        Assert.Equal(10_000, adc.SampleRate, 6);
        ((EspDevice)adc).Tick(80_000);                    // 1 ms
        Assert.Equal(10 * 4, conversions.Count);
        Assert.Equal(32, eof);
        uint word = BitConverter.ToUInt32(conversions.ToArray(), 0);
        Assert.Equal(2u, (word >> 13) & 0xF);
        Assert.Equal(SarAdc.Code(1.0, 3, false), word & 0xFFF);
    }

    [Fact(DisplayName = "ESP32-S3: a sigma-delta channel routed to a pin gives its clock and density")]
    public void SigmaDelta()
    {
        var gpio = new Gpio();
        var modulator = new SigmaDelta(93);
        modulator.Connect(gpio);
        modulator.Write(0xF24, 1u << 30);                  // clock on
        modulator.Write(0xF04, 64 | 79u << 8);             // channel 1: duty 64, prescale 79 (1 MHz)
        gpio.Write(0x554 + 4 * 4, 94);
        gpio.Write(0x24, 1u << 4);
        Assert.Equal((1_000_000.0, (int)Math.Round(192 * 65535.0 / 256)), modulator.Output(gpio, 4));
        int high = 0;
        for (int clock = 0; 1024 > clock; ++clock)
        {
            modulator.Tick(80);
            high += 0 != (gpio.Read(0x3C) & 1u << 4) ? 1 : 0;
        }
        Assert.InRange(high, 766, 770);
    }
}

public class Esp32S3InterruptAndBridgeTests
{
    [Fact(DisplayName = "ESP32-S3: the ULP-RISC-V takes EBREAK, software, and RTC GPIO interrupts once each, its core timer counts without interrupting, waitirq returns a masked interrupt, and a masked EBREAK traps")]
    public void UlpRiscVInterrupts()
    {
        // The program (llvm-mc built) logs q1 and q0 at 0x210 + 8n for each interrupt, with the count at 0x200, and
        // clears SENS_SAR_COCPU_INT_CLR and RTC_GPIO_STATUS_W1TC last, as ESP-IDF's handler does. It reaches SENS at
        // 0xC800 and RTC_IO at 0xA400, as ESP-IDF's RISCV_REG_CONV addresses them. It enables the software interrupt
        // and a rising edge on RTC GPIO 5, unmasks all interrupts, sets the core timer to 40 cycles and stores what is
        // left of it two NOPs later at 0x20C, runs a compressed EBREAK at 0x94, waits for two more interrupts, then
        // masks all, stores what waitirq returns at 0x208, and runs a masked EBREAK. As on a Feather ESP32-S3 TFT, each
        // interrupt is taken once, since the handler clears its source, and the core timer raises no interrupt.
        byte[] code = Convert.FromHexString(
            "6F0000051300000013000000130000000BC500008B45000083220020139332002328A320232AB3209382120023205020"
            + "930390019393B300130EF0FF23AAC30FB7A300009383034023A0C3030B0000041301F00113118100930390019393B300"
            + "130E000823A6C30FB7A3000093830340130E000823AEC3030B600006930E80020BE00E0A13000000130000000BEF0E0A"
            + "2326E0210290130F50052322E021930F300083220020E3CEF2FF130EF0FF0B600E060B4600082324C02073001000");
        var rtc = new RtcControl();
        var levels = new bool[49];
        rtc.PinLevel = pin => levels[pin];
        var memory = new byte[0x2000];
        code.CopyTo(memory, 0);
        rtc.Ulp.Memory = memory;
        EspDevice device = rtc;
        uint Word(int address) => BitConverter.ToUInt32(memory, address);
        rtc.Write(0xFC, 1u << 31);                         // ULP timer on; COCPU_SEL 0: RISC-V
        device.Tick(10);
        Assert.Equal(1u, Word(0x200));
        Assert.Equal(Ulp.InterruptException, Word(0x210));
        Assert.Equal(0x97u, Word(0x214));                  // after the 2-byte EBREAK at 0x94, bit 0 set: compressed
        Assert.Equal(0x55u, Word(0x204));                  // RETIRQ returned past the EBREAK
        Assert.InRange(Word(0x20C), 1u, 39u);              // the core timer counted down
        rtc.Write(0x104, 1u << 26);                        // COCPU_SW_INT_TRIGGER
        Assert.Equal(1u << 7, rtc.Read(0x8E8));            // SENS_SAR_COCPU_INT_RAW: the software interrupt
        device.Tick(5);
        Assert.Equal(2u, Word(0x200));
        Assert.Equal(Ulp.InterruptPeripheral, Word(0x218));
        Assert.Equal(0u, rtc.Read(0x8F0));                 // the handler cleared it
        levels[5] = true;                                  // a rising edge on RTC GPIO 5, set for INT_TYPE 1
        rtc.PinChanged();
        Assert.Equal(1u << 15, rtc.Read(0x418));           // RTC_GPIO_STATUS
        device.Tick(5);
        Assert.Equal(3u, Word(0x200));
        Assert.Equal(Ulp.InterruptPeripheral, Word(0x220));
        Assert.Equal(0u, rtc.Read(0x418));
        Assert.True(rtc.Ulp.Running);                      // waiting in waitirq, all masked
        rtc.Write(0x104, 1u << 26);
        device.Tick(5);
        Assert.Equal(3u, Word(0x200));                     // masked: not taken
        Assert.Equal(Ulp.InterruptPeripheral, Word(0x208)); // what waitirq returned
        Assert.False(rtc.Ulp.Running);                     // the masked EBREAK trapped
        Assert.Equal(1u << 17, rtc.Read(0x44) & (1u << 17)); // COCPU_TRAP_INT_RAW
    }

    [Fact(DisplayName = "ESP32-S3: UHCI sends a DMA frame through UART0 with SLIP separators and escapes, and writes separated frames from UART0 into DMA")]
    public void UhciFrames()
    {
        const uint Gdma = 0x6003_F000, Uhci = 0x6001_4000, Descriptors = 0x3FC9_0000;
        var chip = new UBoardSim.Esp32.Esp32S3();
        var bus = chip.Bus;
        var uart = bus.Peripherals.Uart[0];
        foreach (uint clocks in new[] { 0x600C_0018u, 0x600C_001Cu }) bus.Write32(clocks, uint.MaxValue);
        bus.Write32(Uhci + 0x00, 1u << 11 | 1u << 5 | 1u << 2); // CLK_EN, SEPER_EN, UART0_CE
        bus.Write32(Uhci + 0x0C, 3);                        // INT_ENA: RX_START, TX_START
        // OUT channel 0: one descriptor, owned by DMA, EOF, 5 bytes.
        byte[] frame = [1, 0xC0, 2, 0xDB, 3];
        for (int i = 0; frame.Length > i; ++i) bus.Write8(Descriptors + 0x100 + (uint)i, frame[i]);
        bus.Write32(Descriptors, 1u << 31 | 1u << 30 | 5u << 12 | 5);
        bus.Write32(Descriptors + 4, Descriptors + 0x100);
        bus.Write32(Descriptors + 8, 0);
        bus.Write32(Gdma + 0xA8, 2);                        // OUT_PERI_SEL: UHCI0
        bus.Write32(Gdma + 0x80, (Descriptors & 0xF_FFFF) | 1u << 21); // OUTLINK_START
        Assert.Empty(uart.Transmitted);
        uart.Tick(80_000_000 / 1_000);                       // 1 ms: nine frames at 115200 baud
        Assert.Equal(new byte[] { 0xC0, 1, 0xDB, 0xDC, 2, 0xDB, 0xDD, 3, 0xC0 }, uart.Transmitted.ToArray());
        Assert.Equal(1u, bus.Read32(Uhci + 0x04) & 1);      // RX_START: a separator was sent
        Assert.Equal(1u << 1, bus.Read32(Gdma + 0x68) & (1u << 1)); // OUT_EOF
        // IN channel 1: two 8-byte descriptors.
        for (uint d = 0; 2 > d; ++d)
        {
            bus.Write32(Descriptors + 0x40 + 16 * d, 1u << 31 | 8);
            bus.Write32(Descriptors + 0x44 + 16 * d, Descriptors + 0x200 + 0x10 * d);
            bus.Write32(Descriptors + 0x48 + 16 * d, 1 == d ? 0 : Descriptors + 0x50);
        }
        bus.Write32(Gdma + 0xC0 + 0x48, 2);                 // IN_PERI_SEL: UHCI0
        bus.Write32(Gdma + 0xC0 + 0x20, ((Descriptors + 0x40) & 0xF_FFFF) | 1u << 22); // INLINK_START
        uart.HostInput([0xC0, 0x41, 0xDB, 0xDC, 0x42, 0xC0, 0xC0, 0x43, 0xC0]);
        uint first = bus.Read32(Descriptors + 0x40), second = bus.Read32(Descriptors + 0x50);
        Assert.Equal(3u, (first >> 12) & 0xFFF);
        Assert.Equal(1u << 30, first & (1u << 30));         // EOF
        Assert.Equal(new byte[] { 0x41, 0xC0, 0x42 }, Enumerable.Range(0, 3).Select(i => bus.Read8(Descriptors + 0x200 + (uint)i)).ToArray());
        Assert.Equal(1u, (second >> 12) & 0xFFF);
        Assert.Equal(1u << 30, second & (1u << 30));
        Assert.Equal(0x43, bus.Read8(Descriptors + 0x210));
        Assert.Equal(1u << 1, bus.Read32(Uhci + 0x04) & (1u << 1)); // TX_START: a separator was detected
        Assert.Equal(1u << 1, bus.Read32(Gdma + 0xC0 + 0x08) & (1u << 1)); // IN_SUC_EOF
        Assert.Equal(0u, uart.Read(0x1C) & 0x3FF);           // the UART's receive FIFO is empty
        // SYSTEM_PERIP_RST_EN0 UHCI0_RST resets UHCI: ACK_NUM, RX_HEAD, and the expected sequence number to 0.
        bus.Write32(Uhci + 0x2C, 5);
        bus.Write32(Uhci + 0x2C, 6 | 1u << 3);
        Assert.Equal(5, bus.Peripherals.Uhci.ReceiveSequence);
        bus.Write32(0x600C_0020, 1u << 8);
        bus.Write32(0x600C_0020, 0);
        Assert.Equal(0u, bus.Read32(Uhci + 0x2C));
        Assert.Equal(0u, bus.Read32(Uhci + 0x30));
        Assert.Equal(0, bus.Peripherals.Uhci.ReceiveSequence);
        Assert.Equal(0x6E0u, bus.Read32(Uhci + 0x00));      // CONF0's reset value
    }

    [Theory(DisplayName = "ESP32-S3: UHCI's packet encoder sends what a Feather ESP32-S3 TFT sent for the same DMA data")]
    // CONF0, CONF1, the DMA data (one frame, ending with an EOF descriptor), and the bytes on the wire, all recorded on
    // the Feather. CONF0 0x0E60 is CLK_EN, UART1_CE, SEPER_EN, and HEAD_EN; 0x0FE8 adds CRC_REC_EN, LEN_EOF_EN, and
    // ENCODE_CRC_EN.
    [InlineData(0x0E68u, 0x00u, "1122C0DB33", "C01122DBDCDBDD33", true)]
    [InlineData(0x0E68u, 0x10u, "1122C0DB33", "C01122DBDC0C33", true)]
    [InlineData(0x0E68u, 0x30u, "1122C0DB33", "C00122DBDC1C33", true)]
    [InlineData(0x0E68u | 0x400, 0x30u, "0102030405060708090A0B0C0D0E0F1011121314", "C0010203F905060708090A0B0C0D0E0F1011121314", true)]
    [InlineData(0x0FE8u, 0x33u, "805E00211122C0DB33", "C0805E00211122DBDCDBDD33C0", false)]
    [InlineData(0x0FE8u, 0x33u, "C15E00E01122C0DB33", "C0C15E00E01122DBDCDBDD336F68C0", false)]
    [InlineData(0x0FE8u, 0x33u, "C29E009F313233343536373839", "C0C29E009F313233343536373839AE2BC0", false)]
    [InlineData(0x0FE8u, 0x33u, "439E001E313233343536373839", "C0439E001E313233343536373839D599C0", false)]
    [InlineData(0x0FE8u, 0x33u, "803E00411122C0DB33", "C0803E00411122DBDCC0C0C333", true)]
    [InlineData(0x0FE8u, 0x33u, "000000FF", "C0000000FFC0", false)]
    [InlineData(0x0FE8u, 0x33u, "B85E00E91122C0DB33", "C0805E00211122DBDCDBDD33C0", false)]
    [InlineData(0x0FE8u, 0x13u, "B85E00E91122C0DB33", "C0B85E00E91122DBDCDBDD33C0", false)]
    public void UhciPacketEncoder(uint conf0, uint conf1, string dma, string wire, bool incomplete)
    {
        var uhci = new Uhci();
        uhci.Write(0x00, conf0);
        uhci.Write(0x18, conf1);
        byte[] sent = uhci.Encode(Convert.FromHexString(dma), true);
        Assert.Equal(wire, Convert.ToHexString(sent));
        Assert.Equal(incomplete ? Uhci.OutlinkEofError | Uhci.RxHung : 0u, uhci.Read(0x04) & (Uhci.OutlinkEofError | Uhci.RxHung));
    }

    [Fact(DisplayName = "ESP32-S3: UHCI's packet decoder accepts and rejects packets as a Feather ESP32-S3 TFT did, in the same order")]
    public void UhciPacketDecoder()
    {
        // Each step: CONF0, CONF1, the bytes UART1 received, then what the Feather did: the bytes written to DMA, how
        // the frame ended (good, or with the descriptor's error flag), STATE0, and the sequence number the decoder
        // expected next. CONF0 0x0EE8: CLK_EN, UART1_CE, SEPER_EN, HEAD_EN, CRC_REC_EN, LEN_EOF_EN, ENCODE_CRC_EN.
        // CONF1 0x33: CHECK_SUM_EN, CHECK_SEQ_EN, TX_CHECK_SUM_RE, TX_ACK_NUM_RE; 0x04 adds CRC_DISABLE, 0x08 SAVE_HEAD.
        var uhci = new Uhci();
        void Step(uint conf0, uint conf1, string sent, string data, bool good, uint state, int expected)
        {
            uhci.Write(0x00, conf0);
            uhci.Write(0x18, conf1);
            var frame = Assert.Single(uhci.Decode(Convert.FromHexString(sent), true, false));
            Assert.Equal(data, Convert.ToHexString(frame.Data));
            Assert.Equal(good, frame.EndOfFrame);
            Assert.Equal(!good, frame.Error);
            Assert.Equal(state, uhci.Read(0x1C));
            Assert.Equal(expected, uhci.ReceiveSequence);
        }
        uhci.Write(0x2C, 3 | 1u << 3);                     // ACK_NUM 3, ACK_NUM_LOAD: the decoder expects the old 0
        Assert.Equal(0, uhci.ReceiveSequence);
        uhci.Write(0x2C, 6 | 1u << 3);                     // now the old 3
        Assert.Equal(3, uhci.ReceiveSequence);
        uhci.Write(0x2C, 2);                               // without ACK_NUM_LOAD: no change
        Assert.Equal(3, uhci.ReceiveSequence);
        const uint Conf0 = 0x0EE8;
        // Unreliable with seq 0: accepted, the sequence unchanged; unreliable with seq 3: dropped.
        Step(Conf0, 0x33, "C0005E00A11122DBDCDBDD33C0", "1122C0DB33", true, 0, 3);
        Step(Conf0, 0x33, "C0035E009E1122DBDCDBDD33C0", "", false, 0x08, 3);
        // CRC_DISABLE: a packet without a CRC is accepted, one with the data integrity bit dropped.
        Step(Conf0, 0x37, "C0835E001E1122DBDCDBDD33C0", "1122C0DB33", true, 0, 4);
        Step(Conf0, 0x37, "C0C45E00DD1122DBDCDBDD338769C0", "", false, 0x08, 4);
        // CRC_REC_EN off: the CRC is two bytes past the packet's end.
        Step(Conf0 & ~0x80u, 0x33, "C0C45E00DD1122DBDCDBDD338769C0", "1122C0DB33", false, 0x08, 4);
        // CHECK_SEQ_EN off: seq 6 accepted while 4 was expected, and the expected number goes to 5.
        Step(Conf0, 0x31, "C0865E001B1122DBDCDBDD33C0", "1122C0DB33", true, 0, 5);
        // CHECK_SUM_EN off: a bad checksum accepted; on: dropped.
        Step(Conf0, 0x32, "C0855E001D1122DBDCDBDD33C0", "1122C0DB33", true, 0, 6);
        Step(Conf0, 0x33, "C0865E001A1122DBDCDBDD33C0", "", false, 0x08, 6);
        // Length 3 with 5 bytes: the 3 written, then the error. Length 8 with 5 bytes: an early end.
        Step(Conf0, 0x33, "C0863E003B1122DBDCDBDD33C0", "1122C0", false, 0x08, 6);
        Step(Conf0, 0x33, "C0868E00EB1122DBDCDBDD33C0", "1122C0DB33", false, 0x04, 6);
        Step(Conf0, 0x3B, "C0868E00EB1122DBDCDBDD33C0", "868E00EB1122C0DB33", false, 0x04, 6);
        // SAVE_HEAD: a dropped packet still writes its header.
        Step(Conf0, 0x3B, "C0875E001A1122DBDCDBDD33C0", "875E001A", false, 0x08, 6);
        // Two separators before a packet.
        Step(Conf0, 0x33, "C0C0865E001B1122DBDCDBDD33C0", "1122C0DB33", true, 0, 7);
        // With SAVE_HEAD a good packet writes header and payload; a good CRC is not written; a bad one leaves the
        // payload written and STATE0 6.
        uhci.Write(0x2C, 0);
        uhci.Write(0x2C, 1u << 3);                         // expect 0
        Step(Conf0, 0x3B, "C0805E00211122DBDCDBDD33C0", "805E00211122C0DB33", true, 0, 1);
        Step(Conf0, 0x33, "C0C15E00E01122DBDCDBDD336F68C0", "1122C0DB33", true, 0, 2);
        Step(Conf0, 0x33, "C0C25E00DF1022DBDCDBDD33155CC0", "1022C0DB33", false, 0x06, 2);
        Assert.Equal(0x1F005E82u, Step2(uhci, "C0825E001F1122DBDCDBDD33C0"));
        Assert.Equal(3, uhci.ReceiveSequence);
    }

    /// <summary>Decodes a packet and returns RX_HEAD.</summary>
    static uint Step2(Uhci uhci, string sent)
    {
        uhci.Decode(Convert.FromHexString(sent), true, false);
        return uhci.Read(0x30);
    }

    [Fact(DisplayName = "ESP32-S3: UHCI's quick-send registers send the packets a Feather ESP32-S3 TFT sent")]
    public void UhciQuickSend()
    {
        var uhci = new Uhci();
        var wire = new List<byte>();
        uhci.Transmit = bytes => wire.AddRange(bytes);
        uhci.Write(0x2C, 1);
        uhci.Write(0x2C, 1u << 3);                         // the decoder expects 1, as on the Feather then
        uhci.Write(0x00, 0x0EE8);
        uhci.Write(0x18, 0x33);
        uhci.Write(0x48, 0xEF028E80);                      // Q2 WORD0: reliable header, length 40
        uhci.Write(0x4C, 0x22222222);                      // Q2 WORD1
        uhci.Write(0x34, 1u << 3 | 2);                     // SINGLE_SEND_EN, Q2
        Assert.Equal("C0888E02E7" + "22222222" + "0000000000000000" + "808E02EF22222222" + "0000000000000000"
            + "808E02EF22222222" + "00000000" + "C0", Convert.ToHexString(wire.ToArray()));
        Assert.Equal(Uhci.SendSingle, uhci.Read(0x04) & Uhci.SendSingle);
        Assert.Equal(0u, uhci.Read(0x34) & (1u << 3));     // SINGLE_SEND_EN clears itself
        wire.Clear();
        uhci.Write(0x48, 0x01003EC0);                      // CRC present, length 3
        uhci.Write(0x34, 1u << 3 | 2);
        Assert.Equal("C0C83E00F92222224A1CC0", Convert.ToHexString(wire.ToArray()));
        wire.Clear();
        uhci.Write(0x50, 0x31313131);                      // Q3 WORD0
        uhci.Write(0x00, 0x0A28);                          // separators and LEN_EOF_EN, no header
        uhci.Write(0x80, 6);
        uhci.Write(0x34, 1u << 3 | 3);
        Assert.Equal("C031C0", Convert.ToHexString(wire.ToArray()));
        wire.Clear();
        uhci.Write(0x00, 0x0808);                          // no separators
        uhci.Write(0x34, 1u << 3 | 3);
        Assert.Equal("31", Convert.ToHexString(wire.ToArray()));
        // always_send repeats its packet at the UART's pace: 1 ms at 0.1 ms a character is three 3-byte packets.
        wire.Clear();
        uhci.CharacterSeconds = () => 1e-4;
        uhci.Write(0x00, 0x0828);
        uhci.Write(0x58, 0x41414141);                      // Q4 WORD0
        uhci.Write(0x34, 1u << 7 | 4u << 4);               // ALWAYS_SEND_EN, Q4
        ((EspDevice)uhci).Tick(80_000);
        Assert.Equal("C041C0C041C0C041C0", Convert.ToHexString(wire.ToArray()));
        Assert.Equal(Uhci.SendAlways, uhci.Read(0x04) & Uhci.SendAlways);
    }

    [Fact(DisplayName = "ESP32-S3: UHCI ends received frames by length, at UART idle, and at a break")]
    public void UhciEndOfFrame()
    {
        var uhci = new Uhci();
        uhci.Write(0x00, 1u << 9);                          // LEN_EOF_EN, no separators
        uhci.Write(0x80, 3);                                // PKT_THRS
        var frames = uhci.Decode([1, 2, 3, 4, 5], false, false);
        Assert.Equal(2, frames.Count);
        Assert.Equal(new byte[] { 1, 2, 3 }, frames[0].Data);
        Assert.True(frames[0].EndOfFrame);
        Assert.Equal(new byte[] { 4, 5 }, frames[1].Data);
        Assert.False(frames[1].EndOfFrame);
        uhci.Write(0x00, 1u << 1);                          // RX_RST
        uhci.Write(0x00, 1u << 8);                          // UART_IDLE_EOF_EN
        frames = uhci.Decode([7, 8], true, false);
        Assert.Single(frames);
        Assert.True(frames[0].EndOfFrame);
        uhci.Write(0x00, 1u << 12);                         // UART_RX_BRK_EOF_EN
        frames = uhci.Decode([9], false, false);
        Assert.False(Assert.Single(frames).EndOfFrame);
        frames = uhci.Decode([], false, true);
        Assert.Empty(Assert.Single(frames).Data);           // the break closes the frame begun before it
        Assert.True(frames[0].EndOfFrame);
    }

    [Fact(DisplayName = "ESP32-S3: the touch scan raises TOUCH_ACTIVE and TOUCH_INACTIVE as RTC_CORE interrupts and wakes the chip from deep sleep through the sleep pad")]
    public void TouchScanAndWake()
    {
        var rtc = new RtcControl();
        bool touching = false;
        rtc.TouchReading = pad => 6 == pad && touching ? RtcControl.TouchUntouched + 5000 : RtcControl.TouchUntouched;
        EspDevice device = rtc;
        rtc.Write(0x110, 1u << (10 + 6));                   // TOUCH_SCAN_PAD_MAP: pad 6
        rtc.Write(0x108, 100);                              // TOUCH_SLEEP_CYCLES
        rtc.Write(0x864 + 4 * 5, 2000);                     // SENS_SAR_TOUCH_THRES6
        rtc.Write(0x10C, 1u << 13);                         // TOUCH_SLP_TIMER_EN
        rtc.Write(0x138, 1u << 7 | 1u << 8);                // INT_ENA_W1TS: TOUCH_ACTIVE, TOUCH_INACTIVE
        // A scan of one pad: 100 cycles of the slow clock, the setup, and the reading's time at 17.7 MHz.
        ulong Scan() => 100 + (ulong)Math.Ceiling((116e-6 + rtc.TouchReading(6) / 17.7e6) * rtc.SlowClockHz);
        void EndScan() => device.Tick(Scan() + 2);
        device.Tick(1);
        Assert.InRange(device.NextDeadline!.Value, Scan() - 2, Scan());
        EndScan();
        Assert.Equal(0ul, device.InterruptSources);
        touching = true;
        EndScan();
        Assert.Equal(1u << 7, rtc.Read(0x48) & (3u << 7)); // INT_ST: TOUCH_ACTIVE
        Assert.Equal(1ul, device.InterruptSources);
        Assert.Equal(1u << 6, rtc.Read(0x89C) & 0x7FFE);    // SENS_SAR_TOUCH_CHN_ST: pad 6 active
        Assert.Equal(6u, (rtc.Read(0x8A0) >> 22) & 0xF);    // TOUCH_SCAN_CURR
        rtc.Write(0x4C, ~0u);
        touching = false;
        EndScan();
        Assert.Equal(1u << 8, rtc.Read(0x48) & (3u << 7));  // TOUCH_INACTIVE
        rtc.Write(0x4C, ~0u);
        // Deep sleep with touch wakeup from sleep pad 6.
        rtc.Write(0x13C, ~0u);
        rtc.Write(0x88, 1u << 20);                          // PD_EN: the RTC peripherals powered down, so only the sleep pad wakes
        rtc.Write(0x114, 6u << 27 | 2000);                  // TOUCH_SLP_PAD 6, TOUCH_SLP_TH 2000
        rtc.Write(0x3C, 1u << (15 + 8));                    // RTC_TOUCH_TRIG_EN
        rtc.Write(0x90, 1u << 31);                          // DG_WRAP_PD_EN: deep sleep
        rtc.Write(0x18, 1u << 31);                          // SLEEP_EN
        Assert.True(rtc.Sleeping && rtc.DeepSleep);
        Assert.InRange(device.NextDeadline!.Value, 1ul, Scan());
        EndScan();
        Assert.True(rtc.Sleeping);
        touching = true;
        EndScan();
        Assert.Equal(RtcControl.TouchUntouched + 5000, rtc.Read(0x8DC)); // SENS_SAR_TOUCH_SLP_STATUS
        Assert.False(rtc.Sleeping);
        Assert.Equal(RtcControl.ResetDeepSleep, rtc.ResetRequest);
        Assert.Equal(1u << 8, rtc.Read(0x130));             // SLP_WAKEUP_CAUSE: touch
        Assert.Equal(6u, (rtc.Read(0x8A0) >> 22) & 0xF);
    }
}
