using System.Text;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using Workflow.DomainService.Nodes.ActionHttpRequestV1;
using Workflow.DomainService.Services;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// <see cref="HttpRequestBodyBuilder"/>: every row of spec §6.2 (content, media type, boundary, part order,
    /// file name), the body errors E2–E6, E8, E11–E13, the Content-Type override (H10, C8), base64 decoding and
    /// temp files (C10), and no Storage call for bodies without files (C11).
    /// </summary>
    public sealed class HttpRequestBodyBuilderTests : IDisposable
    {
        private static readonly byte[] TextFile = "hello world"u8.ToArray();
        private static readonly byte[] PngFile = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
        private static readonly IReadOnlyDictionary<string, string> NoHeaders = new Dictionary<string, string>();

        private readonly FakeStorage _storage = new();
        private readonly WorkflowTempFiles _temp = new();
        private readonly HttpRequestBodyBuilder _builder;

        public HttpRequestBodyBuilderTests()
        {
            _storage.Add("a", "e2e-a.txt", TextFile).Add("b", "e2e-b.png", PngFile);
            _builder = new HttpRequestBodyBuilder(_storage.Resolver());
        }

        public void Dispose() => _temp.Dispose();

        // {{x}} is replaced with "X-VALUE"; anything else is kept.
        private static string Fill(string text) => text.Replace("{{x}}", "X-VALUE", StringComparison.Ordinal);

        private static string FillJson(string text) => "json:" + Fill(text);

        private HttpBodyPlan Plan(HttpBodyContentType type, JToken? body) => _builder.Plan(type, body, Fill, FillJson);

        private async Task<HttpContent?> Build(HttpBodyContentType type, JToken? body, IReadOnlyDictionary<string, string>? headers = null)
            => await _builder.BuildAsync(Plan(type, body), headers ?? NoHeaders, new WorkflowFileScope("tenant-1", "org-1"), _temp);

        private HttpRequestBodyException PlanError(HttpBodyContentType type, JToken? body)
        {
            var act = () => Plan(type, body);
            return act.Should().Throw<HttpRequestBodyException>().Which;
        }

        private static JArray Parts(params object[] rows) => JArray.FromObject(rows);

        // ----- Text bodies ------------------------------------------------------------------------------------

        [Theory]
        [InlineData(HttpBodyContentType.Text, "text/plain")]
        [InlineData(HttpBodyContentType.Xml, "application/xml")]
        [InlineData(HttpBodyContentType.Html, "text/html")]
        public async Task H3_text_xml_and_html_send_the_filled_body_as_utf8(HttpBodyContentType type, string mediaType)
        {
            using var content = await Build(type, "  <p>{{x}} ✓</p>  ");

            content!.Headers.ContentType!.MediaType.Should().Be(mediaType);
            content.Headers.ContentType.CharSet.Should().Be("utf-8");
            (await content.ReadAsStringAsync()).Should().Be("<p>X-VALUE ✓</p>");
            _storage.Calls.Should().BeEmpty("C11: no Storage call without a file");
        }

        [Fact]
        public async Task Json_is_filled_json_safe_and_sent_as_application_json()
        {
            using var content = await Build(HttpBodyContentType.Json, "{\"a\":\"{{x}}\"}");

            content!.Headers.ContentType!.ToString().Should().Be("application/json; charset=utf-8");
            (await content.ReadAsStringAsync()).Should().Be("json:{\"a\":\"X-VALUE\"}");
        }

        [Theory]
        [InlineData(HttpBodyContentType.Json)]
        [InlineData(HttpBodyContentType.Text)]
        public async Task A_blank_or_missing_text_body_sends_no_body(HttpBodyContentType type)
        {
            (await Build(type, "   ")).Should().BeNull();
            (await Build(type, null)).Should().BeNull();
            (await Build(type, JValue.CreateNull())).Should().BeNull();
        }

        [Theory]
        [InlineData(HttpBodyContentType.Json, "text")]
        [InlineData(HttpBodyContentType.Xml, "text")]
        [InlineData(HttpBodyContentType.Binary, "text")]
        [InlineData(HttpBodyContentType.BinaryBase64, "text")]
        public void E13_an_object_where_text_is_expected_is_a_shape_mismatch(HttpBodyContentType type, string expected)
        {
            var error = PlanError(type, new JObject { ["a"] = "1" });

            error.Code.Should().Be("BodyShapeMismatch");
            error.Message.Should().Be($"Body does not match the body type '{HttpBodyContentTypeConverter.ToName(type)}': expected {expected}.");
        }

        // ----- Form -------------------------------------------------------------------------------------------

        [Fact]
        public async Task H4_form_fields_are_url_encoded_in_order()
        {
            using var content = await Build(HttpBodyContentType.FormUrlEncoded, new JObject { ["q"] = "a b&c", ["n"] = "1", ["{{x}}"] = "{{x}}" });

            content!.Headers.ContentType!.MediaType.Should().Be("application/x-www-form-urlencoded");
            (await content.ReadAsStringAsync()).Should().Be("q=a+b%26c&n=1&X-VALUE=X-VALUE");
            _storage.Calls.Should().BeEmpty();
        }

        [Fact]
        public async Task Form_values_that_are_not_text_are_sent_as_their_json_text()
        {
            using var content = await Build(HttpBodyContentType.FormUrlEncoded, new JObject { ["n"] = 5, ["b"] = true, ["z"] = null });

            (await content!.ReadAsStringAsync()).Should().Be("n=5&b=true&z=");
        }

        [Fact]
        public void E2_an_empty_form_has_no_fields()
        {
            var error = PlanError(HttpBodyContentType.FormUrlEncoded, new JObject());

            error.Code.Should().Be("EmptyFormBody");
            error.Message.Should().Be("Form URL-encoded body has no fields.");
        }

        [Fact]
        public void E5_a_form_field_whose_name_fills_to_blank_names_its_row()
        {
            var error = PlanError(HttpBodyContentType.FormUrlEncoded, new JObject { ["a"] = "1", ["  "] = "2" });

            error.Code.Should().Be("BlankFieldName");
            error.Message.Should().Be("A body field has no name (row 2).");
        }

        [Theory]
        [InlineData("text")]
        [InlineData("[]")]
        public void E13_form_needs_an_object(string json)
        {
            var body = json == "text" ? (JToken)"a=1" : JToken.Parse(json);

            PlanError(HttpBodyContentType.FormUrlEncoded, body).Message
                .Should().Be("Body does not match the body type 'formUrlEncoded': expected an object of fields.");
        }

        // ----- Multipart --------------------------------------------------------------------------------------

        [Fact]
        public async Task H5_H6_multipart_sends_one_part_per_row_and_one_per_file_in_order()
        {
            var body = Parts(
                new { key = "title", type = "text", value = "Q3 {{x}}" },
                new { key = "doc", type = "file", value = " a " },
                new { key = "pics", type = "file", value = "[\"a\",\"b\"]" },
                new { key = "empty", type = "text", value = "" });

            using var content = await Build(HttpBodyContentType.Multipart, body);

            content!.Headers.ContentType!.MediaType.Should().Be("multipart/form-data");
            content.Headers.ContentType.Parameters.Should().Contain(p => p.Name == "boundary");
            var parts = await ReadParts(content);
            parts.Select(p => p.Name).Should().Equal("title", "doc", "pics", "pics", "empty");
            parts.Select(p => p.FileName).Should().Equal(null, "e2e-a.txt", "e2e-a.txt", "e2e-b.png", null);
            parts[0].Bytes.Should().Equal(Encoding.UTF8.GetBytes("Q3 X-VALUE"));
            parts[1].Bytes.Should().Equal(TextFile);
            parts[1].ContentType.Should().Be("text/plain");
            parts[3].Bytes.Should().Equal(PngFile);
            parts[3].ContentType.Should().Be("image/png");
            parts[4].Bytes.Should().BeEmpty("a blank text value is an empty part");
            _storage.Calls.Select(c => c.FileId).Should().Equal("a", "a", "b");
        }

        [Fact]
        public async Task H6_a_file_value_that_is_a_json_array_value_lists_its_files()
        {
            var body = new JArray(new JObject { ["key"] = "pics", ["type"] = "FILE", ["value"] = new JArray("a", " ", "b") });

            using var content = await Build(HttpBodyContentType.Multipart, body);

            (await ReadParts(content!)).Select(p => p.FileName).Should().Equal("e2e-a.txt", "e2e-b.png");
        }

        [Fact]
        public void Text_that_looks_like_an_array_but_is_not_a_list_of_strings_is_one_id()
        {
            var plan = Plan(HttpBodyContentType.Multipart, Parts(
                new { key = "a", type = "file", value = "[1,2]" },
                new { key = "b", type = "file", value = "[not json" }));

            plan.Files.Select(f => f.FileId).Should().Equal("[1,2]", "[not json");
        }

        [Fact]
        public async Task Any_row_type_other_than_file_is_a_text_part()
        {
            using var content = await Build(HttpBodyContentType.Multipart, Parts(new { key = "n", type = "string", value = "1" }));

            (await ReadParts(content!)).Single().FileName.Should().BeNull();
            _storage.Calls.Should().BeEmpty();
        }

        [Fact]
        public void E3_an_empty_multipart_has_no_parts()
        {
            var error = PlanError(HttpBodyContentType.Multipart, new JArray());

            error.Code.Should().Be("EmptyMultipartBody");
            error.Message.Should().Be("Multipart body has no parts.");
        }

        [Fact]
        public void E5_a_part_whose_name_fills_to_blank_names_its_row()
        {
            PlanError(HttpBodyContentType.Multipart, Parts(new { key = "a", type = "text", value = "" }, new { key = " ", type = "text", value = "x" }))
                .Message.Should().Be("A body field has no name (row 2).");
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("[]")]
        public void E6_a_file_value_that_fills_to_blank_has_no_file_id(string value)
        {
            var error = PlanError(HttpBodyContentType.Multipart, Parts(new { key = "doc", type = "file", value }));

            error.Code.Should().Be("BlankFileId");
            error.Message.Should().Be("Multipart part 'doc' has no file ID.");
        }

        [Fact]
        public void E8_more_than_ten_files_is_refused_before_any_storage_call()
        {
            var ids = new JArray(Enumerable.Range(0, 11).Select(i => (object)$"f{i}").ToArray());
            var error = PlanError(HttpBodyContentType.Multipart, new JArray(new JObject { ["key"] = "doc", ["type"] = "file", ["value"] = ids }));

            error.Code.Should().Be("TooManyFiles");
            error.Message.Should().Be("The request has 11 files; at most 10 are allowed.");
            _storage.Calls.Should().BeEmpty();
        }

        [Theory]
        [InlineData("\"hello\"")]
        [InlineData("{\"a\":1}")]
        [InlineData("[\"a\"]")]
        public void E13_multipart_needs_a_list_of_part_objects(string json)
        {
            PlanError(HttpBodyContentType.Multipart, JToken.Parse(json)).Message
                .Should().Be("Body does not match the body type 'multipart': expected a list of parts.");
        }

        [Fact]
        public async Task C8_a_content_type_header_is_ignored_for_multipart_but_other_content_headers_apply()
        {
            var headers = new Dictionary<string, string> { ["content-type"] = "text/plain", ["Content-Language"] = "en" };

            using var content = await Build(HttpBodyContentType.Multipart, Parts(new { key = "t", type = "text", value = "1" }), headers);

            content!.Headers.ContentType!.MediaType.Should().Be("multipart/form-data");
            content.Headers.ContentLanguage.Should().Equal("en");
        }

        [Fact]
        public async Task E7_a_missing_file_names_the_file_and_its_part_and_sends_nothing()
        {
            var plan = Plan(HttpBodyContentType.Multipart, Parts(new { key = "doc", type = "file", value = "missing-id" }));

            var act = () => _builder.BuildAsync(plan, NoHeaders, new WorkflowFileScope("tenant-1", "org-1"), _temp);

            var error = (await act.Should().ThrowAsync<HttpRequestBodyException>()).Which;
            error.Code.Should().Be("FileNotReadable");
            error.Message.Should().Be("File 'missing-id' in 'doc' could not be read. It is missing, or this workflow run has no access to it.");
            error.ForItem(0).Should().EndWith(" (item 1)");
        }

        // ----- Binary file ------------------------------------------------------------------------------------

        [Fact]
        public async Task H7_a_binary_file_is_the_whole_body_with_the_type_from_its_name()
        {
            using var content = await Build(HttpBodyContentType.Binary, " b ");

            content!.Headers.ContentType!.MediaType.Should().Be("image/png");
            content.Headers.ContentLength.Should().Be(PngFile.Length);
            (await content.ReadAsByteArrayAsync()).Should().Equal(PngFile);
            _storage.Calls.Should().ContainSingle().Which.FileId.Should().Be("b");
        }

        [Fact]
        public async Task An_unknown_file_extension_is_octet_stream()
        {
            _storage.Add("c", "noext", [9]);

            using var content = await Build(HttpBodyContentType.Binary, "c");

            content!.Headers.ContentType!.MediaType.Should().Be("application/octet-stream");
        }

        [Theory]
        [InlineData(HttpBodyContentType.Binary, "b")]
        [InlineData(HttpBodyContentType.BinaryBase64, "data:text/plain;base64,aGVsbG8=")]
        [InlineData(HttpBodyContentType.Text, "x")]
        public async Task H10_a_content_type_header_replaces_the_computed_one(HttpBodyContentType type, string body)
        {
            var headers = new Dictionary<string, string> { ["CONTENT-TYPE"] = "text/plain", ["Content-Disposition"] = "inline" };

            using var content = await Build(type, body, headers);

            content!.Headers.ContentType!.ToString().Should().Be("text/plain");
            content.Headers.ContentDisposition!.DispositionType.Should().Be("inline");
        }

        [Fact]
        public async Task A_content_length_header_never_replaces_the_contents_own_length()
        {
            var headers = new Dictionary<string, string> { ["Content-Length"] = "999" };

            using var content = await Build(HttpBodyContentType.Binary, "b", headers);

            content!.Headers.ContentLength.Should().Be(PngFile.Length);
            content.Headers.GetValues("Content-Length").Should().ContainSingle();
        }

        [Fact]
        public void E12_a_binary_file_value_with_several_ids_is_refused()
        {
            var error = PlanError(HttpBodyContentType.Binary, "[\"a\",\"b\"]");

            error.Code.Should().Be("MultipleBinaryFiles");
            error.Message.Should().Be("Binary body takes one file; 2 were given.");
        }

        [Theory]
        [InlineData(HttpBodyContentType.Binary, "")]
        [InlineData(HttpBodyContentType.Binary, "  ")]
        [InlineData(HttpBodyContentType.Binary, "[]")]
        [InlineData(HttpBodyContentType.BinaryBase64, "")]
        [InlineData(HttpBodyContentType.BinaryBase64, " ")]
        public void E4_a_blank_binary_body_is_empty(HttpBodyContentType type, string body)
        {
            var error = PlanError(type, body);

            error.Code.Should().Be("EmptyBinaryBody");
            error.Message.Should().Be("Binary body is empty: set a file ID or base64 data.");
        }

        [Fact]
        public void E4_a_base64_value_that_fills_to_blank_is_empty()
        {
            var act = () => _builder.Plan(HttpBodyContentType.BinaryBase64, "{{gone}}", _ => " ", FillJson);

            act.Should().Throw<HttpRequestBodyException>().Which.Code.Should().Be("EmptyBinaryBody");
        }

        // ----- Binary base64 ----------------------------------------------------------------------------------

        [Fact]
        public async Task H8_a_data_uri_is_decoded_with_its_type()
        {
            using var content = await Build(HttpBodyContentType.BinaryBase64, "data:text/plain;base64,aGVsbG8=");

            content!.Headers.ContentType!.ToString().Should().Be("text/plain");
            content.Headers.ContentLength.Should().Be(5);
            (await content.ReadAsStringAsync()).Should().Be("hello");
            _storage.Calls.Should().BeEmpty();
        }

        [Theory]
        [InlineData("aGVsbG8=")]
        [InlineData("aGVs\nbG8=")]
        [InlineData("data:;base64,aGVsbG8=")]
        [InlineData("DATA:;BASE64,aGVsbG8=")]
        public async Task H8_plain_base64_is_octet_stream(string body)
        {
            using var content = await Build(HttpBodyContentType.BinaryBase64, body);

            content!.Headers.ContentType!.MediaType.Should().Be("application/octet-stream");
            (await content.ReadAsStringAsync()).Should().Be("hello");
        }

        [Fact]
        public async Task Data_uri_parameters_are_kept_on_the_type()
        {
            using var content = await Build(HttpBodyContentType.BinaryBase64, "data:text/plain;charset=utf-8;base64,aGVsbG8=");

            content!.Headers.ContentType!.MediaType.Should().Be("text/plain");
            content.Headers.ContentType.CharSet.Should().Be("utf-8");
        }

        [Fact]
        public async Task Base64_longer_than_one_decode_chunk_is_decoded_whole()
        {
            var bytes = Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7)).ToArray();
            var encoded = Convert.ToBase64String(bytes, Base64FormattingOptions.InsertLineBreaks);

            using var content = await Build(HttpBodyContentType.BinaryBase64, encoded);

            (await content!.ReadAsByteArrayAsync()).Should().Equal(bytes);
            _temp.Paths.Should().ContainSingle();
        }

        [Theory]
        [InlineData("@@@")]
        [InlineData("aGVsbG8")]
        [InlineData("data:text/plain,hello")]
        [InlineData("data:text/plain;base64")]
        [InlineData("data:not a type;base64,aGVsbG8=")]
        [InlineData("data:text/plain;base64,")]
        public void E11_invalid_base64_or_data_uri_is_refused(string body)
        {
            var error = PlanError(HttpBodyContentType.BinaryBase64, body);

            error.Code.Should().Be("InvalidBase64");
            error.Message.Should().Be("Binary body is not valid base64.");
        }

        [Fact]
        public void E9_decoded_base64_over_the_limit_is_refused_before_decoding()
        {
            var builder = new HttpRequestBodyBuilder(_storage.Resolver(new WorkflowFileOptions { MaxTotalBytes = 4 }));

            var act = () => builder.Plan(HttpBodyContentType.BinaryBase64, "aGVsbG8=", Fill, FillJson);

            act.Should().Throw<HttpRequestBodyException>().Which.Code.Should().Be("BodyTooLarge");
        }

        [Fact]
        public async Task C10_the_decoded_base64_temp_file_is_deleted_with_the_temp_files()
        {
            var content = await Build(HttpBodyContentType.BinaryBase64, "aGVsbG8=");
            var path = _temp.Paths.Single();
            File.Exists(path).Should().BeTrue();

            content!.Dispose();
            _temp.Dispose();

            File.Exists(path).Should().BeFalse();
        }

        [Fact]
        public void The_saved_files_are_listed_only_for_file_bodies()
        {
            Plan(HttpBodyContentType.Text, "a").Files.Should().BeEmpty();
            Plan(HttpBodyContentType.BinaryBase64, "aGVsbG8=").Files.Should().BeEmpty();
            Plan(HttpBodyContentType.Binary, "a").Files.Should().Equal(new WorkflowFileRequest("a", "body"));
        }

        [Theory]
        [InlineData("Content-Type", true)]
        [InlineData(" content-length ", true)]
        [InlineData("Content-Disposition", true)]
        [InlineData("Authorization", false)]
        [InlineData("X-Custom", false)]
        public void IsContentHeader_knows_the_content_headers(string name, bool expected)
            => HttpRequestBodyBuilder.IsContentHeader(name).Should().Be(expected);

        private static async Task<List<SentPart>> ReadParts(HttpContent content)
        {
            var parts = new List<SentPart>();
            foreach (var part in (MultipartFormDataContent)content)
            {
                var disposition = part.Headers.ContentDisposition;
                parts.Add(new SentPart(
                    disposition?.Name?.Trim('"'),
                    disposition?.FileNameStar ?? disposition?.FileName?.Trim('"'),
                    part.Headers.ContentType?.MediaType,
                    await part.ReadAsByteArrayAsync()));
            }
            return parts;
        }
    }
}

namespace Workflow.DomainService.Tests
{
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class HttpRequestBodyPerformanceCollection
    {
        public const string Name = "HttpRequestBodyPerformance";
    }

    /// <summary>
    /// Spec §5 / C15: 10 × 5 MiB files sent through multipart. Files are streamed to temp files and sent with
    /// <see cref="StreamContent"/>, so the process's working set must grow by less than 64 MiB during the step.
    /// Runs alone (no parallel tests) so other tests' allocations do not count. The elapsed time and a plain
    /// download-then-upload of the same files are written to the test output for the PR.
    /// </summary>
    [Collection(HttpRequestBodyPerformanceCollection.Name)]
    public sealed class HttpRequestBodyPerformanceTests
    {
        private const int FileCount = 10;
        private const long FileBytes = 5L * 1024 * 1024;
        private const long WorkingSetBudget = 64L * 1024 * 1024;
        private readonly Xunit.Abstractions.ITestOutputHelper _output;

        public HttpRequestBodyPerformanceTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

        [Fact]
        public async Task C15_ten_5MiB_files_grow_the_working_set_by_less_than_64MiB()
        {
            var storage = new FakeStorage();
            for (var i = 0; i < FileCount; i++) storage.AddGenerated($"f{i}", $"file{i}.bin", FileBytes);
            var builder = new HttpRequestBodyBuilder(storage.Resolver());
            var rows = new Newtonsoft.Json.Linq.JArray(Enumerable.Range(0, FileCount).Select(i =>
                new Newtonsoft.Json.Linq.JObject { ["key"] = "f", ["type"] = "file", ["value"] = $"f{i}" }));
            var endpoint = new Endpoint { CountOnly = true };
            var client = new HttpClient(endpoint);

            // Warm up the code paths once with a small file, so JIT and first-use allocations are not counted.
            storage.AddGenerated("warm", "warm.bin", 1024);
            await SendOnce(builder, client, new Newtonsoft.Json.Linq.JArray(
                new Newtonsoft.Json.Linq.JObject { ["key"] = "f", ["type"] = "file", ["value"] = "warm" }));

            var (peakGrowth, elapsed) = await Measure(() => SendOnce(builder, client, rows));
            var (plainGrowth, plainElapsed) = await Measure(() => PlainDownloadThenUpload(storage, client));

            endpoint.BytesCounted.Should().BeGreaterThan(2 * FileCount * FileBytes, "both passes sent every byte");
            _output.WriteLine(
                $"C15 step: peak working-set growth {peakGrowth / 1048576.0:F1} MiB, elapsed {elapsed.TotalMilliseconds:F0} ms; " +
                $"plain download-then-upload: growth {plainGrowth / 1048576.0:F1} MiB, elapsed {plainElapsed.TotalMilliseconds:F0} ms");
            peakGrowth.Should().BeLessThan(WorkingSetBudget);
        }

        private static async Task SendOnce(HttpRequestBodyBuilder builder, HttpClient client, Newtonsoft.Json.Linq.JArray rows)
        {
            using var temp = new WorkflowTempFiles();
            var plan = builder.Plan(HttpBodyContentType.Multipart, rows, s => s, s => s);
            using var content = await builder.BuildAsync(plan, new Dictionary<string, string>(), new WorkflowFileScope("tenant-1", "org-1"), temp);
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://example.test/upload") { Content = content };
            using var response = await client.SendAsync(request);
        }

        /// <summary>The comparison: each file downloaded to a temp file by hand, then all uploaded as one multipart body.</summary>
        private static async Task PlainDownloadThenUpload(FakeStorage storage, HttpClient client)
        {
            var paths = new List<string>();
            try
            {
                var download = new HttpClient(storage.Server);
                for (var i = 0; i < FileCount; i++)
                {
                    var path = Path.Combine(Path.GetTempPath(), $"blocks-wf-plain-{Guid.NewGuid():N}.tmp");
                    paths.Add(path);
                    await using var source = await download.GetStreamAsync(FakeStorage.UrlPrefix + $"f{i}");
                    await using var target = File.Create(path);
                    await source.CopyToAsync(target);
                }
                using var content = new MultipartFormDataContent();
                foreach (var path in paths)
                    content.Add(new StreamContent(File.OpenRead(path)), "f", Path.GetFileName(path));
                using var response = await client.PostAsync("https://example.test/upload", content);
            }
            finally
            {
                foreach (var path in paths) File.Delete(path);
            }
        }

        private static async Task<(long PeakGrowth, TimeSpan Elapsed)> Measure(Func<Task> action)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            process.Refresh();
            var before = process.WorkingSet64;
            var peak = before;
            using var stop = new CancellationTokenSource();
            var sampler = Task.Run(async () =>
            {
                using var self = System.Diagnostics.Process.GetCurrentProcess();
                while (!stop.IsCancellationRequested)
                {
                    self.Refresh();
                    peak = Math.Max(peak, self.WorkingSet64);
                    await Task.Delay(5);
                }
            });
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            await action();
            stopwatch.Stop();
            await stop.CancelAsync();
            await sampler;
            process.Refresh();
            peak = Math.Max(peak, process.WorkingSet64);
            return (peak - before, stopwatch.Elapsed);
        }
    }
}
