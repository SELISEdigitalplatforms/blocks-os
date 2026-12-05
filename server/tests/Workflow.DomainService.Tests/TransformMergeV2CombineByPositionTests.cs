using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Workflow.DomainService.Nodes;
using Workflow.DomainService.Nodes.TransformMergeV2;
using Blocks.Genesis.Entities.Logic;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// Merge, Combine by Position: n8n Merge v3 "combine" / "combineByPosition". Every expected output was produced by
    /// n8n's combineByPosition code run against lodash 4 (the same inputs and clash handling), so these rows are n8n's
    /// own results.
    /// </summary>
    public class TransformMergeV2CombineByPositionTests
    {
        private static WorkflowItemExecutionEntity Item(string id, BsonValue output) => new()
        {
            Id = id,
            WorkflowExecutionId = "exec-1",
            TenantId = "t1",
            NodeId = "p",
            NodeExecutionId = "ne-p",
            NodeName = "p",
            Branch = "source",
            ItemIndex = 0,
            ParentItemIds = new List<string>(),
            AncestorMap = new Dictionary<string, string>(),
            Data = new NodeOutputItemData { Output = output },
        };

        /// <summary>Input k gets items "k-0", "k-1", … whose outputs are the given array's entries.</summary>
        private static Dictionary<string, IReadOnlyList<WorkflowItemExecutionEntity>> Inputs(string inputsJson)
        {
            var inputs = BsonSerializer.Deserialize<BsonArray>(inputsJson);
            var byHandle = new Dictionary<string, IReadOnlyList<WorkflowItemExecutionEntity>>();
            for (var k = 0; k < inputs.Count; k++)
            {
                byHandle[$"merge-handle-target-{k + 1}"] = inputs[k].AsBsonArray.Select((output, i) => Item($"{k + 1}-{i}", output)).ToList();
            }
            return byHandle;
        }

        private static BsonDocument Params(int numberInputs, string? clashJson = null, bool? includeUnpaired = null, string? runWhen = null)
        {
            var options = new BsonDocument();
            if (clashJson != null) options["clashHandling"] = new BsonDocument("values", BsonDocument.Parse(clashJson));
            if (includeUnpaired != null) options["includeUnpaired"] = includeUnpaired.Value;
            var parameters = new BsonDocument { { "mode", "combineByPosition" }, { "numberInputs", numberInputs }, { "options", options } };
            if (runWhen != null) parameters["runWhen"] = runWhen;
            return parameters;
        }

        private static Task<NodeExecutionResult> Run(BsonDocument parameters, Dictionary<string, IReadOnlyList<WorkflowItemExecutionEntity>> byHandle)
        {
            var all = byHandle.Values.SelectMany(v => v).ToList();
            return new TransformMergeV2Node().RunAsync(new NodeExecutionContext
            {
                WorkflowExecutionId = "exec-1",
                TenantId = "t1",
                Parameters = parameters,
                InputItems = all,
                IterationCount = all.Count,
                WorkflowContext = new BsonDocument(),
                InputItemsByHandle = byHandle,
            });
        }

        private static List<BsonValue> Outputs(NodeExecutionResult result)
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            return result.OutputItems.Select(o => o.Data.Output).ToList();
        }

        public static TheoryData<string, string?, bool?, string, string> N8nCases => new()
        {
            // name, clash handling values, include unpaired, inputs, n8n's output
            { "no clash handling: last input wins, deep merge, arrays by index", null, null,
                """[[{"a":1,"n":{"x":1,"y":1},"arr":[1,2,3]}], [{"a":2,"n":{"y":2},"arr":[9]}]]""",
                """[{"a":2,"n":{"x":1,"y":2},"arr":[9,2,3]}]""" },
            // Deviation from n8n: n8n also repeats the preferred (last) input's keys without a suffix.
            { "addSuffix, 2 inputs: every key keeps its suffix", """{"resolveClash":"addSuffix"}""", null,
                """[[{"a":1,"b":{"c":1}}], [{"a":2,"d":3}]]""",
                """[{"a_1":1,"b_1":{"c":1},"a_2":2,"d_2":3}]""" },
            { "addSuffix, 3 inputs", """{"resolveClash":"addSuffix"}""", null,
                """[[{"a":1}], [{"a":2}], [{"a":3,"z":true}]]""",
                """[{"a_1":1,"a_2":2,"a_3":3,"z_3":true}]""" },
            { "addSuffix ignores stale nested-field settings", """{"resolveClash":"addSuffix","mergeMode":"shallowMerge","overrideEmpty":true}""", null,
                """[[{"a":1}], [{"a":null}]]""",
                """[{"a_1":1,"a_2":null}]""" },
            { "preferInput1, deep", """{"resolveClash":"preferInput1","mergeMode":"deepMerge"}""", null,
                """[[{"a":1,"n":{"x":1}}], [{"a":2,"n":{"x":2,"y":2}}]]""",
                """[{"a":1,"n":{"x":1,"y":2}}]""" },
            { "preferInput1, merge mode missing means deep", """{"resolveClash":"preferInput1"}""", null,
                """[[{"a":1,"n":{"x":1}}], [{"a":2,"n":{"x":2,"y":2}}]]""",
                """[{"a":1,"n":{"x":1,"y":2}}]""" },
            { "preferLast, shallow: nested fields come from one input", """{"resolveClash":"preferLast","mergeMode":"shallowMerge"}""", null,
                """[[{"a":1,"n":{"x":1,"keep":1}}], [{"a":2,"n":{"x":2}}]]""",
                """[{"a":2,"n":{"x":2}}]""" },
            { "preferLast, deep, minimize empty fields", """{"resolveClash":"preferLast","mergeMode":"deepMerge","overrideEmpty":true}""", null,
                """[[{"a":1,"b":"x","c":"keep","n":{"x":1}}], [{"a":null,"b":"","d":null,"n":{"x":null}}]]""",
                """[{"a":1,"b":"x","c":"keep","n":{"x":1},"d":null}]""" },
            { "preferLast, shallow, minimize empty fields: top level only", """{"resolveClash":"preferLast","mergeMode":"shallowMerge","overrideEmpty":true}""", null,
                """[[{"a":1,"n":{"x":1}}], [{"a":"","n":{"x":null}}]]""",
                """[{"a":1,"n":{"x":null}}]""" },
            { "without minimize empty fields, null and empty text replace", """{"resolveClash":"preferLast","mergeMode":"deepMerge"}""", null,
                """[[{"a":1,"b":"x"}], [{"a":null,"b":""}]]""",
                """[{"a":null,"b":""}]""" },
            { "unknown merge mode: plain deep merge, minimize empty fields not applied", """{"resolveClash":"preferLast","mergeMode":"weird","overrideEmpty":true}""", null,
                """[[{"a":1}], [{"a":null}]]""",
                """[{"a":null}]""" },
            { "unpaired off: up to the shortest input", null, false,
                """[[{"a":1},{"a":2},{"a":3}], [{"b":1}]]""",
                """[{"a":1,"b":1}]""" },
            { "unpaired on: up to the longest input", null, true,
                """[[{"a":1},{"a":2},{"a":3}], [{"b":1}]]""",
                """[{"a":1,"b":1},{"a":2},{"a":3}]""" },
            { "unpaired on with addSuffix", """{"resolveClash":"addSuffix"}""", true,
                """[[{"a":1}], [{"a":2},{"a":3}]]""",
                """[{"a_1":1,"a_2":2},{"a_2":3}]""" },
            { "3 inputs, use earliest version", """{"resolveClash":"preferInput1","mergeMode":"deepMerge"}""", null,
                """[[{"a":1}], [{"a":2,"b":2}], [{"a":3,"b":3,"c":3}]]""",
                """[{"a":1,"b":3,"c":3}]""" },
            { "arrays merge index by index, deeply", null, null,
                """[[{"arr":[{"x":1,"y":1},2,[1,2]]}], [{"arr":[{"x":9},null]}]]""",
                """[{"arr":[{"x":9,"y":1},null,[1,2]]}]""" },
            { "an array replaces an object", null, null, """[[{"v":{"x":1}}], [{"v":[1,2]}]]""", """[{"v":[1,2]}]""" },
            { "an object onto an array sets only its index keys", null, null, """[[{"v":[1,2]}], [{"v":{"0":7,"k":1}}]]""", """[{"v":[7,2]}]""" },
            { "a plain value replaces an object", null, null, """[[{"v":{"x":1}}], [{"v":5}]]""", """[{"v":5}]""" },
            { "an object replaces a plain value", null, null, """[[{"v":5}], [{"v":{"x":1}}]]""", """[{"v":{"x":1}}]""" },
        };

        [Theory]
        [MemberData(nameof(N8nCases))]
        public async Task MatchesN8nAsync(string name, string? clash, bool? includeUnpaired, string inputs, string expected)
        {
            var byHandle = Inputs(inputs);
            var result = await Run(Params(byHandle.Count, clash, includeUnpaired, runWhen: "any"), byHandle);

            new BsonArray(Outputs(result)).Should().Equal(BsonSerializer.Deserialize<BsonArray>(expected), name);
        }

        [Fact]
        public async Task NoPairsOutputsNothingAsync()
        {
            var byHandle = Inputs("""[[{"a":1}], []]""");
            var result = await Run(Params(2, includeUnpaired: false, runWhen: "any"), byHandle);
            Outputs(result).Should().BeEmpty();
        }

        [Fact]
        public async Task AnUnconnectedInputHasNoItemsAsync()
        {
            // Number of Inputs is 3 but only 2 are connected: as in n8n, the third has no items, so nothing pairs.
            var byHandle = Inputs("""[[{"a":1}], [{"b":1}]]""");
            Outputs(await Run(Params(3, runWhen: "any"), byHandle)).Should().BeEmpty();
            Outputs(await Run(Params(3, includeUnpaired: true, runWhen: "any"), byHandle)).Should().Equal(BsonDocument.Parse("""{"a":1,"b":1}"""));
        }

        [Fact]
        public async Task RunWhenAllAnEmptyInputStopsTheNodeEvenWithUnpairedItemsAsync()
        {
            var byHandle = Inputs("""[[{"a":1},{"a":2}], []]""");
            Outputs(await Run(Params(2, includeUnpaired: true), byHandle)).Should().BeEmpty();
            Outputs(await Run(Params(2, includeUnpaired: true, runWhen: "any"), byHandle)).Should().HaveCount(2);
        }

        [Fact]
        public async Task RunWhenAllDifferentNonZeroCountsStillPairAsync()
        {
            var byHandle = Inputs("""[[{"a":1},{"a":2}], [{"b":1}]]""");
            Outputs(await Run(Params(2), byHandle)).Should().HaveCount(1);
            Outputs(await Run(Params(2, includeUnpaired: true), byHandle)).Should().HaveCount(2);
        }

        [Fact]
        public async Task InputListsEverySourceAndParentsAreThePairedItemsAsync()
        {
            var byHandle = Inputs("""[[{"a":1},{"a":2}], [{"b":1}], [{"c":1},{"c":2}]]""");
            var result = await Run(Params(3, includeUnpaired: true), byHandle);

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputItems[0].Data.Input.Should().Be(BsonSerializer.Deserialize<BsonArray>("""[{"a":1},{"b":1},{"c":1}]"""));
            result.OutputItems[0].ParentItemIds.Should().Equal("1-0", "2-0", "3-0");
            result.OutputItems[1].Data.Input.Should().Be(BsonSerializer.Deserialize<BsonArray>("""[{"a":2},null,{"c":2}]"""));
            result.OutputItems[1].ParentItemIds.Should().Equal("1-1", "3-1");
            result.OutputItems.Should().OnlyContain(o => o.Branch == "source");
        }

        [Fact]
        public async Task AnOutputThatIsNotADocumentIsWrappedInDataAsync()
        {
            var byHandle = new Dictionary<string, IReadOnlyList<WorkflowItemExecutionEntity>>
            {
                ["merge-handle-target-1"] = [Item("1-0", 5)],
                ["merge-handle-target-2"] = [Item("2-0", new BsonDocument("id", 7))],
            };
            var result = await Run(Params(2), byHandle);

            Outputs(result).Should().Equal(BsonDocument.Parse("""{"data":5,"id":7}"""));
            result.OutputItems[0].Data.Input.Should().Be(new BsonArray { 5, new BsonDocument("id", 7) });
        }

        [Fact]
        public async Task SourcesAreNotChangedAsync()
        {
            var first = BsonDocument.Parse("""{"n":{"x":1},"arr":[1,2]}""");
            var second = BsonDocument.Parse("""{"n":{"y":2},"arr":[9]}""");
            var byHandle = new Dictionary<string, IReadOnlyList<WorkflowItemExecutionEntity>>
            {
                ["merge-handle-target-1"] = [Item("1-0", first.DeepClone())],
                ["merge-handle-target-2"] = [Item("2-0", second.DeepClone())],
            };
            foreach (var mode in new[] { "deepMerge", "shallowMerge" })
            {
                var result = await Run(Params(2, $$"""{"resolveClash":"preferLast","mergeMode":"{{mode}}"}"""), byHandle);
                result.IsSuccess.Should().BeTrue(result.ErrorMessage);
                result.OutputItems[0].Data.Output["n"].AsBsonDocument["z"] = 1;
            }

            byHandle["merge-handle-target-1"][0].Data.Output.Should().Be(first);
            byHandle["merge-handle-target-2"][0].Data.Output.Should().Be(second);
        }

        [Fact]
        public async Task BlankHandleItemsComeFirstInInput1Async()
        {
            var byHandle = new Dictionary<string, IReadOnlyList<WorkflowItemExecutionEntity>>
            {
                ["merge-handle-target-1"] = [Item("1-0", new BsonDocument("a", "handle"))],
                [""] = [Item("blank", new BsonDocument("a", "blank"))],
                ["merge-handle-target-2"] = [Item("2-0", new BsonDocument("b", 1)), Item("2-1", new BsonDocument("b", 2))],
            };
            Outputs(await Run(Params(2), byHandle)).Should().Equal(
                BsonDocument.Parse("""{"a":"blank","b":1}"""), BsonDocument.Parse("""{"a":"handle","b":2}"""));
        }

        [Theory]
        [InlineData("preferInput3")]
        [InlineData("preferInput0")]
        [InlineData("preferInputX")]
        public async Task PreferringAMissingInputFailsTheStepAsync(string resolveClash)
        {
            var byHandle = Inputs("""[[{"a":1}], [{"a":2}]]""");
            var result = await Run(Params(2, $$"""{"resolveClash":"{{resolveClash}}"}"""), byHandle);

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain(resolveClash);
            result.OutputItems.Should().BeEmpty();
        }

        [Fact]
        public async Task OptionsAreOptionalAsync()
        {
            var byHandle = Inputs("""[[{"a":1}], [{"a":2}]]""");
            var parameters = new BsonDocument { { "mode", "combineByPosition" } };
            Outputs(await Run(parameters, byHandle)).Should().Equal(BsonDocument.Parse("""{"a":2}"""));
        }

        [Fact]
        public async Task AppendIgnoresCombineOptionsAsync()
        {
            var byHandle = Inputs("""[[{"a":1}], [{"a":2}]]""");
            var parameters = Params(2, """{"resolveClash":"addSuffix"}""", true);
            parameters["mode"] = "append";
            Outputs(await Run(parameters, byHandle)).Should().Equal(BsonDocument.Parse("""{"a":1}"""), BsonDocument.Parse("""{"a":2}"""));
        }
    }
}
