// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.Concurrent;
using System.Text;
using UBoardSim.Esp32.Bluetooth;

namespace UBoardSim.Tests;

/// <summary>An ESP32 board on USB as a simulated board's Bluetooth radio, with a stand-in for the board that answers as
/// tools/bluetooth_radio does.</summary>
public class RadioBoardTests
{
    /// <summary>The port, with the radio's program and a controller behind it. It gives what it sends a few bytes at a
    /// time.</summary>
    private sealed class PretendPort(BleAir air, bool isRadio, int missesGreetings = 0) : Stream
    {
        private readonly BleController controller = new(air, [1, 2, 3, 4, 5, 6]);
        private readonly BlockingCollection<byte> toComputer = [];
        private int greetings;

        public List<byte[]> Commands { get; } = [];

        private void Answer(byte mark, params ReadOnlySpan<byte> bytes)
        {
            foreach (byte value in (byte[])[mark, 1, 2, 3, 4, .. bytes])
            {
                toComputer.Add(value);
            }
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> packet)
        {
            if ((byte)'V' == packet[0])
            {
                if (missesGreetings < ++greetings)
                {
                    Answer(isRadio ? (byte)0xA7 : (byte)'?', "uBoardSim Bluetooth radio 1; a pretend board; lost 0\r\n"u8);
                }
                return;
            }
            Commands.Add(packet.ToArray());
            Answer(0xA6);
            controller.Send(packet);
            Pass();
        }

        /// <summary>Sends what the controller has.</summary>
        public void Pass()
        {
            while (controller.TryReceive(out byte[] answer))
            {
                Answer(0xA5, answer);
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!toComputer.TryTake(out buffer[offset], Timeout.Infinite))
            {
                return 0;
            }
            int read = 1;
            while (Math.Min(count, 3) > read && toComputer.TryTake(out buffer[offset + read]))
            {
                ++read;
            }
            return read;
        }

        protected override void Dispose(bool disposing)
        {
            if (!toComputer.IsAddingCompleted)
            {
                toComputer.CompleteAdding();
            }
            base.Dispose(disposing);
        }

        public override void Flush()
        {
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static byte[] Next(RadioBoard radio)
    {
        byte[]? packet = null;
        Assert.True(SpinWait.SpinUntil(() => radio.TryReceive(out packet!), 5000));
        return packet!;
    }

    [Fact(DisplayName = "Bluetooth radio board: it is greeted until it answers, reset before the program's commands, and passes commands, events, and data whole")]
    public async Task Passes()
    {
        var air = new BleAir();
        var port = new PretendPort(air, true, 2);
        using var radio = new RadioBoard(port);
        radio.Send([1, 0x01, 0x10, 0]); // Read Local Version, before the board has answered
        Assert.Equal("a pretend board; lost 0", await radio.Description.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        // The reset's own answer is not the program's.
        Assert.Equal([4, 0x0E, 0x0C, 5, 0x01, 0x10, 0], Next(radio)[..7]);
        Assert.Equal([1, 0x03, 0x0C, 0], port.Commands[0]);

        // A phone connects, and writes 20 bytes.
        radio.Send([1, 0x01, 0x0C, 8, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x3F]); // Set Event Mask: LE's events too
        Assert.Equal([4, 0x0E, 4, 5, 0x01, 0x0C, 0], Next(radio));
        radio.Send([1, 0x0A, 0x20, 1, 1]); // LE Set Advertising Enable
        Assert.Equal([4, 0x0E, 4, 5, 0x0A, 0x20, 0], Next(radio));
        var phone = new BleHost(air, [9, 9, 9, 9, 9, 0xC9]);
        var connecting = phone.Connect(BleAddress.From([1, 2, 3, 4, 5, 6], false));
        double now = 0;
        void Run(double seconds)
        {
            for (double end = now + seconds; end > now; now += 0.001)
            {
                foreach (var member in air.Members)
                {
                    member.Run(now);
                }
                phone.Run(now);
            }
            port.Pass();
        }
        Run(3);
        var connection = await connecting.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal([4, 0x3E], Next(radio)[..2]);
        connection.WriteWithoutResponse(5, Encoding.ASCII.GetBytes(new string('x', 20)));
        Run(0.5);
        byte[] data;
        do
        {
            data = Next(radio);
        }
        while (2 != data[0]);
        Assert.Equal(5 + 4 + 3 + 20, data.Length);
        Assert.Equal([0x52, 5, 0], data[9..12]);
    }

    [Fact(DisplayName = "Bluetooth radio board: a board that runs something else is refused, and one that is unplugged is reported")]
    public async Task NotARadio()
    {
        using (var other = new RadioBoard(new PretendPort(new BleAir(), false), TimeSpan.FromMilliseconds(700)))
        {
            var refused = await Assert.ThrowsAsync<IOException>(() => other.Description);
            Assert.Contains("does not run", refused.Message);
        }
        var port = new PretendPort(new BleAir(), true);
        using var radio = new RadioBoard(port);
        var lost = new TaskCompletionSource();
        radio.Lost += lost.SetResult;
        await radio.Description.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        port.Dispose();
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }
}
