using System.IO;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public class TestDataIsolationTests
{
    [TestMethod]
    public void TestRunNeverUsesTheRealUserDataFolders()
    {
        string roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VTMediaConvert");
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VTMediaConvert");
        string[] paths = [UserSettingsStore.SettingsPath, UserSettingsStore.UserPresetsPath, new ConversionQueueStore().FilePath];

        foreach (string path in paths)
        {
            Assert.IsFalse(path.StartsWith(roaming, StringComparison.OrdinalIgnoreCase), path);
            Assert.IsFalse(path.StartsWith(local, StringComparison.OrdinalIgnoreCase), path);
        }
    }
}
