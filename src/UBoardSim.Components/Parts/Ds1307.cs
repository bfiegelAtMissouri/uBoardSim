// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: DS1307 64 x 8, Serial, I2C Real-Time Clock data sheet (Maxim Integrated 19-5323).

namespace UBoardSim.Components;

/// <summary>
/// A DS1307 real-time clock (Maxim) on I2C, address 0x68. Its time registers (0x00 to 0x06: seconds with the
/// clock-halt bit, minutes, hours in 24-hour or 12-hour mode, day of the week, date, month, and year 00 to 99 for 2000
/// to 2099), the control register (0x07), and 56 bytes of RAM (0x08 to 0x3F) are modeled; the register address wraps
/// from 0x3F to 0x00. The clock keeps time from <see cref="Now"/>: it starts at the computer's local time and runs
/// unless the clock-halt bit is set. As on the chip, the time is copied to the registers at the start of each read,
/// and writing the time registers sets the clock when the transfer ends. The square-wave output is not modeled.
/// </summary>
public sealed class Ds1307 : II2cDevice
{
    readonly byte[] registers = new byte[64];
    readonly Func<double> seconds;
    int pointer;
    bool expectPointer, timeWritten;
    DateTime setTime;
    double setAt;
    int setDayOfWeek;
    bool halted, twelveHour;

    /// <param name="seconds">The simulation's time in seconds.</param>
    public Ds1307(Func<double> seconds, DateTime? start = null)
    {
        this.seconds = seconds;
        setTime = start ?? DateTime.Now;
        setAt = seconds();
        setDayOfWeek = (int)setTime.DayOfWeek + 1;
    }

    public byte Address => 0x68;

    /// <summary>The clock's time now.</summary>
    public DateTime Now => halted ? setTime : setTime.AddSeconds(Math.Floor(seconds() - setAt));

    public bool Connect(bool read)
    {
        if (read)
        {
            Latch();
        }
        else
        {
            expectPointer = true;
        }
        return true;
    }

    public bool Write(byte value)
    {
        if (expectPointer)
        {
            expectPointer = false;
            pointer = value & 0x3F;
            return true;
        }
        if (7 > pointer)
        {
            if (!timeWritten)
            {
                Latch();
                timeWritten = true;
            }
        }
        registers[pointer] = value;
        pointer = (pointer + 1) & 0x3F;
        return true;
    }

    public byte Read(bool ack)
    {
        byte value = registers[pointer];
        pointer = (pointer + 1) & 0x3F;
        return value;
    }

    public void Stop()
    {
        if (timeWritten)
        {
            timeWritten = false;
            SetFromRegisters();
        }
    }

    static byte Bcd(int value) => (byte)(value / 10 << 4 | value % 10);

    static int FromBcd(int value) => (value >> 4) * 10 + (value & 0x0F);

    /// <summary>Copies the time into the time registers, in the hour mode last written.</summary>
    void Latch()
    {
        var now = Now;
        registers[0] = (byte)(Bcd(now.Second) | (halted ? 0x80 : 0));
        registers[1] = Bcd(now.Minute);
        if (twelveHour)
        {
            int hour = 0 == now.Hour % 12 ? 12 : now.Hour % 12;
            registers[2] = (byte)(0x40 | (12 <= now.Hour ? 0x20 : 0) | Bcd(hour));
        }
        else
        {
            registers[2] = Bcd(now.Hour);
        }
        int days = (int)Math.Floor((now.Date - setTime.Date).TotalDays);
        registers[3] = (byte)(((setDayOfWeek - 1 + days) % 7 + 7) % 7 + 1);
        registers[4] = Bcd(now.Day);
        registers[5] = Bcd(now.Month);
        registers[6] = Bcd(now.Year % 100);
    }

    /// <summary>Sets the clock from the time registers; a date that does not exist sets the first of its month.</summary>
    void SetFromRegisters()
    {
        halted = 0 != (registers[0] & 0x80);
        int second = Math.Min(59, FromBcd(registers[0] & 0x7F)), minute = Math.Min(59, FromBcd(registers[1] & 0x7F));
        int hour;
        twelveHour = 0 != (registers[2] & 0x40);
        if (twelveHour)
        {
            hour = FromBcd(registers[2] & 0x1F) % 12 + (0 != (registers[2] & 0x20) ? 12 : 0);
        }
        else
        {
            hour = FromBcd(registers[2] & 0x3F);
        }
        int year = 2000 + FromBcd(registers[6]), month = Math.Clamp(FromBcd(registers[5] & 0x1F), 1, 12);
        int day = Math.Clamp(FromBcd(registers[4] & 0x3F), 1, DateTime.DaysInMonth(year, month));
        setTime = new DateTime(year, month, day, Math.Min(23, hour), minute, second);
        setDayOfWeek = Math.Clamp(registers[3] & 7, 1, 7);
        setAt = seconds();
    }
}
