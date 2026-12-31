// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>What uCSim's Cache panel shows of the ESP32-C3's and the RP2040's caches.</summary>
public class UcsimCacheTests
{
    private static IProcessor Loaded(string id, string source)
    {
        var processor = ProcessorCatalog.Create(id)!;
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => $"{message.LineNumber}: {message.Text}")));
        processor.Load(program);
        return processor;
    }

    [Fact(DisplayName = "uCSim cache: a loop on the ESP32-C3 misses once for its line of 32 bytes, and hits from then on; Step Back takes the reads back")]
    public void LoopHits()
    {
        var processor = Loaded("rv32imc", """
                    .global main
            main:   li   a0, 10
            loop:   addi a0, a0, -1
                    bnez a0, loop
                    ret
            """);
        var cache = processor.Cache!;
        Assert.Equal("16 KB for the program and its constants in flash: 64 sets, each with 8 lines of 32 bytes", cache.Text);
        Assert.Null(cache.LineAt(1, 0));
        processor.Step();
        Assert.Equal(new CacheRead(0x4200_0020, false, 1, 0), Assert.Single(processor.Cache!.Last));
        Assert.Equal(0x4200_0020u, processor.Cache.LineAt(1, 0)?.Address);
        Assert.Equal("set 1, byte 0, tag 0x84000", cache.PlaceOf(0x4200_0020));
        processor.Step();
        Assert.True(Assert.Single(processor.Cache.Last).Hit);
        Assert.True(processor.StepBack());
        Assert.Equal((1, 1), (processor.Cache.Reads, processor.Cache.Misses));
        processor.Run(1000);
        Assert.Equal((22, 1), (processor.Cache.Reads, processor.Cache.Misses));
    }

    [Fact(DisplayName = "uCSim cache: nine constants 2 KB apart do not fit in a set of the ESP32-C3's eight lines, and miss each time around")]
    public void SetOverflows()
    {
        const string Rounds = """
                    .global main
                    .section .rodata
            table:  .space 2048 * 9
                    .text
            main:   li   a3, 3
            again:  la   a0, table
                    li   a1, COUNT
                    li   a2, 2048
            next:   lw   zero, 0(a0)
                    add  a0, a0, a2
                    addi a1, a1, -1
                    bnez a1, next
                    addi a3, a3, -1
                    bnez a3, again
                    ret
            """;
        long Misses(int count)
        {
            var processor = Loaded("rv32imc", Rounds.Replace("COUNT", count.ToString()));
            processor.Run(10_000);
            return processor.Cache!.Misses;
        }
        long eight = Misses(8), nine = Misses(9);
        Assert.InRange(eight, 9, 10);   // eight constants, and the program's lines
        Assert.Equal(eight - 8 + 27, nine);
    }

    [Fact(DisplayName = "uCSim cache: the RP2040's cache reads its lines of 8 bytes a word at a time")]
    public void Rp2040Words()
    {
        var processor = Loaded("cortex-m0plus", """
                    .syntax unified
                    .thumb
                    .global main
                    .thumb_func
            main:   movs r0, #3
            loop:   subs r0, #1
                    bne  loop
                    bx   lr
            """);
        Assert.Equal((1024, 2, 8), (processor.Cache!.Sets, processor.Cache.Ways, processor.Cache.LineSize));
        processor.Step();
        var read = processor.Cache.Last[0];
        Assert.False(read.Hit);
        Assert.Equal("first word", processor.Cache.LineAt(read.Set, read.Way!.Value)?.Note);
        processor.Run(1000);
        Assert.Equal("", processor.Cache.LineAt(read.Set, read.Way.Value)?.Note);
        Assert.InRange(processor.Cache.Misses, 2, 3);
        Assert.True(processor.Cache.Reads > processor.Cache.Misses);
    }

    [Theory(DisplayName = "uCSim cache: the 68HC11 and the ATmega328P have none")]
    [InlineData("hc11")]
    [InlineData("avr")]
    public void NoCache(string id) => Assert.Null(ProcessorCatalog.Create(id)!.Cache);
}
