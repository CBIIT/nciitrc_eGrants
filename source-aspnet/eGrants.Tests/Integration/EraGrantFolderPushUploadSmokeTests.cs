using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

using Microsoft.Extensions.Configuration;

using Xunit;
using Xunit.Abstractions;

namespace eGrants.Tests.Integration
{
    public class EraGrantFolderPushUploadSmokeTests
    {
        private readonly ITestOutputHelper _output;

        public EraGrantFolderPushUploadSmokeTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task Upload_To_Era_Stage_Smoke_Test()
        {
            // Safety gate: avoid accidental real uploads during normal CI/local test runs.
            if (!IsEnabled("ENABLE_ERA_UPLOAD_SMOKE_TEST"))
            {
                _output.WriteLine("Skipping smoke upload. Set ENABLE_ERA_UPLOAD_SMOKE_TEST=true to execute.");
                return;
            }

            var configuration = BuildConfiguration();

            var baseUrl = configuration["AppSettings:eraUrlBase"];
            var endpointTemplate = configuration["EraGrantFolderPush:EndpointPath"]
                ?? "grantfolder/api/eadditions/upload/{docType}/{applId}/{user}";

            var docType = configuration["ERA_SMOKE_DOC_TYPE"] ?? "AD";
            var applId = configuration["ERA_SMOKE_APPL_ID"];
            var user = configuration["ERA_SMOKE_USER"] ?? "BAKERB";

            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                throw new InvalidOperationException("AppSettings:eraUrlBase is not configured.");
            }

            if (string.IsNullOrWhiteSpace(applId))
            {
                throw new InvalidOperationException("ERA_SMOKE_APPL_ID must be set for smoke upload.");
            }

            var filePath = configuration["ERA_SMOKE_FILE"] ?? @"C:\Convert2PDFFiles2Test\how_email_renders_to_html.txt";
            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException($"Smoke test file not found: {filePath}");
            }

            var certPath = configuration["AppSettings:certPath"];
            var certPass = configuration["AppSettings:certPass"];
            if (string.Equals(certPass, "{CERT_PASSWORD}", StringComparison.OrdinalIgnoreCase))
            {
                certPass = configuration["CERT_PASSWORD"];
            }

            if (string.IsNullOrWhiteSpace(certPath) || !File.Exists(certPath))
            {
                throw new InvalidOperationException("AppSettings:certPath is missing or points to a non-existent file.");
            }

            var endpoint = BuildEndpoint(baseUrl, endpointTemplate, docType, applId, user);

            _output.WriteLine($"Endpoint: {endpoint}");
            _output.WriteLine($"DocType: {docType}, ApplId: {applId}, User: {user}");
            _output.WriteLine($"File: {filePath}");

            var cert = new X509Certificate2(certPath, certPass);
            using var handler = new HttpClientHandler();
            handler.ClientCertificates.Add(cert);

            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(120)
            };

            using var form = new MultipartFormDataContent();
            var fileBytes = await File.ReadAllBytesAsync(filePath);
            var fileName = Path.GetFileName(filePath);

            form.Add(new StringContent(configuration["ERA_SMOKE_LABEL"] ?? "Application Update"), "docLabel");
            form.Add(new StringContent(configuration["ERA_SMOKE_COMMENTS"] ?? "Smoke test upload from eGrants.Tests"), "comments");

            var fileContent = new ByteArrayContent(fileBytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
            form.Add(fileContent, "uploadFile", fileName);

            using var response = await client.PostAsync(endpoint, form);
            var body = await response.Content.ReadAsStringAsync();

            _output.WriteLine($"HTTP {(int)response.StatusCode} {response.StatusCode}");
            _output.WriteLine(body);

            Assert.True(
                response.StatusCode == HttpStatusCode.Created || response.IsSuccessStatusCode,
                $"Expected 201/2xx from eRA upload service. Actual {(int)response.StatusCode} {response.StatusCode}. Body: {body}");
        }

        private static bool IsEnabled(string name)
        {
            var value = Environment.GetEnvironmentVariable(name);
            return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase);
        }

        private static IConfigurationRoot BuildConfiguration()
        {
            var environment =
                Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
                ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
                ?? "Development";

            var projectDir = FindWebProjectDirectory();

            return new ConfigurationBuilder()
                .SetBasePath(projectDir)
                .AddJsonFile("appsettings.json", optional: false)
                .AddJsonFile($"appsettings.{environment}.json", optional: true)
                .AddEnvironmentVariables()
                .Build();
        }

        private static string FindWebProjectDirectory()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, "eGrants");
                if (File.Exists(Path.Combine(candidate, "eGrants.csproj")))
                {
                    return candidate;
                }

                if (File.Exists(Path.Combine(dir.FullName, "eGrants.csproj")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            throw new InvalidOperationException("Could not locate eGrants project directory.");
        }

        private static string BuildEndpoint(string baseUrl, string endpointTemplate, string docType, string applId, string user)
        {
            var full = new Uri(new Uri(baseUrl), endpointTemplate.TrimStart('/')).AbsoluteUri;

            return full
                .Replace("{docType}", Uri.EscapeDataString(docType), StringComparison.OrdinalIgnoreCase)
                .Replace("{applId}", Uri.EscapeDataString(applId), StringComparison.OrdinalIgnoreCase)
                .Replace("{user}", Uri.EscapeDataString(user), StringComparison.OrdinalIgnoreCase)
                .Replace("%7BdocType%7D", Uri.EscapeDataString(docType), StringComparison.OrdinalIgnoreCase)
                .Replace("%7BapplId%7D", Uri.EscapeDataString(applId), StringComparison.OrdinalIgnoreCase)
                .Replace("%7Buser%7D", Uri.EscapeDataString(user), StringComparison.OrdinalIgnoreCase);
        }
    }
}
