// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Renders docs/manual and docs/reference to HTML for the website (make_pages.sh). GitHub shows the same Markdown files.
//
// Usage: dotnet run tools/render_docs.cs -- <repository folder> <output folder>
#:package Markdig@1.8.0
#:property PublishAot=false

using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

if (2 != args.Length)
{
    Console.Error.WriteLine("usage: dotnet run tools/render_docs.cs -- <repository folder> <output folder>");
    return 1;
}
string repository = Path.GetFullPath(args[0]), output = Path.GetFullPath(args[1]), docs = Path.Combine(repository, "docs");
const string Source = "https://github.com/bfiegelAtMissouri/uBoardSim/blob/main/";
// Headings get GitHub's anchors, so that a link works in both places.
var pipeline = new MarkdownPipelineBuilder().UseAlertBlocks().UsePipeTables().UseAutoIdentifiers(AutoIdentifierOptions.GitHub).UseGenericAttributes().Build();

foreach (string section in new[] { "manual", "reference" })
{
    string folder = Path.Combine(docs, section);
    // The section's index gives the order of its pages.
    var index = Markdown.Parse(File.ReadAllText(Path.Combine(folder, "README.md")), pipeline);
    var pages = new List<(string File, string Title)> { ("README.md", "manual" == section ? "The manual" : "Reference") };
    foreach (var link in index.Descendants<LinkInline>())
    {
        if (link.Url is { } url && !url.Contains('/') && url.EndsWith(".md", StringComparison.Ordinal) && pages.All(page => url != page.File))
        {
            pages.Add((url, Text(link)));
        }
    }
    var unlisted = Directory.GetFiles(folder, "*.md").Select(file => Path.GetFileName(file)!).Except(pages.Select(page => page.File)).ToList();
    if (0 < unlisted.Count)
    {
        Console.Error.WriteLine($"docs/{section}/README.md does not list {string.Join(", ", unlisted)}");
        return 1;
    }
    Directory.CreateDirectory(Path.Combine(output, section));
    for (int i = 0; pages.Count > i; ++i)
    {
        string file = Path.Combine(folder, pages[i].File);
        var document = Markdown.Parse(File.ReadAllText(file), pipeline);
        foreach (var link in document.Descendants<LinkInline>())
        {
            link.Url = WebAddress(file, link.Url ?? "");
            if (link.IsImage)
            {
                link.GetAttributes().AddPropertyIfNotExist("loading", "lazy");
            }
        }
        string name = HtmlName(pages[i].File), title = 0 == i ? pages[i].Title : Text(document.Descendants<HeadingBlock>().First().Inline!);
        File.WriteAllText(Path.Combine(output, section, name), Page(section, title, document.ToHtml(pipeline), pages, i));
    }
    foreach (string extra in new[] { "images", "files" }.Select(name => Path.Combine(folder, name)).Where(Directory.Exists))
    {
        string to = Path.Combine(output, section, Path.GetFileName(extra));
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(extra))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        }
    }
}
return 0;

static string Text(ContainerInline inline) => string.Concat(inline.Descendants().Select(part => part switch
{
    LiteralInline literal => literal.Content.ToString(),
    CodeInline code => code.Content,
    _ => "",
}));

static string HtmlName(string file) => "README.md" == file ? "index.html" : Path.ChangeExtension(file, ".html");

// A link to another page of the site becomes its HTML page, and one to the rest of the repository its page on GitHub.
string WebAddress(string page, string url)
{
    if (0 == url.Length || '#' == url[0] || Regex.IsMatch(url, "^[a-z]+:"))
    {
        return url;
    }
    int hash = url.IndexOf('#');
    string path = 0 > hash ? url : url[..hash], anchor = 0 > hash ? "" : url[hash..];
    string target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(page)!, path));
    if (!File.Exists(target) && !Directory.Exists(target))
    {
        throw new FileNotFoundException($"{Path.GetFileName(page)} links to {url}, which does not exist.");
    }
    if (!target.StartsWith(docs + Path.DirectorySeparatorChar, StringComparison.Ordinal))
    {
        return Source + Path.GetRelativePath(repository, target).Replace('\\', '/') + anchor;
    }
    return path.EndsWith(".md", StringComparison.Ordinal)
        ? path[..(path.LastIndexOf('/') + 1)] + HtmlName(Path.GetFileName(path)) + anchor
        : url;
}

string Page(string section, string title, string body, List<(string File, string Title)> pages, int current)
{
    var navigation = new StringBuilder();
    for (int i = 0; pages.Count > i; ++i)
    {
        navigation.Append($"<li><a href=\"{HtmlName(pages[i].File)}\"{(current == i ? " aria-current=\"page\"" : "")}>{WebUtility.HtmlEncode(pages[i].Title)}</a></li>\n");
    }
    string Step(int to, string label) => 0 <= to && pages.Count > to
        ? $"<a href=\"{HtmlName(pages[to].File)}\"><small>{label}</small>{WebUtility.HtmlEncode(pages[to].Title)}</a>"
        : "<span></span>";
    // Wide tables scroll by themselves, not with the page.
    body = body.Replace("<table>", "<div class=\"table\"><table>").Replace("</table>", "</table></div>");
    string other = "manual" == section ? "<a href=\"../reference/\">Reference</a>" : "<a href=\"../manual/\">Manual</a>";
    return $"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="UTF-8">
        <meta name="viewport" content="width=device-width, initial-scale=1.0">
        <title>{WebUtility.HtmlEncode(title)} - uBoardSim</title>
        <link rel="stylesheet" href="../site.css">
        </head>
        <body>
        <header><a class="home" href="../">uBoardSim</a>{other}<a href="https://github.com/bfiegelAtMissouri/uBoardSim">GitHub</a></header>
        <div class="columns">
        <nav aria-label="Pages"><details open><summary>Pages</summary><ul>
        {navigation}</ul></details></nav>
        <script>if (800 > innerWidth) document.querySelector("nav details").open = false;</script>
        <main>
        {body}
        <div class="steps">{Step(current - 1, "Previous")}{Step(current + 1, "Next")}</div>
        </main>
        </div>
        </body>
        </html>

        """;
}
