using System.IO;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public static class TestDataIsolation
{
    private static string? _root;

    [AssemblyInitialize]
    public static void RedirectUserData(TestContext _)
    {
        _root = Directory.CreateTempSubdirectory("vt-test-data-").FullName;
        AppPaths.RootOverride = _root;
    }

    [AssemblyCleanup]
    public static void DeleteRedirectedData()
    {
        try { if (_root is not null) Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
