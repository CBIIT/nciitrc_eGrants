using EmailConcatenation.Converters;

using Xunit;

namespace eGrants.Tests.Unit.PdfConversion
{
    /// <summary>
    /// Tests for <see cref="EmailHtmlPreparer"/> (EGRANTS-1402): Outlook email HTML is cleaned up
    /// before PDF rendering so special characters decode correctly and Word page CSS does not
    /// override the renderer's page setup. All HTML here is synthetic.
    /// </summary>
    public class EmailHtmlPreparerTests
    {
        [Theory]
        [InlineData("<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=us-ascii\">", "<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=utf-8\">")]
        [InlineData("<meta http-equiv=Content-Type content=\"text/html; charset=windows-1252\">", "<meta http-equiv=Content-Type content=\"text/html; charset=utf-8\">")]
        [InlineData("<meta charset=\"iso-8859-1\">", "<meta charset=\"utf-8\">")]
        [InlineData("<meta charset=windows-1252>", "<meta charset=utf-8>")]
        public void Prepare_RewritesDeclaredCharsetToUtf8(string meta, string expected)
        {
            var result = EmailHtmlPreparer.Prepare($"<html><head>{meta}</head><body>x</body></html>");

            Assert.Contains(expected, result);
        }

        [Fact]
        public void Prepare_KeepsSpecialCharactersUnchanged()
        {
            const string body = "<p>Dash – apostrophe ’ bullet • ellipsis …</p>";

            var result = EmailHtmlPreparer.Prepare($"<html><head><meta charset=us-ascii></head><body>{body}</body></html>");

            Assert.Contains(body, result);
        }

        [Fact]
        public void Prepare_RemovesWordPageRulesAndNamedPages()
        {
            const string html =
                "<html><head><style><!--\n" +
                "p.MsoNormal\n\t{margin:0in;\n\tfont-size:11.0pt;}\n" +
                "@page WordSection1\n\t{size:8.5in 11.0in;\n\tmargin:1.0in 1.0in 1.0in 1.0in;}\n" +
                "div.WordSection1\n\t{page:WordSection1;}\n" +
                "--></style></head><body><div class=WordSection1><p class=MsoNormal>Hi</p></div></body></html>";

            var result = EmailHtmlPreparer.Prepare(html);

            Assert.DoesNotContain("@page", result);
            Assert.DoesNotContain("page:WordSection1", result);
            Assert.DoesNotContain("size:8.5in", result);
            // Other styles and the body are left alone.
            Assert.Contains("font-size:11.0pt;", result);
            Assert.Contains("div.WordSection1", result);
            Assert.Contains("<div class=WordSection1><p class=MsoNormal>Hi</p></div>", result);
        }

        [Fact]
        public void Prepare_DoesNotTouchPageTextOutsideStyleBlocks()
        {
            const string body = "<p>See page: 3 and @page {notes}</p>";

            var result = EmailHtmlPreparer.Prepare($"<html><body>{body}</body></html>");

            Assert.Contains(body, result);
        }

        [Fact]
        public void Prepare_KeepsPageBreakProperties()
        {
            const string html = "<style>p{page-break-before:always;break-inside:avoid}</style>";

            Assert.Equal(html, EmailHtmlPreparer.Prepare(html));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void Prepare_NullOrEmpty_ReturnsInput(string? html)
        {
            Assert.Equal(html, EmailHtmlPreparer.Prepare(html!));
        }
    }
}
