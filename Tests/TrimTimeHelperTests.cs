using VTMediaConvert.Helpers;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class TrimTimeHelperTests
{
    [TestMethod]
    public void Format_UsesHoursOnlyWhenNeeded()
    {
        Assert.AreEqual("01:23.500", TrimTimeHelper.Format(83.5));
        Assert.AreEqual("1:01:01.000", TrimTimeHelper.Format(3661));
        Assert.AreEqual("00:00.000", TrimTimeHelper.Format(-5));
    }

    [TestMethod]
    [DataRow("90", 90.0)]
    [DataRow("83,5", 83.5)]
    [DataRow("1:30", 90.0)]
    [DataRow("01:23.500", 83.5)]
    [DataRow("1:02:03.5", 3723.5)]
    public void TryParse_AcceptsCommonTimeShapes(string text, double expected)
    {
        Assert.IsTrue(TrimTimeHelper.TryParse(text, out double seconds));
        Assert.AreEqual(expected, seconds, 0.0005);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("abc")]
    [DataRow("1:2:3:4")]
    [DataRow("-5")]
    [DataRow("1:-5")]
    public void TryParse_RejectsInvalidInput(string text) =>
        Assert.IsFalse(TrimTimeHelper.TryParse(text, out _));
}
