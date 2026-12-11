// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// A Plantower PMSA003I particulate matter sensor on I2C (address 0x12), as on Adafruit's PMSA003I breakout. Each read
/// transfer returns the sensor's 32-byte frame from its start: "BM", the frame length 28, twelve big-endian 16-bit
/// values (PM1.0, PM2.5, and PM10 in µg/m³ as standard particles, the same three in the atmospheric environment, then
/// the counts per 0.1 L of particles larger than 0.3, 0.5, 1.0, 2.5, 5.0, and 10 µm), a reserved word, and the
/// checksum (the sum of the first 30 bytes), as Adafruit's PM25 drivers parse it. The standard-particle and
/// environment concentrations are both the values set here; the sensor's own correction between them, its version and
/// error byte (read as 0), its once-a-second update, and its fan are not modeled.
/// </summary>
public sealed class Pmsa003i : II2cDevice
{
    readonly byte[] frame = new byte[32];
    int index;

    public byte Address { get; }

    /// <summary>The mass concentrations of PM1.0, PM2.5, and PM10, in µg/m³.</summary>
    public (double Pm1, double Pm25, double Pm10) Concentration { get; set; } = (5, 8, 10);

    /// <summary>The counts per 0.1 L of particles larger than 0.3, 0.5, 1.0, 2.5, 5.0, and 10 µm.</summary>
    public double[] Counts { get; } = [900, 270, 50, 6, 2, 0];

    public Pmsa003i(byte address = 0x12) => Address = address;

    public bool Connect(bool read)
    {
        if (read)
        {
            index = 0;
            Build();
        }
        return true;
    }

    public bool Write(byte value) => true;

    public byte Read(bool ack) => frame[index++ % frame.Length];

    public void Stop()
    {
    }

    static ushort Word(double value) => (ushort)Math.Clamp(Math.Round(value), 0, ushort.MaxValue);

    void Build()
    {
        frame[0] = 0x42;
        frame[1] = 0x4D;
        ushort[] values =
        [
            28,
            Word(Concentration.Pm1), Word(Concentration.Pm25), Word(Concentration.Pm10),
            Word(Concentration.Pm1), Word(Concentration.Pm25), Word(Concentration.Pm10),
            .. Counts.Select(Word),
            0,
        ];
        for (int i = 0; values.Length > i; ++i)
        {
            frame[2 + 2 * i] = (byte)(values[i] >> 8);
            frame[3 + 2 * i] = (byte)values[i];
        }
        int sum = 0;
        for (int i = 0; 30 > i; ++i) sum += frame[i];
        frame[30] = (byte)(sum >> 8);
        frame[31] = (byte)sum;
    }
}
