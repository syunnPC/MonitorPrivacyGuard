using MonitorPrivacyGuard.Models;

namespace MonitorPrivacyGuard.Tests;

[TestClass]
public sealed class NativeRectTests
{
    [TestMethod]
    public void WidthAndHeight_ReturnExpectedValues()
    {
        NativeRect rect = new(10, 20, 60, 50);

        Assert.AreEqual(50, rect.Width);
        Assert.AreEqual(30, rect.Height);
    }

    [TestMethod]
    public void WidthAndHeight_AreClampedToZeroForInvertedBounds()
    {
        NativeRect rect = new(20, 15, 10, 5);

        Assert.AreEqual(0, rect.Width);
        Assert.AreEqual(0, rect.Height);
        Assert.IsTrue(rect.IsEmpty);
    }

    [TestMethod]
    public void Intersect_ReturnsOverlapWhenRectanglesIntersect()
    {
        NativeRect first = new(0, 0, 100, 100);
        NativeRect second = new(50, 10, 120, 80);

        NativeRect intersection = NativeRect.Intersect(first, second);

        Assert.AreEqual(new NativeRect(50, 10, 100, 80), intersection);
        Assert.IsFalse(intersection.IsEmpty);
    }

    [TestMethod]
    public void Intersect_ReturnsEmptyWhenRectanglesOnlyTouch()
    {
        NativeRect first = new(0, 0, 100, 100);
        NativeRect second = new(100, 0, 200, 50);

        NativeRect intersection = NativeRect.Intersect(first, second);

        Assert.AreEqual(NativeRect.Empty, intersection);
        Assert.IsTrue(intersection.IsEmpty);
    }

    [TestMethod]
    public void EqualityOperatorsAndToString_WorkAsExpected()
    {
        NativeRect first = new(10, 20, 40, 70);
        NativeRect same = new(10, 20, 40, 70);
        NativeRect different = new(10, 20, 41, 70);

        Assert.IsTrue(first == same);
        Assert.IsTrue(first.Equals(same));
        Assert.IsTrue(first != different);
        Assert.AreEqual("10,20,30x50", first.ToString());
    }
}
