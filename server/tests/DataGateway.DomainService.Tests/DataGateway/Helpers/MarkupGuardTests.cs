using Blocks.Genesis.DataAccess.Rules;
using DataGateway.DomainService.Helpers;
using FluentAssertions;

namespace DataGateway.DomainService.Tests.Helpers;

/// <summary>
/// Record text a browser could run as script is refused (pen-test finding #171, stored XSS through the data gateway).
/// </summary>
public class MarkupGuardTests
{
    // The three values the pen test stored, and the other ways HTML or a link can carry script.
    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("<svg onload=alert(1)>")]
    [InlineData("<SCRIPT>alert(1)</SCRIPT>")]
    [InlineData("<iframe srcdoc='x'>")]
    [InlineData("<a href=\"javascript:alert(1)\">click</a>")]
    [InlineData("Hello <b>world</b>")]
    [InlineData("text</p>")]
    [InlineData("<!-- comment -->")]
    [InlineData("<?xml version=\"1.0\"?>")]
    [InlineData("<details open ontoggle=alert(1)>")]
    [InlineData("javascript:alert(1)")]
    [InlineData("  JavaScript:alert(1)")]
    [InlineData("java\tscript:alert(1)")]
    [InlineData("java\nscript:alert(1)")]
    [InlineData("\u0001javascript:alert(1)")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("data:text/html,<p>x</p>")]
    [InlineData("DATA:text/html;base64,PHNjcmlwdD4=")]
    public void ScriptCapableText_IsRefused(string value) =>
        MarkupGuard.IsRefused(value).Should().BeTrue();

    // Plain text that only looks like it: a "<" not followed by a letter, "/letter", "!" or "?" opens no tag,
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
    public void PlainText_IsKept(string value) =>
        MarkupGuard.IsRefused(value).Should().BeFalse();

    [Fact]
    public void FindPaths_NamesNestedFieldsDotted_AndListFieldsOnce()
    {
        var input = new Dictionary<string, object?>
        {
            ["Title"] = "ok",
            ["Description"] = "<script>alert(1)</script>",
            ["Count"] = 3,
            ["Missing"] = null,
            ["Address"] = new Dictionary<string, object?>
            {
                ["Street"] = "Main <b>street</b>",
                ["City"] = "Zurich",
            },
            ["Tags"] = new List<object?> { "fine", "<svg onload=alert(1)>", "<img src=x onerror=alert(1)>" },
            ["Lines"] = new List<object?>
            {
                new Dictionary<string, object?> { ["Note"] = "javascript:alert(1)" },
                new Dictionary<string, object?> { ["Note"] = "safe" },
            },
        };

        MarkupGuard.FindPaths(input).Should().Equal("Description", "Address.Street", "Tags", "Lines.Note");
    }

    [Fact]
    public void FindPaths_PlainRecord_FindsNothing()
    {
        var input = new Dictionary<string, object?>
        {
            ["Title"] = "Buy milk",
            ["Description"] = "2 < 3 and 5 > 4",
            ["Location"] = new Dictionary<string, object?> { ["type"] = "Point", ["coordinates"] = new List<object?> { 8.5, 47.3 } },
        };

        MarkupGuard.FindPaths(input).Should().BeEmpty();
    }

    [Fact]
    public void AddErrors_AddsOneMarkupErrorPerField()
    {
        var result = new DataValidationResult();

        MarkupGuard.AddErrors(new Dictionary<string, object?> { ["Description"] = "<svg onload=alert(1)>" }, result);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle();
        result.Errors[0].FieldName.Should().Be("Description");
        result.Errors[0].Message.Should().Be("Field 'Description' contains HTML markup or a script link, which is not allowed.");
        result.Errors[0].ValidationType.Should().Be(MarkupGuard.ValidationType);
    }
}
