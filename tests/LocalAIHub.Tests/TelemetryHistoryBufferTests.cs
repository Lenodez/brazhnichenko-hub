using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public sealed class TelemetryHistoryBufferTests
{
    [Fact]
    public void Push_OverwritesOldestWhenOverCapacity()
    {
        var buf = new TelemetryHistoryBuffer(3);
        buf.Push(10);
        buf.Push(20);
        buf.Push(30);
        buf.Push(40);

        Assert.Equal(3, buf.Count);
        Assert.Equal([20, 30, 40], buf.GetOrderedValues());
        Assert.Equal(20, buf.Min);
        Assert.Equal(40, buf.Max);
        Assert.Equal(40, buf.Latest);
    }

    [Fact]
    public void ComputeSparklinePoints_StaysWithinBounds()
    {
        var buf = new TelemetryHistoryBuffer(5);
        buf.Push(0);
        buf.Push(50);
        buf.Push(100);

        var pts = buf.ComputeSparklinePoints(100, 24, 0, 100, padY: 2);
        Assert.Equal(3, pts.Count);
        Assert.All(pts, p =>
        {
            Assert.InRange(p.X, 0, 100);
            Assert.InRange(p.Y, 2, 22);
        });
        // Highest value (100) should have lowest Y (top of canvas = padY = 2)
        Assert.Equal(2, pts[^1].Y, 3);
        // Lowest value (0) should have highest Y (bottom of canvas = 22)
        Assert.Equal(22, pts[0].Y, 3);
    }
}
