// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// A Plantower PMSA003I particulate matter sensor on I2C (address 0x12), as on Adafruit's PMSA003I breakout. Each read
/// transfer returns the sensor's 32-byte frame from its start: "BM", the frame length 28, twelve big-endian 16-bit
/// values (PM1.0, PM2.5, and PM10 in µg/m³ as standard particles, the same three in the atmospheric environment, then
/// the counts per 0.1 L of particles larger than 0.3, 0.5, 1.0, 2.5, 5.0, and 10 µm), the version (0x97) and error (0) bytes, and
/// the checksum (the sum of the first 30 bytes), as Adafruit's PM25 drivers parse it. The standard-particle and
/// environment concentrations are both the values set here; the sensor's own correction between them and its fan are not modeled.
/// The frame changes once a second. With <see cref="SpoilsReads"/> set,
/// some reads fail as a real sensor's do.
/// </summary>
public sealed class Pmsa003i : II2cDevice
{
    readonly byte[] frame = new byte[32];
    int index;

    // About 3.6 % of the reads of a real sensor on a Feather ESP32-S3 TFT failed with five other boards on its cables (1.4 %
    // alone): one in nine of those was not answered,
    // and in the others the sensor released SDA partway, so that the rest of the frame read as ones.
    const double SpoiledShare = 0.036, UnansweredShare = 1.0 / 9;
    readonly Random random = new(0x12);
    int sentBits = int.MaxValue;

    public byte Address { get; }

    /// <summary>The mass concentrations of PM1.0, PM2.5, and PM10, in µg/m³.</summary>
    public (double Pm1, double Pm25, double Pm10) Concentration { get; set; } = (5, 8, 10);

    /// <summary>The counts per 0.1 L of particles larger than 0.3, 0.5, 1.0, 2.5, 5.0, and 10 µm.</summary>
    public double[] Counts { get; } = [900, 270, 50, 6, 2, 0];

    /// <summary>Whether some reads fail: unanswered, or cut short, so that the checksum is wrong.</summary>
    public bool SpoilsReads { get; set; }

    // How long after power-up a real sensor first answers, in seconds.
    const double StartSeconds = 0.95;
    readonly Func<double>? now;

    // How often a real sensor's frame changes, in seconds (tools/measurements/feather_i2c_boards).
    const double UpdateSeconds = 1.018;
    double updates = double.NaN;
    double poweredAt;

    // The version and error bytes a real sensor sends.
    const ushort VersionAndError = 0x9700;

    /// <param name="now">The time in seconds; without it the sensor answers from the start.</param>
    public Pmsa003i(byte address = 0x12, Func<double>? now = null)
    {
        Address = address;
        this.now = now;
    }

    /// <summary>The supply came on: the sensor answers after <see cref="StartSeconds"/>.</summary>
    public void PowerOn()
    {
        poweredAt = now?.Invoke() ?? 0;
        updates = double.NaN;
    }

    public bool Connect(bool read)
    {
        if (StartSeconds > now?.Invoke() - poweredAt) return false;
        if (read)
        {
            index = 0;
            sentBits = int.MaxValue;
            if (SpoilsReads && SpoiledShare > random.NextDouble())
            {
                if (UnansweredShare > random.NextDouble()) return false;
                sentBits = random.Next(8 * frame.Length);
            }
            double update = Math.Floor(((now?.Invoke() ?? 0) - poweredAt - StartSeconds) / UpdateSeconds);
            if (null == now || update != updates) Build();
            updates = update;
        }
        return true;
    }

    public bool Write(byte value) => true;

    public byte Read(bool ack)
    {
        int sent = Math.Clamp(sentBits - 8 * index, 0, 8);
        return (byte)(frame[index++ % frame.Length] | 0xFF >> sent);
    }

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
            VersionAndError,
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
