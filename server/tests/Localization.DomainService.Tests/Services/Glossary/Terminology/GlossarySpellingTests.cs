using FluentAssertions;
using Localization.DomainService.Services;
using Xunit;

namespace Localization.DomainService.Tests.Terminology
{
    public class GlossarySpellingTests
    {
        [Theory]
        [InlineData("RegDocBlocks", new[] { "Reg", "Doc", "Blocks" })]
        [InlineData("Reg Doc Blocks", new[] { "Reg", "Doc", "Blocks" })]
        [InlineData("Reg-Doc  Blocks", new[] { "Reg", "Doc", "Blocks" })]
        [InlineData("HTMLParser", new[] { "HTML", "Parser" })]
        [InlineData("Web3Auth", new[] { "Web3", "Auth" })]
        [InlineData("SELISE", new[] { "SELISE" })]
        [InlineData("Setup", new[] { "Setup" })]
        [InlineData("regdocblocks", new[] { "regdocblocks" })]
        [InlineData("  ", new string[0])]
        public void Parts_split_on_separators_and_capitals(string value, string[] parts)
        {
            GlossarySpelling.Parts(value).Should().Equal(parts);
        }

        [Theory]
        [InlineData("Reg Doc Blocks", true)]
        [InlineData("RegDoc Blocks", true)]
        [InlineData("regdocblocks", true)]
        [InlineData("Reg-Doc-Blocks", true)]
        [InlineData("RegDocBlock", false)]
        public void Same_term_ignores_case_and_spacing(string value, bool same)
        {
            GlossarySpelling.IsSameTerm("RegDocBlocks", value).Should().Be(same);
        }

        [Fact]
        public void Variants_are_other_spellings_at_a_word_start_and_never_the_exact_one()
        {
            var text = "RegDocBlocks, Reg Doc Blocks, regdoc-blocks, xRegDocBlocks";

            GlossarySpelling.FindVariants(text, "RegDocBlocks", "de-DE")
                .Select(v => text.Substring(v.Start, v.Length))
                .Should().Equal("Reg Doc Blocks", "regdoc-blocks");
        }

        [Theory]
        [InlineData("DELTAgroup", "DELTAgroup", new[] { 4, 5 })]
        [InlineData("HTMLParser", "HTMLParser", new[] { 4, 5 })]
        [InlineData("RegDocBlocks", "RegDocBlocks", new[] { 3, 6 })]
        [InlineData("Reg Doc Blocks", "RegDocBlocks", new[] { 3, 6 })]
        [InlineData("SELISE", "SELISE", new int[0])]
        [InlineData("Setup", "Setup", new int[0])]
        public void Layout_allows_a_separator_between_parts_and_either_side_of_a_capital_run(string value, string compact, int[] offsets)
        {
            var layout = GlossarySpelling.Layout(value);

            layout.Compact.Should().Be(compact);
            layout.Offsets.Should().Equal(offsets);
        }

        [Theory]
        [InlineData("delta group testing", "delta group")]
        [InlineData("DELTA-group", "DELTA-group")]
        [InlineData("Deltagroup", "Deltagroup")]
        public void A_capital_run_followed_by_a_word_is_found_written_either_way(string text, string expected)
        {
            GlossarySpelling.FindVariants(text, "DELTAgroup", "de-DE")
                .Select(v => text.Substring(v.Start, v.Length))
                .Should().Equal(expected);
        }

        [Fact]
        public void A_split_inside_a_part_is_not_a_variant()
        {
            GlossarySpelling.FindVariants("Re gDoc Blocks", "RegDocBlocks", "de-DE").Should().BeEmpty();
        }
    }
}
