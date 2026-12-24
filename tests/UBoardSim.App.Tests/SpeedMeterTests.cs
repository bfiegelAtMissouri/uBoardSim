// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.App.Tests;

public class SpeedMeterTests
{
    /// <summary>The status line at each second of a run whose speed in that second is given.</summary>
    private static List<string> Texts(params double[] speeds)
    {
        var meter = new SpeedMeter();
        meter.Restart(0, 0);
        double seconds = 0;
        var texts = new List<string>();
        for (int i = 0; speeds.Length > i; ++i)
        {
            seconds += speeds[i];
            Assert.True(meter.Sample((i + 1) * 1000, seconds));
            texts.Add(meter.Text(seconds));
        }
        return texts;
    }

    [Fact(DisplayName = "Speed: a run that keeps up, with a slow second now and then, shows its time only")]
    public void KeepingUp() => Assert.Equal(["0:01", "0:02", "0:02", "0:03", "0:04", "0:05"], Texts(1, 1, 0.8, 1, 1, 1.02));

    [Fact(DisplayName = "Speed: a slow run that swings between 20 and 80 % shows one steady number")]
    public void Swinging()
    {
        var texts = Texts(Enumerable.Range(0, 30).Select(i => 0 == i % 2 ? 0.45 : 0.75).ToArray());
        Assert.DoesNotContain("%", texts[1]);
        Assert.All(texts.Skip(3), text => Assert.EndsWith(", about 60 % of real time", text));
    }

    [Fact(DisplayName = "Speed: the number goes away when the run keeps up again")]
    public void Recovers()
    {
        var texts = Texts(0.5, 0.5, 0.5, 0.5, 0.5, 1, 1, 1, 1, 1, 1);
        Assert.EndsWith("about 50 % of real time", texts[4]);
        Assert.Equal("0:08", texts[^1]);
    }

    [Fact(DisplayName = "Speed: an hour is written with its minutes and seconds")]
    public void Hours() => Assert.Equal("1:02:03", new SpeedMeter().Text(3723.9));
}
