using MonitorPrivacyGuard.Services;

namespace MonitorPrivacyGuard.Tests;

[TestClass]
public sealed class ExecutablePathComparerTests
{
    [TestMethod]
    public void Equals_ReturnsTrue_ForSamePathIgnoringCaseAndTrailingSeparators()
    {
        const string firstPath = @"C:\Program Files\MonitorPrivacyGuard\app.exe\";
        const string secondPath = @"c:\program files\monitorprivacyguard\APP.EXE";

        bool areEqual = ExecutablePathComparer.Equals(firstPath, secondPath);

        Assert.IsTrue(areEqual);
    }

    [TestMethod]
    public void Equals_ReturnsFalse_ForDifferentPaths()
    {
        const string firstPath = @"C:\Apps\Guard\app.exe";
        const string secondPath = @"C:\Apps\Guard\other.exe";

        bool areEqual = ExecutablePathComparer.Equals(firstPath, secondPath);

        Assert.IsFalse(areEqual);
    }

    [TestMethod]
    public void NormalizeForComparison_ReturnsEmpty_ForNullOrWhitespace()
    {
        Assert.AreEqual(string.Empty, ExecutablePathComparer.NormalizeForComparison(null!));
        Assert.AreEqual(string.Empty, ExecutablePathComparer.NormalizeForComparison("   "));
    }

    [TestMethod]
    public void NormalizeForComparison_ReturnsTrimmedInput_WhenPathIsInvalid()
    {
        const string invalidPath = "  C:\\Apps\\Bad\0Path.exe  ";

        string normalized = ExecutablePathComparer.NormalizeForComparison(invalidPath);

        Assert.AreEqual("C:\\Apps\\Bad\0Path.exe", normalized);
    }
}
