using System;
using System.IO;
using System.Reflection;

using eGrants.Models;
using eGrants.Services;

using Xunit;

namespace eGrants.Tests.Unit.Service
{
    public class EraGrantFolderPushServiceUnitTests
    {
        [Theory]
        [InlineData("doc_create_by_file", true)]
        [InlineData("doc_create_by_ddrop", true)]
        [InlineData("doc_upload_by_file", true)]
        [InlineData("doc_upload_by_ddrop", true)]
        [InlineData("doc_create_pdf_by_file", true)]
        [InlineData("doc_create_pdf_by_ddrop", true)]
        [InlineData("doc_upload_pdf_by_file", true)]
        [InlineData("doc_upload_pdf_by_ddrop", true)]
        [InlineData("DOC_CREATE_PDF_BY_FILE", true)]
        [InlineData("other", false)]
        [InlineData("", false)]
        public void IsManualUploadSource_RecognizesSupportedUploads(string action, bool expected)
        {
            var method = typeof(EraGrantFolderPushService).GetMethod(
                "IsManualUploadSource", BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method);
            Assert.Equal(expected, (bool)method!.Invoke(null, new object[] { action })!);
        }

        [Fact]
        public void ReplaceEndpointTokens_Replaces_Literal_And_Encoded_Placeholders()
        {
            var method = typeof(EraGrantFolderPushService).GetMethod(
                "ReplaceEndpointTokens",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method);

            var item = new EraGrantFolderQueueItem
            {
                EraDoctypeCode = "AD",
                ApplId = 7230682
            };

            var template = "https://services.internal.stage.era.nih.gov/grantfolder/api/eadditions/upload/%7BdocType%7D/%7BapplId%7D/%7Buser%7D";
            var resolved = (string)method!.Invoke(null, new object[] { template, item, "BAKERB" })!;

            Assert.Equal(
                "https://services.internal.stage.era.nih.gov/grantfolder/api/eadditions/upload/AD/7230682/BAKERB",
                resolved);
        }

        [Fact]
        public void IsSupportedFileForDocType_Allows_Txt_For_Ad()
        {
            var method = typeof(EraGrantFolderPushService).GetMethod(
                "IsSupportedFileForDocType",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(method);

            var tempPath = Path.GetTempFileName();
            var txtPath = Path.ChangeExtension(tempPath, ".txt");
            File.Move(tempPath, txtPath);

            try
            {
                var args = new object?[] { "AD", txtPath, null };
                var result = (bool)method!.Invoke(null, args)!;
                var message = args[2]?.ToString();

                Assert.True(result);
                Assert.True(string.IsNullOrEmpty(message));
            }
            finally
            {
                if (File.Exists(txtPath))
                {
                    File.Delete(txtPath);
                }
            }
        }
    }
}
