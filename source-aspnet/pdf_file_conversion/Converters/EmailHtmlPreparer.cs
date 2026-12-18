using System.Text.RegularExpressions;

namespace EmailConcatenation.Converters
{
    /// <summary>
    /// Cleans up Outlook/Word generated email HTML before it is rendered to PDF (EGRANTS-1402).
    /// </summary>
    public static class EmailHtmlPreparer
    {
        // <meta http-equiv="Content-Type" content="text/html; charset=us-ascii"> or <meta charset="windows-1252">
        private static readonly Regex MetaCharsetRegex = new Regex(
            @"(<meta\b[^>]*?charset\s*=\s*[""']?)[\w.:-]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex StyleBlockRegex = new Regex(
            @"(<style\b[^>]*>)(.*?)(</style\s*>)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        // @page WordSection1 {size:8.5in 11.0in; margin:1.0in ...}
        private static readonly Regex PageRuleRegex = new Regex(
            @"@page\b[^{]*\{[^}]*\}",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // div.WordSection1 {page:WordSection1;}
        private static readonly Regex PagePropertyRegex = new Regex(
            @"(?<=[{;\s])page\s*:\s*[\w-]+\s*;?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// 1. The HTML string is passed to the renderer as UTF-8, but Outlook often declares
        ///    charset=us-ascii or windows-1252. Chrome honors the declaration and decodes
        ///    dashes, apostrophes and bullets wrongly, so the declared charset is set to utf-8.
        /// 2. Word's @page rules (letter size, 1in margins) and named pages conflict with the
        ///    renderer's page setup. They cause a blank first page, extra margins and lines cut
        ///    at page bottoms, so they are removed from style blocks and the renderer's settings apply.
        /// </summary>
        public static string Prepare(string html)
        {
            if (string.IsNullOrEmpty(html))
                return html;

            html = MetaCharsetRegex.Replace(html, "${1}utf-8");

            html = StyleBlockRegex.Replace(html, m =>
            {
                var css = PageRuleRegex.Replace(m.Groups[2].Value, string.Empty);
                css = PagePropertyRegex.Replace(css, string.Empty);
                return m.Groups[1].Value + css + m.Groups[3].Value;
            });

            return html;
        }
    }
}
