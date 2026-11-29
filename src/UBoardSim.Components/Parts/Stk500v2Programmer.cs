// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Atmel application note AVR068, "STK500 Communication Protocol" (STK500v2): the message format and the
// ISP commands; avrdude's "wiring" programmer, which the Arduino IDE uses to upload to an Arduino Mega 2560.

namespace UBoardSim.Components;

/// <summary>
/// The computer side of an upload to a board with an STK500v2 boot loader (the Arduino Mega 2560's), as the Arduino
/// IDE does it with avrdude: it resets the board (the USB serial adapter pulses RESET when the port opens), waits
/// 100 ms, signs on, enters programming mode, reads the signature, writes the image page by page, reads it back to
/// verify it, and leaves programming mode, after which the boot loader starts the program. The serial line is a
/// <see cref="SerialTerminal"/> on the board's TX and RX pins. Each message is
/// 0x1B, a sequence number, the body size (2 bytes), 0x0E, the body, and the XOR of the bytes before it; the
/// programmer waits for each answer, and fails if none comes within <see cref="AnswerTimeoutSeconds"/>.
/// </summary>
public sealed class Stk500v2Programmer
{
    private const byte MessageStart = 0x1B, Token = 0x0E, StatusOk = 0x00;
    private const byte CmdSignOn = 0x01, CmdLoadAddress = 0x06, CmdEnterProgmodeIsp = 0x10,
        CmdLeaveProgmodeIsp = 0x11, CmdProgramFlashIsp = 0x13, CmdReadFlashIsp = 0x14, CmdReadSignatureIsp = 0x1B;

    private readonly IBoard board;
    private readonly SerialTerminal terminal;
    private readonly Action resetBoard;
    private readonly List<byte> answer = [];
    private readonly Queue<(byte[] Body, Action<byte[]> Handle)> steps = new();
    private byte sequence;
    private int answerGeneration;
    private Action<byte[]>? handleAnswer;

    /// <param name="board">The board, for its time.</param>
    /// <param name="boardTx">The board's TX pin (D1 on a Mega).</param>
    /// <param name="boardRx">The board's RX pin (D0 on a Mega).</param>
    /// <param name="resetBoard">Pulses the board's RESET line, as the USB serial adapter does when the port opens.</param>
    /// <param name="baud">The boot loader's baud rate: 115200 for the Mega's.</param>
    public Stk500v2Programmer(IBoard board, IDigitalPin boardTx, IDigitalPin boardRx, Action resetBoard,
        int baud = 115200)
    {
        this.board = board;
        this.resetBoard = resetBoard;
        terminal = new SerialTerminal(board, boardTx, boardRx, baud);
        terminal.ByteReceived += Receive;
    }

    /// <summary>The bytes written in each CMD_PROGRAM_FLASH_ISP message: the ATmega2560's page, 256 bytes.</summary>
    public int PageBytes { get; init; } = 256;

    /// <summary>How long the programmer waits for an answer before it fails, in seconds.</summary>
    public double AnswerTimeoutSeconds { get; init; } = 1.0;

    /// <summary>The signature the boot loader reported, once it has.</summary>
    public byte[] Signature { get; } = new byte[3];

    /// <summary>True once the upload has ended: <see cref="Error"/> is null if it succeeded.</summary>
    public bool Finished { get; private set; }

    /// <summary>Why the upload failed, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>Raised when the upload ends, successfully or not.</summary>
    public event Action? Completed;

    /// <summary>
    /// Starts uploading <paramref name="image"/>, the flash contents from byte address 0. The simulation must run
    /// (the board's run loop) for the upload to proceed; <see cref="Finished"/> tells when it has ended.
    /// </summary>
    public void Upload(byte[] image)
    {
        int length = (image.Length + PageBytes - 1) / PageBytes * PageBytes;
        var padded = Enumerable.Repeat((byte)0xFF, length).ToArray();
        image.CopyTo(padded, 0);
        steps.Clear();
        Add([CmdSignOn], body => Expect(3 < body.Length && 'A' == body[3], "the boot loader did not sign on"));
        Add([CmdEnterProgmodeIsp, 200, 100, 25, 32, 0, 0x53, 3, 0xAC, 0x53, 0, 0], _ => { });
        for (byte index = 0; 3 > index; ++index)
        {
            byte signatureIndex = index;
            Add([CmdReadSignatureIsp, 4, 0x30, 0, signatureIndex, 0], body => Signature[signatureIndex] = body[2]);
        }
        for (int page = 0; length > page; page += PageBytes)
        {
            AddLoadAddress(page);
            var body = new List<byte>
            {
                CmdProgramFlashIsp, (byte)(PageBytes >> 8), (byte)PageBytes, 0xC1, 10, 0x40, 0x4C, 0x20, 0, 0,
            };
            body.AddRange(padded.Skip(page).Take(PageBytes));
            Add(body.ToArray(), _ => { });
        }
        for (int page = 0; length > page; page += PageBytes)
        {
            int start = page;
            AddLoadAddress(page);
            Add([CmdReadFlashIsp, (byte)(PageBytes >> 8), (byte)PageBytes, 0x20], body =>
            {
                for (int index = 0; PageBytes > index; ++index)
                {
                    if (body[2 + index] != padded[start + index])
                    {
                        Fail($"verification failed at byte address 0x{start + index:X}");
                        return;
                    }
                }
            });
        }
        Add([CmdLeaveProgmodeIsp, 1, 1], _ => { });

        Finished = false;
        Error = null;
        sequence = 0;
        resetBoard();
        board.Schedule(0.1, Next);
    }

    /// <summary>CMD_LOAD_ADDRESS with the word address of <paramref name="byteAddress"/>, with bit 31 set above 64 KB as
    /// avrdude sets it (AVR068: the programmer must load the extended address). The Mega's boot loader takes the full
    /// 32-bit word address and shifts bit 31 out.</summary>
    private void AddLoadAddress(int byteAddress)
    {
        uint word = (uint)byteAddress >> 1;
        if (0x10000 <= byteAddress)
        {
            word |= 0x80000000;
        }
        Add([CmdLoadAddress, (byte)(word >> 24), (byte)(word >> 16), (byte)(word >> 8), (byte)word], _ => { });
    }

    private void Add(byte[] body, Action<byte[]> handle) => steps.Enqueue((body, handle));

    private void Expect(bool condition, string error)
    {
        if (!condition)
        {
            Fail(error);
        }
    }

    private void Fail(string error)
    {
        if (Finished)
        {
            return;
        }
        Error = error;
        Finished = true;
        steps.Clear();
        handleAnswer = null;
        Completed?.Invoke();
    }

    /// <summary>Sends the next message, or ends the upload when none is left.</summary>
    private void Next()
    {
        if (Finished)
        {
            return;
        }
        if (0 == steps.Count)
        {
            Finished = true;
            Completed?.Invoke();
            return;
        }
        var (body, handle) = steps.Dequeue();
        ++sequence;
        var message = new List<byte> { MessageStart, sequence, (byte)(body.Length >> 8), (byte)body.Length, Token };
        message.AddRange(body);
        message.Add(message.Aggregate((byte)0, (sum, value) => (byte)(sum ^ value)));
        answer.Clear();
        handleAnswer = handle;
        foreach (byte value in message)
        {
            terminal.Send(value);
        }
        int generation = ++answerGeneration;
        double sendSeconds = message.Count * 10.0 / terminal.Baud;
        board.Schedule(sendSeconds + AnswerTimeoutSeconds, () =>
        {
            if (generation == answerGeneration && !Finished)
            {
                Fail($"no answer to command 0x{body[0]:X2}");
            }
        });
    }

    /// <summary>Collects an answer: when it is complete and its checksum and status are right, takes the next step.</summary>
    private void Receive(byte value)
    {
        if (null == handleAnswer)
        {
            return;
        }
        if (0 == answer.Count && MessageStart != value)
        {
            return;
        }
        answer.Add(value);
        if (5 > answer.Count)
        {
            return;
        }
        int size = (answer[2] << 8) | answer[3];
        if (answer.Count < 6 + size)
        {
            return;
        }
        var handle = handleAnswer;
        handleAnswer = null;
        ++answerGeneration;
        byte checksum = answer.Take(5 + size).Aggregate((byte)0, (sum, part) => (byte)(sum ^ part));
        byte[] body = answer.Skip(5).Take(size).ToArray();
        if (sequence != answer[1] || Token != answer[4] || checksum != answer[5 + size])
        {
            Fail("a malformed answer");
            return;
        }
        if (2 > body.Length || StatusOk != body[1])
        {
            Fail($"command 0x{body[0]:X2} failed");
            return;
        }
        handle(body);
        Next();
    }
}
