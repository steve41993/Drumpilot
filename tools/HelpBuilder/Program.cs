using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;

// #171: the help, from docs/help/*.md to self-contained HTML pages (one per topic, the topic list on every page, light and dark
// following Windows), plus docs/help/images. Drumpilot opens them in the browser; F1 opens the current view's topic.
//
//   HelpBuilder <docs/help> <output folder>
//
// A topic starts with "# Title" and a line "> summary" (shown in the app's help list); its file name is the topic id.

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: HelpBuilder <docs/help folder> <output folder>");
    return 1;
}
var source = Path.GetFullPath(args[0]);
var output = Path.GetFullPath(args[1]);
Directory.CreateDirectory(output);
var pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

// The order of the topic list: index.md first, then as order.txt says, then the rest by name.
var order = File.Exists(Path.Combine(source, "order.txt"))
    ? File.ReadAllLines(Path.Combine(source, "order.txt")).Select(l => l.Trim()).Where(l => l.Length > 0).ToList()
    : [];
var topics = Directory.GetFiles(source, "*.md")
    .Select(path => Topic.Read(path))
    .OrderBy(t => t.Id == "index" ? -1 : order.IndexOf(t.Id) is var i and >= 0 ? i : int.MaxValue)
    .ThenBy(t => t.Id, StringComparer.Ordinal)
    .ToList();

foreach (var topic in topics)
{
    var body = Markdown.ToHtml(topic.Markdown, pipeline);
    // Links between topics are written as (play-view.md): they point at the HTML pages.
    body = Regex.Replace(body, @"href=""([a-z0-9-]+)\.md(#[^""]*)?""", m => $"href=\"{m.Groups[1].Value}.html{m.Groups[2].Value}\"");
    File.WriteAllText(Path.Combine(output, topic.Id + ".html"), Page(topic, body, topics), new UTF8Encoding(false));
}
if (Directory.Exists(Path.Combine(source, "images")))
{
    Directory.CreateDirectory(Path.Combine(output, "images"));
    foreach (var image in Directory.GetFiles(Path.Combine(source, "images")))
        File.Copy(image, Path.Combine(output, "images", Path.GetFileName(image)), overwrite: true);
}
// The list the app shows (id, title, summary, and the plain text it searches), one topic per line, tab-separated.
File.WriteAllLines(Path.Combine(output, "topics.tsv"),
    topics.Select(t => $"{t.Id}\t{t.Title}\t{t.Summary}\t{Regex.Replace(Markdown.ToPlainText(t.Markdown), @"\s+", " ").Trim()}"),
    new UTF8Encoding(false));
Console.WriteLine($"Help: {topics.Count} topics → {output}");
return 0;

static string Page(Topic topic, string body, List<Topic> topics)
{
    var nav = string.Join("\n", topics.Select(t =>
        $"<a href=\"{t.Id}.html\"{(t.Id == topic.Id ? " class=\"on\"" : "")}>{WebUtility.HtmlEncode(t.Title)}</a>"));
    return $$"""
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{WebUtility.HtmlEncode(topic.Title)}} · Drumpilot Help</title>
        <style>
        :root { --bg:#F4F5F7; --surface:#FFFFFF; --ink:#1B1E24; --muted:#5B6270; --line:#E2E5EA; --accent:#5B9CF6; --code:#EEF1F5; }
        @media (prefers-color-scheme: dark) {
          :root { --bg:#16181D; --surface:#1F2228; --ink:#EEF0F4; --muted:#A0A6B2; --line:#30343C; --accent:#6EA8F8; --code:#2A2E36; }
        }
        * { box-sizing: border-box; }
        body { margin:0; background:var(--bg); color:var(--ink); font:15px/1.6 "Segoe UI", Inter, system-ui, sans-serif; }
        .layout { display:grid; grid-template-columns: 240px minmax(0, 1fr); min-height:100vh; }
        nav { background:var(--surface); border-right:1px solid var(--line); padding:22px 14px; position:sticky; top:0; height:100vh; overflow:auto; }
        nav .brand { display:flex; align-items:center; gap:10px; font-weight:700; font-size:17px; margin:0 8px 18px; }
        nav a { display:block; padding:7px 10px; border-radius:8px; color:var(--ink); text-decoration:none; }
        nav a:hover { background:var(--bg); }
        nav a.on { background:color-mix(in srgb, var(--accent) 16%, transparent); color:var(--accent); font-weight:600; }
        main { padding:32px 48px 64px; max-width:860px; }
        h1 { font-size:28px; margin:0 0 6px; }
        h2 { font-size:20px; margin:34px 0 8px; padding-top:8px; border-top:1px solid var(--line); }
        h3 { font-size:16px; margin:24px 0 6px; }
        blockquote { margin:0 0 22px; padding:0; color:var(--muted); font-size:16px; border:0; }
        a { color:var(--accent); }
        code, kbd { background:var(--code); border-radius:5px; padding:1px 6px; font-family: "Cascadia Mono", Consolas, monospace; font-size:13px; }
        kbd { border:1px solid var(--line); border-bottom-width:2px; }
        table { border-collapse:collapse; margin:12px 0; width:100%; }
        th, td { text-align:left; padding:7px 10px; border-bottom:1px solid var(--line); vertical-align:top; }
        th { font-size:12px; text-transform:uppercase; letter-spacing:.04em; color:var(--muted); }
        img { max-width:100%; border:1px solid var(--line); border-radius:10px; margin:10px 0; }
        .tip { background:var(--surface); border:1px solid var(--line); border-left:4px solid var(--accent); border-radius:8px; padding:10px 14px; }
        @media (max-width: 720px) { .layout { grid-template-columns: 1fr; } nav { position:static; height:auto; } main { padding:22px 16px; } }
        </style>
        </head>
        <body>
        <div class="layout">
        <nav>
        <div class="brand">{{Logo}} Drumpilot Help</div>
        {{nav}}
        </nav>
        <main>
        {{body}}
        </main>
        </div>
        </body>
        </html>
        """;
}

sealed record Topic(string Id, string Title, string Summary, string Markdown)
{
    // The title is the first "# " heading; the summary the first "> " line after it (it stays on the page as the lead).
    public static Topic Read(string path)
    {
        var text = File.ReadAllText(path);
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var title = lines.FirstOrDefault(l => l.StartsWith("# ", StringComparison.Ordinal))?[2..].Trim() ?? Path.GetFileNameWithoutExtension(path);
        // The whole lead quote (it may run over lines), without markup such as <kbd>.
        var quote = lines.SkipWhile(l => !l.StartsWith('>')).TakeWhile(l => l.StartsWith('>')).Select(l => l.TrimStart('>').Trim());
        var summary = Regex.Replace(string.Join(" ", quote), "<[^>]+>", "").Trim();
        return new Topic(Path.GetFileNameWithoutExtension(path), title, summary, text);
    }
}

static partial class Program
{
    // The logo mark (#170), inline.
    const string Logo = """<svg width="26" height="26" viewBox="0 0 96 96" aria-hidden="true"><rect width="96" height="96" rx="22" fill="#5B9CF6"/><line x1="16" y1="62" x2="80" y2="62" stroke="#fff" stroke-width="4" stroke-linecap="round" opacity=".55"/><line x1="48" y1="20" x2="48" y2="80" stroke="#fff" stroke-width="4" stroke-linecap="round"/><ellipse cx="38" cy="62" rx="13" ry="9.5" transform="rotate(-22 38 62)" fill="#fff"/><line x1="50" y1="21" x2="68" y2="30" stroke="#fff" stroke-width="7" stroke-linecap="round"/></svg>""";
}
