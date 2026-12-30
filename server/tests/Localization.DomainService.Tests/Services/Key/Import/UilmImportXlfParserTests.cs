using System.Text;
using FluentAssertions;
using Localization.DomainService.Services.Import;
using Localization.DomainService.Tests.Shared;
using Xunit;

namespace Localization.DomainService.Tests.Services.Key.Import
{
    /// <summary>
    /// #416 §6.3: the XLIFF 1.2 parser. Every rule of the spec's table, the refusals (C2–C5) and the stream limits.
    /// English codes only: <c>en-US</c> is the project default, <c>en-GB</c> the other language.
    /// </summary>
    public sealed class UilmImportXlfParserTests
    {
        private const string Default = "en-US";
        private const string Other = "en-GB";

        public UilmImportXlfParserTests() => TestBlocksContext.Set("tenant-xlf-parser");

        internal static UilmImportXlfOptions Options(string language = Default, string? moduleId = "m1", string? newModuleName = null, string defaultLanguage = Default) => new()
        {
            Settings = new UilmImportXlfSettings { Language = language, ModuleId = moduleId, NewModuleName = newModuleName },
            DefaultLanguage = defaultLanguage,
        };

        internal static string Xliff(string body, string root = "<xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\">") =>
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + root +
            "<file source-language=\"en-US\" datatype=\"plaintext\" original=\"ng2.template\"><body>" + body + "</body></file></xliff>";

        private static Task<ParsedImportFile> Parse(string xml, UilmImportXlfOptions? options = null, string fileName = "messages.xlf") =>
            UilmImportStreamParser.ParseAsync(new MemoryStream(Encoding.UTF8.GetBytes(xml)), fileName, CancellationToken.None, options ?? Options());

        private static async Task<UilmImportException> Refused(string xml, UilmImportXlfOptions? options = null)
        {
            var act = () => Parse(xml, options);
            return (await act.Should().ThrowAsync<UilmImportException>()).Which;
        }

        private static string? Value(ParsedImportRow row, string culture) => row.Resources.SingleOrDefault(r => r.Culture == culture)?.Value;

        [Fact]
        public async Task H8_each_unit_is_a_row_keyed_by_its_trimmed_id_in_the_chosen_module_in_document_order()
        {
            var parsed = await Parse(Xliff(
                "<trans-unit id=\" Sidenav.Membership \" resname=\"ignored\"><source>Membership</source><note>n</note></trans-unit>" +
                "<group id=\"g\"><trans-unit id=\"Yes\"><source>Yes</source><context-group><context context-type=\"x\">c</context></context-group></trans-unit></group>"));

            parsed.Format.Should().Be("xlf");
            parsed.Rows.Select(r => (r.RowIndex, r.KeyName, r.ModuleId, r.ModuleName)).Should().Equal((1, "Sidenav.Membership", "m1", null), (2, "Yes", "m1", null));
            parsed.Rows.Should().OnlyContain(r => r.Routes == null && r.Resources.TrueForAll(x => x.CharacterLength == null));
        }

        [Fact]
        public async Task H13_a_new_module_name_is_every_rows_module_name()
        {
            var parsed = await Parse(Xliff("<trans-unit id=\"a\"><source>A</source></trans-unit>"), Options(moduleId: null, newModuleName: "web-new"));

            parsed.Rows.Single().ModuleId.Should().BeNull();
            parsed.Rows.Single().ModuleName.Should().Be("web-new");
        }

        [Fact]
        public async Task H9_the_default_language_takes_a_non_empty_target_else_the_source()
        {
            var parsed = await Parse(Xliff(
                "<trans-unit id=\"a\"><source>Source A</source><target>Target A</target></trans-unit>" +
                "<trans-unit id=\"b\"><source>Source B</source><target/></trans-unit>" +
                "<trans-unit id=\"c\"><source>Source C</source></trans-unit>"));

            parsed.Rows.Select(r => Value(r, Default)).Should().Equal("Target A", "Source B", "Source C");
            parsed.Rows.Should().OnlyContain(r => r.Resources.Count == 1);
        }

        [Fact]
        public async Task H9_another_language_takes_the_target_and_the_source_goes_to_the_default_language()
        {
            var parsed = await Parse(Xliff("<trans-unit id=\"a\"><source>Colour</source><target state=\"translated\">Colour (GB)</target></trans-unit>"), Options(Other));

            var row = parsed.Rows.Single();
            Value(row, Default).Should().Be("Colour");
            Value(row, Other).Should().Be("Colour (GB)");
        }

        [Fact]
        public async Task C8_a_missing_or_empty_target_gives_an_empty_value_and_no_flag()
        {
            var parsed = await Parse(Xliff(
                "<trans-unit id=\"a\"><source>A</source><target state=\"needs-translation\"/></trans-unit>" +
                "<trans-unit id=\"b\"><source>B</source><target state=\"translated\">  </target></trans-unit>" +
                "<trans-unit id=\"c\"><source>C</source></trans-unit>"), Options(Other));

            parsed.Rows.Select(r => Value(r, Other)).Should().Equal("", "", null);
            parsed.Rows.Should().OnlyContain(r => r.IsPartiallyTranslated == null);
        }

        [Theory]
        [InlineData("new", true)]
        [InlineData("needs-translation", true)]
        [InlineData("needs-adaptation", true)]
        [InlineData("needs-l10n", true)]
        [InlineData("needs-review-translation", true)]
        [InlineData("needs-review-adaptation", true)]
        [InlineData("needs-review-l10n", true)]
        [InlineData("translated", false)]
        [InlineData("final", false)]
        [InlineData("signed-off", false)]
        [InlineData("x-custom", null)]
        [InlineData(null, null)]
        public async Task H12_the_target_state_maps_to_the_partially_translated_flag(string? state, bool? expected)
        {
            var stateAttribute = state is null ? string.Empty : $" state=\"{state}\"";
            var parsed = await Parse(Xliff($"<trans-unit id=\"a\"><source>A</source><target{stateAttribute}>B</target></trans-unit>"), Options(Other));

            parsed.Rows.Single().IsPartiallyTranslated.Should().Be(expected);
        }

        [Fact]
        public async Task H10_inline_elements_are_kept_as_exact_inner_xml_and_plain_text_has_its_entities_decoded()
        {
            var parsed = await Parse(Xliff(
                "<trans-unit id=\"Hello\"><source>Hello <x id=\"INTERPOLATION\"/> &amp; welcome</source></trans-unit>" +
                "<trans-unit id=\"Plain\"><source>  Terms &amp; Conditions &lt;b&gt;  </source></trans-unit>" +
                "<trans-unit id=\"Nested\"><source><g id=\"1\" ctype=\"x-b\">Bold <ph id=\"2\">{{a &quot;b&quot;}}</ph></g></source></trans-unit>" +
                "<trans-unit id=\"Cdata\"><source><![CDATA[a < b]]></source></trans-unit>"));

            parsed.Rows.Select(r => Value(r, Default)).Should().Equal(
                "Hello <x id=\"INTERPOLATION\"/> &amp; welcome",
                "Terms & Conditions <b>",
                "<g id=\"1\" ctype=\"x-b\">Bold <ph id=\"2\">{{a \"b\"}}</ph></g>",
                "a < b");
        }

        [Fact]
        public async Task Whitespace_inside_a_value_is_kept_and_only_the_ends_are_trimmed()
        {
            var parsed = await Parse(Xliff("<trans-unit id=\"a\"><source>\n  Two  spaces\n  and a line  \n</source></trans-unit>"));

            Value(parsed.Rows.Single(), Default).Should().Be("Two  spaces\n  and a line");
        }

        [Fact]
        public async Task Alt_trans_suggestions_are_not_the_units_text()
        {
            var parsed = await Parse(Xliff(
                "<trans-unit id=\"a\"><source>A</source><alt-trans><source>Old</source><target>Suggested</target></alt-trans></trans-unit>"), Options(Other));

            Value(parsed.Rows.Single(), Default).Should().Be("A");
            Value(parsed.Rows.Single(), Other).Should().BeNull();
        }

        [Fact]
        public async Task C7_a_missing_or_blank_id_gives_a_row_without_a_key_name()
        {
            var parsed = await Parse(Xliff(
                "<trans-unit><source>A</source></trans-unit><trans-unit id=\"  \"><source>B</source></trans-unit><trans-unit id=\"c\"/>"));

            parsed.Rows.Select(r => r.KeyName).Should().Equal(null, null, "c");
        }

        [Fact]
        public async Task C2_a_doctype_with_an_entity_is_refused_and_nothing_is_expanded()
        {
            var ex = await Refused("<?xml version=\"1.0\"?><!DOCTYPE xliff [<!ENTITY a \"expanded\">]>" +
                "<xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\"><file><body><trans-unit id=\"a\"><source>&a;</source></trans-unit></body></file></xliff>");

            ex.Code.Should().Be("INVALID_FILE");
            ex.Problems!.Single().Message.Should().Be("The file must not contain a DOCTYPE.");
        }

        [Fact]
        public async Task C2_an_external_entity_is_never_resolved()
        {
            var ex = await Refused("<!DOCTYPE xliff SYSTEM \"http://127.0.0.1:9/never.dtd\"><xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\"/>");

            ex.Problems!.Single().Message.Should().Be("The file must not contain a DOCTYPE.");
        }

        [Fact]
        public async Task C3_malformed_xml_names_the_line_and_position_and_no_value()
        {
            var ex = await Refused("<xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\">\n<file><body>\n<trans-unit id=\"secret\"><source>secret value</source>\n</body>");

            ex.Code.Should().Be("INVALID_FILE");
            ex.Problems!.Single().Message.Should().MatchRegex(@"^The file is not valid XML \(line \d+, position \d+\)\.$");
            ex.Problems!.Single().Message.Should().NotContain("secret");
        }

        [Theory]
        [InlineData("<xliff version=\"2.0\" xmlns=\"urn:oasis:names:tc:xliff:document:2.0\">")]
        [InlineData("<xliff version=\"1.2\" xmlns=\"urn:other\">")]
        [InlineData("<xliff version=\"1.1\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\">")]
        [InlineData("<xliff xmlns=\"urn:oasis:names:tc:xliff:document:1.2\">")]
        [InlineData("<root version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\">")]
        public async Task C4_a_root_that_is_not_xliff_1_2_is_refused(string root)
        {
            var closing = root.StartsWith("<root", StringComparison.Ordinal) ? "</root>" : "</xliff>";
            var ex = await Refused(Xliff("<trans-unit id=\"a\"><source>A</source></trans-unit>", root).Replace("</xliff>", closing, StringComparison.Ordinal));

            ex.Code.Should().Be("INVALID_FILE");
            ex.Problems!.Single().Message.Should().Be("Only XLIFF 1.2 files can be imported.");
        }

        [Fact]
        public async Task C5_a_file_without_units_is_empty()
        {
            var ex = await Refused(Xliff(string.Empty));

            ex.Code.Should().Be("EMPTY_FILE");
        }

        [Fact]
        public async Task C5_50000_units_are_read_and_unit_50001_is_refused_without_reading_further()
        {
            var units = new StringBuilder();
            for (var i = 1; i <= UilmImportLimits.MaxKeyRows; i++) units.Append("<trans-unit id=\"k").Append(i).Append("\"><source>v</source></trans-unit>");
            var exactly = Xliff(units.ToString());

            (await Parse(exactly)).Rows.Should().HaveCount(UilmImportLimits.MaxKeyRows);

            // Unit 50,001 is followed by broken XML: refused for the count, so nothing after it was read.
            var over = Xliff(units + "<trans-unit id=\"over\"><source>v</source></trans-unit><broken");
            (await Refused(over)).Code.Should().Be("TOO_MANY_KEYS");
        }

        [Fact]
        public async Task Elements_nested_too_deep_are_refused()
        {
            var deep = string.Concat(Enumerable.Repeat("<g>", 70)) + string.Concat(Enumerable.Repeat("</g>", 70));
            var ex = await Refused(Xliff($"<trans-unit id=\"a\"><source>{deep}</source></trans-unit>"));

            ex.Code.Should().Be("INVALID_FILE");
            ex.Problems!.Single().Message.Should().StartWith("The file nests elements more than 64 levels deep");
        }

        [Fact]
        public async Task The_size_capped_stream_refuses_a_file_over_its_limit_while_parsing()
        {
            var bytes = Encoding.UTF8.GetBytes(Xliff(string.Concat(Enumerable.Repeat("<trans-unit id=\"a\"><source>value</source></trans-unit>", 200))));
            await using var capped = new UilmImportHashingStream(new MemoryStream(bytes), bytes.Length / 2);

            var act = () => UilmImportStreamParser.ParseAsync(capped, "messages.xlf", CancellationToken.None, Options());

            (await act.Should().ThrowAsync<UilmImportException>()).Which.Code.Should().Be("FILE_TOO_LARGE");
        }

        [Fact]
        public async Task C9_an_xlf_without_review_settings_is_refused()
        {
            var act = () => UilmImportStreamParser.ParseAsync(new MemoryStream(Encoding.UTF8.GetBytes(Xliff("<trans-unit id=\"a\"/>"))), "messages.xlf");

            (await act.Should().ThrowAsync<UilmImportException>()).Which.Code.Should().Be("XLF_REVIEW_REQUIRED");
        }

        [Fact]
        public void C10_C20_the_fingerprint_has_the_xlf_settings_and_other_reviews_keep_theirs()
        {
            var languages = new[] { Default, Other };
            var modules = new[] { ("m1", (string?)"web") };
            var keys = new[] { new UilmImportFingerprintKey("m1", "Yes", null, null) };
            string Fingerprint(UilmImportXlfSettings? xlf) => UilmImportFingerprint.Compute(languages, modules, Array.Empty<(string, string?)>(), keys, xlf);

            var withoutSettings = UilmImportFingerprint.Compute(languages, modules, Array.Empty<(string, string?)>(), keys);
            var asDefault = Fingerprint(Options().Settings);

            Fingerprint(null).Should().Be(withoutSettings);
            asDefault.Should().NotBe(withoutSettings);
            Fingerprint(Options(Other).Settings).Should().NotBe(asDefault);
            Fingerprint(Options(moduleId: "m2").Settings).Should().NotBe(asDefault);
            Fingerprint(Options(moduleId: null, newModuleName: "m1").Settings).Should().NotBe(asDefault);
        }

        [Fact]
        public void The_xlf_extension_is_the_xlf_format_in_any_case()
        {
            UilmImportAnalyzer.FormatOf("messages.XLF").Should().Be("xlf");
            UilmImportAnalyzer.FormatOf("messages.xliff").Should().BeNull();
        }
    }
}
