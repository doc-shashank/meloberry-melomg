using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Melomg.Application.Configuration;
using Melomg.Cli.Abstractions;
using Melomg.Cli.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Melomg.CliTests.TestCliHarness;

namespace Melomg.CliTests;

public sealed class NewCapabilitiesCliTests
{
    [Fact]
    public async Task ExtractDetectLabels_TightBounds_Contour_LeavesPngUnmaskedAndEmitsNormalizedCoords()
    {
        var root = CreateTempRoot();
        var appData = Path.Combine(root, "appdata");
        var outUnmasked = Path.Combine(root, "out_unmasked");
        var outDetect = Path.Combine(root, "out_detect");
        try
        {
            var pdfPath = Path.Combine(root, "diagram.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildSamplePdfBytes());

            var ingestC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["--json", "ingest", pdfPath, "--retain-db", "--offline"], ingestC, appData));
            using var ingestDoc = JsonDocument.Parse(ingestC.StandardOutput.Trim());
            string docId = ingestDoc.RootElement.GetProperty("data").GetProperty("id").GetString()!;

            // 1. Plain --no-masks extract
            var c1 = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["--json", "extract", $"{docId}#f1", "-o", outUnmasked, "--no-masks", "--offline"], c1, appData));
            using var d1 = JsonDocument.Parse(c1.StandardOutput.Trim());
            string png1 = d1.RootElement.GetProperty("data").GetProperty("artifacts")[0].GetProperty("outputImagePath").GetString()!;

            // 2. --detect-labels --meta --contour extract
            var c2 = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["--json", "extract", $"{docId}#f1", "-o", outDetect, "--detect-labels", "--meta", "--contour", "--offline"], c2, appData));
            using var d2 = JsonDocument.Parse(c2.StandardOutput.Trim());
            var art = d2.RootElement.GetProperty("data").GetProperty("artifacts")[0];
            string png2 = art.GetProperty("outputImagePath").GetString()!;
            string metaPath = art.GetProperty("metadataJsonPath").GetString()!;

            Assert.True(File.Exists(metaPath));
            // PNG bytes must be identical because --detect-labels must NOT modify pixels
            Assert.Equal(await File.ReadAllBytesAsync(png1), await File.ReadAllBytesAsync(png2));
            Assert.True(art.TryGetProperty("exactPixelBounds", out _));
        }
        finally
        {
            TryCleanup(root);
        }
    }

    [Fact]
    public async Task MaskPolygon_And_TextCaching_RoundTripCleanly()
    {
        var root = CreateTempRoot();
        var appData = Path.Combine(root, "appdata");
        try
        {
            var pdfPath = Path.Combine(root, "poly_text.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildSamplePdfBytes());

            var ingestC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["--json", "ingest", pdfPath, "--retain-db", "--offline"], ingestC, appData));
            using var ingestDoc = JsonDocument.Parse(ingestC.StandardOutput.Trim());
            string docId = ingestDoc.RootElement.GetProperty("data").GetProperty("id").GetString()!;

            // Add polygon mask
            var polyC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["--json", "mask", $"{docId}#f1", "add", "--polygon", "100,100;160,110;150,140;95,130", "--label", "Angled", "--style", "blur"], polyC, appData));
            using var polyDoc = JsonDocument.Parse(polyC.StandardOutput.Trim());
            var addedMask = polyDoc.RootElement.GetProperty("data").GetProperty("addedMask");
            Assert.Equal(4, addedMask.GetProperty("polygon").GetArrayLength());

            // Text extraction: first call populates SQLite cache, second call hits cache
            var t1 = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["--json", "text", docId, "--format", "json"], t1, appData));
            using var td1 = JsonDocument.Parse(t1.StandardOutput.Trim());
            Assert.False(td1.RootElement.GetProperty("data").GetProperty("fromCache").GetBoolean());

            var t2 = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["--json", "text", docId, "--format", "json"], t2, appData));
            using var td2 = JsonDocument.Parse(t2.StandardOutput.Trim());
            Assert.True(td2.RootElement.GetProperty("data").GetProperty("fromCache").GetBoolean());
        }
        finally
        {
            TryCleanup(root);
        }
    }

    [Fact]
    public async Task ConfigCli_And_HttpControlPanelHost_RoundTripAndEnforceCsrf()
    {
        var root = CreateTempRoot();
        var appData = Path.Combine(root, "appdata");
        try
        {
            // 1. CLI config get / set / reset / ui --no-wait
            var setC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["--json", "config", "set", "dpi=240", "tightBounds=true", "maskStyle=blur"], setC, appData));
            using (var doc = JsonDocument.Parse(setC.StandardOutput.Trim()))
            {
                var d = doc.RootElement.GetProperty("data");
                Assert.Equal(240, d.GetProperty("dpi").GetInt32());
                Assert.True(d.GetProperty("tightBounds").GetBoolean());
                Assert.Equal("blur", d.GetProperty("maskStyle").GetString());
            }

            var uiNoWaitC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["--json", "config", "ui", "--no-wait"], uiNoWaitC, appData));
            using (var doc = JsonDocument.Parse(uiNoWaitC.StandardOutput.Trim()))
            {
                var d = doc.RootElement.GetProperty("data");
                Assert.StartsWith("http://127.0.0.1:", d.GetProperty("url").GetString());
                Assert.False(d.GetProperty("running").GetBoolean());
            }

            // 2. Live localhost Control Panel HTTP server test
            using var provider = CliApplicationRunner.BuildServiceProvider(appData);
            var host = provider.GetRequiredService<IControlPanelHost>();
            var startRes = await host.StartAsync();
            Assert.True(startRes.IsSuccess, startRes.Error?.Description);

            await using var handle = startRes.Value;
            using var http = new HttpClient { BaseAddress = handle.BaseUrl };

            // GET / -> HTML containing CSRF token
            var htmlRes = await http.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, htmlRes.StatusCode);
            string html = await htmlRes.Content.ReadAsStringAsync();
            Assert.Contains("melomg Control Panel", html);
            var csrfMatch = Regex.Match(html, @"const CSRF = ""([0-9A-F]+)"";");
            Assert.True(csrfMatch.Success, "CSRF token must be embedded in Control Panel HTML.");
            string csrf = csrfMatch.Groups[1].Value;

            // GET /api/state -> reflects CLI-set defaults
            var stateJson = await http.GetStringAsync("/api/state");
            using (var sDoc = JsonDocument.Parse(stateJson))
            {
                Assert.Equal(240, sDoc.RootElement.GetProperty("defaults").GetProperty("dpi").GetInt32());
            }

            // POST without CSRF -> 403 Forbidden
            var forbiddenRes = await http.PostAsync("/api/defaults", new StringContent("{\"dpi\":300}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenRes.StatusCode);

            // POST with CSRF -> 200 OK & persisted
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/defaults")
            {
                Content = new StringContent("{\"dpi\":300,\"extractContour\":true}", Encoding.UTF8, "application/json")
            };
            req.Headers.Add("X-Melomg-Csrf", csrf);
            var okRes = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
            using (var rDoc = JsonDocument.Parse(await okRes.Content.ReadAsStringAsync()))
            {
                Assert.Equal(300, rDoc.RootElement.GetProperty("dpi").GetInt32());
                Assert.True(rDoc.RootElement.GetProperty("extractContour").GetBoolean());
            }

            // POST /api/defaults/reset with CSRF -> back to 150 DPI
            using var resetReq = new HttpRequestMessage(HttpMethod.Post, "/api/defaults/reset")
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
            resetReq.Headers.Add("X-Melomg-Csrf", csrf);
            var resetRes = await http.SendAsync(resetReq);
            Assert.Equal(HttpStatusCode.OK, resetRes.StatusCode);
            using (var rDoc = JsonDocument.Parse(await resetRes.Content.ReadAsStringAsync()))
            {
                Assert.Equal(150, rDoc.RootElement.GetProperty("dpi").GetInt32());
            }
        }
        finally
        {
            TryCleanup(root);
        }
    }
}
