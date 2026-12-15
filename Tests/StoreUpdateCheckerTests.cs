using System.IO;
using System.Net;
using System.Net.Http;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class StoreUpdateCheckerTests
{
    [TestMethod]
    public async Task NewerStoreVersion_IsReportedWithDownloadPageOnTrustedSite()
    {
        var checker = CreateChecker("""{"success":true,"all_checked":[{"id":6,"latest_version_name":"1.0.30","apk_url":"https://evil.example/x.exe"}]}""");

        var release = await checker.CheckAsync(new Version(1, 0, 29, 0));

        Assert.IsNotNull(release);
        Assert.AreEqual("1.0.30", release.Version);
        Assert.AreEqual("https://file.vppdangngoan.shop/ung-dung?id=6", release.PageUrl);
    }

    [TestMethod]
    [DataRow("1.0.29")]
    [DataRow("1.0.20")]
    [DataRow("v1.0.29")]
    public async Task SameOrOlderStoreVersion_IsNotAnUpdate(string storeVersion)
    {
        var checker = CreateChecker($$"""{"success":true,"all_checked":[{"id":6,"latest_version_name":"{{storeVersion}}"}]}""");

        Assert.IsNull(await checker.CheckAsync(new Version(1, 0, 29, 0)));
    }

    [TestMethod]
    [DataRow("""{"success":false}""")]
    [DataRow("""{"success":true,"all_checked":[]}""")]
    [DataRow("""{"success":true,"all_checked":[{"id":6,"latest_version_name":"moi nhat"}]}""")]
    [DataRow("<html>bao tri</html>")]
    public async Task UnusableResponse_ThrowsInsteadOfClaimingUpToDate(string body)
    {
        var checker = CreateChecker(body);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => checker.CheckAsync(new Version(1, 0, 29, 0)));
    }

    private static StoreUpdateChecker CreateChecker(string body) => new(new HttpClient(new StubHandler(body)));

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}
