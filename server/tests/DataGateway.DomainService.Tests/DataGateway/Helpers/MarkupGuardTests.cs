using Blocks.Genesis.DataAccess.Rules;
using DataGateway.DomainService.Helpers;
using FluentAssertions;

namespace DataGateway.DomainService.Tests.Helpers;

/// <summary>
/// Record text is made safe to show as HTML (pen-test finding #171, stored XSS through the data gateway): markup is
/// cleaned down to safe formatting, safe rich text is kept as sent, and script links are refused.
/// </summary>
public class MarkupGuardTests
{
    // The three values the pen test stored, and the other ways HTML can carry script: what is left is safe.
    [Theory]
    [InlineData("<script>alert(1)</script>", "")]
    [InlineData("<SCRIPT>alert(1)</SCRIPT>", "")]
    [InlineData("<img src=x onerror=alert(1)>", "<img src=\"x\">")]
    [InlineData("<svg onload=alert(1)>", "")]
    [InlineData("<iframe srcdoc='x'></iframe>", "")]
    [InlineData("<a href=\"javascript:alert(1)\">click</a>", "<a>click</a>")]
    [InlineData("<a href=\"data:text/html,x\">click</a>", "<a>click</a>")]
    [InlineData("<details open ontoggle=alert(1)>x</details>", "<details open=\"\">x</details>")]
    [InlineData("Hello <b>world</b><script>bad()</script>", "Hello <b>world</b>")]
    [InlineData("<!-- comment --><b>x</b>", "<b>x</b>")]
    [InlineData("<p style=\"background:url(javascript:alert(1))\">x</p>", "<p>x</p>")]
    [InlineData("<form action=\"https://evil\"><input name=\"pw\"></form>ok", "ok")]
    [InlineData("<img src=\"data:image/svg+xml;base64,PHN2Zz4=\">", "<img>")]
    [InlineData("<math><mi xlink:href=\"javascript:alert(1)\">x</mi></math>", "")]
    public void UnsafeMarkup_IsCleaned(string value, string expected) =>
        MarkupGuard.CleanText(value).Should().Be(expected);

    // Rich text from editors is kept exactly as sent.
    [Theory]
    [InlineData("<p>Test Ticket</p>")]
    [InlineData("<p>Hello <b>world</b> and <i>you</i></p><ul><li>one</li><li>two</li></ul>")]
    [InlineData("<p class=\"ql-align-center\">centred</p>")]
    [InlineData("<ol><li data-list=\"bullet\">item</li></ol>")]
    [InlineData("<a href=\"https://example.com/x?a=1&amp;b=2\" target=\"_blank\">link</a>")]
    [InlineData("<a href=\"mailto:someone@example.com\">mail</a>")]
    [InlineData("<p>a<br>b</p>")]
    [InlineData("<table><tbody><tr><td>1</td></tr></tbody></table>")]
    [InlineData("<img src=\"data:image/png;base64,iVBORw0KGgo=\">")]
    [InlineData("<h1>Title</h1><blockquote>quote</blockquote><pre><code>x &lt; y</code></pre>")]
    public void SafeRichText_IsKeptAsSent(string value) =>
        MarkupGuard.CleanText(value).Should().BeSameAs(value);

    // Plain text that only looks like markup: a "<" not followed by a letter, "/letter", "!" or "?" opens no tag,
    // escaped markup shows as text, and a link is refused only where it starts.
    [Theory]
    [InlineData("")]
    [InlineData("Plain description")]
    [InlineData("a < b")]
    [InlineData("x<=5")]
    [InlineData("I <3 this")]
    [InlineData("1 << 2")]
    [InlineData("ends with <")]
    [InlineData("</ 3")]
    [InlineData("&lt;script&gt;alert(1)&lt;/script&gt;")]
    [InlineData("https://example.com/page?x=1")]
    [InlineData("data:image/png;base64,iVBORw0KGgo=")]
    [InlineData("See the javascript: docs")]
    [InlineData("mailto:someone@example.com")]
    [InlineData("Price > 10 & qty >= 2")]
    [InlineData("[Bug] login fails")]
    [InlineData("{not json")]
    public void PlainText_IsKeptAsSent(string value) =>
        MarkupGuard.CleanText(value).Should().BeSameAs(value);

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("  JavaScript:alert(1)")]
    [InlineData("java\tscript:alert(1)")]
    [InlineData("java\nscript:alert(1)")]
    [InlineData("\u0001javascript:alert(1)")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("data:text/html,<p>x</p>")]
    [InlineData("DATA:text/html;base64,PHNjcmlwdD4=")]
    public void ScriptLink_IsRefused(string value) =>
        MarkupGuard.CleanText(value).Should().BeNull();

    // A JSON document kept as text (e.g. a chat's messages) stays valid JSON: each string in it is cleaned.
    [Fact]
    public void Json_WithSafeHtml_IsKeptAsSent()
    {
        const string value = """[{"role":"user","content":"<p>a & b</p>"},{"role":"bot","content":"<b>hi</b>","n":2}]""";

        MarkupGuard.CleanText(value).Should().BeSameAs(value);
    }

    [Fact]
    public void Json_WithUnsafeHtml_IsCleanedStringByString_AndStaysJson()
    {
        const string value = """{"messages":[{"content":"<p class=\"x\">hi</p><img src=x onerror=alert(1)>"}],"count":1}""";

        var cleaned = MarkupGuard.CleanText(value);

        cleaned.Should().Be("""{"messages":[{"content":"<p class=\"x\">hi</p><img src=\"x\">"}],"count":1}""");
        System.Text.Json.JsonDocument.Parse(cleaned!).Should().NotBeNull();
    }

    [Fact]
    public void Json_WithEncodedScript_IsReadDecoded()
    {
        const string value = """{"content":"<script>alert(1)</script> ok"}""";

        MarkupGuard.CleanText(value).Should().Be("""{"content":" ok"}""");
    }

    [Fact]
    public void Json_WithScriptLink_IsRefused() =>
        MarkupGuard.CleanText("""{"link":"javascript:alert(1)"}""").Should().BeNull();

    [Fact]
    public void Clean_CleansNestedFieldsInPlace_AndNamesThemDotted()
    {
        var input = new Dictionary<string, object?>
        {
            ["Title"] = "ok",
            ["Description"] = "<p>Test Ticket</p>",
            ["Body"] = "<p>x</p><script>alert(1)</script>",
            ["Count"] = 3,
            ["Missing"] = null,
            ["Address"] = new Dictionary<string, object?>
            {
                ["Street"] = "Main <b>street</b><img src=x onerror=alert(1)>",
                ["City"] = "Zurich",
            },
            ["Tags"] = new List<object?> { "fine", "<svg onload=alert(1)>", "<b>x</b>" },
            ["Lines"] = new List<object?>
            {
                new Dictionary<string, object?> { ["Note"] = "javascript:alert(1)" },
                new Dictionary<string, object?> { ["Note"] = "safe" },
            },
        };

        var outcome = MarkupGuard.Clean(input);

        outcome.CleanedPaths.Should().Equal("Body", "Address.Street", "Tags");
        outcome.RefusedPaths.Should().Equal("Lines.Note");
        input["Description"].Should().Be("<p>Test Ticket</p>");
        input["Body"].Should().Be("<p>x</p>");
        ((Dictionary<string, object?>)input["Address"]!)["Street"].Should().Be("Main <b>street</b><img src=\"x\">");
        ((List<object?>)input["Tags"]!).Should().Equal("fine", "", "<b>x</b>");
    }

    [Fact]
    public void Clean_PlainRecord_ChangesNothing()
    {
        var input = new Dictionary<string, object?>
        {
            ["Title"] = "Buy milk",
            ["Description"] = "2 < 3 and 5 > 4",
            ["Location"] = new Dictionary<string, object?> { ["type"] = "Point", ["coordinates"] = new List<object?> { 8.5, 47.3 } },
        };

        var outcome = MarkupGuard.Clean(input);

        outcome.CleanedPaths.Should().BeEmpty();
        outcome.RefusedPaths.Should().BeEmpty();
        input["Description"].Should().Be("2 < 3 and 5 > 4");
    }

    [Fact]
    public void Clean_ReadOnlyList_NeedingCleaning_IsRefused()
    {
        var input = new Dictionary<string, object?> { ["Tags"] = new[] { "ok", "<script>x</script>" }.AsReadOnly() };

        var outcome = MarkupGuard.Clean(input);

        outcome.RefusedPaths.Should().Equal("Tags");
    }

    [Fact]
    public void AddErrors_AddsOneMarkupErrorPerRefusedField()
    {
        var result = new DataValidationResult();

        MarkupGuard.AddErrors(MarkupGuard.Clean(new Dictionary<string, object?> { ["Link"] = "javascript:alert(1)" }), result);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle();
        result.Errors[0].FieldName.Should().Be("Link");
        result.Errors[0].Message.Should().Be("Field 'Link' starts with a script link (javascript:, vbscript: or data:text/html), which is not allowed.");
        result.Errors[0].ValidationType.Should().Be(MarkupGuard.ValidationType);
    }
}
