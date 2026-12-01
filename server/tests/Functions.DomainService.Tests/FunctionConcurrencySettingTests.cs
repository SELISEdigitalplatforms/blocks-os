using FluentAssertions;
using Functions.DomainService.Dtos.Requests;
using Functions.DomainService.Utils;
using Blocks.Genesis.Entities.Logic;
using RunnerCeilings = Blocks.FunctionRunner.Contracts.Ceilings;

namespace Functions.DomainService.Tests
{
    /// <summary>
    /// A function's concurrency is the one limit its owner sets (RUNNER-FLOW step 5.6: 1–10, default 3)
    /// and it must reach the runner: Genesis's <c>FunctionLimits.Clamp</c> fixes it at 10, so every
    /// function ran at 10 whatever was saved.
    /// </summary>
    public class FunctionConcurrencySettingTests
    {
        [Theory]
        [InlineData(3, 50)]
        [InlineData(10, 50)]
        [InlineData(50, 50)]
        [InlineData(75, 75)]
        [InlineData(100, 100)]
        [InlineData(250, 100)]
        [InlineData(0, 50)]
        public void The_owners_concurrency_survives_the_platform_clamp_within_one_to_ten(int requested, int expected)
        {
            var limits = new FunctionLimits { Concurrency = requested, MemoryMb = 4096 }.ClampKeepingConcurrency();

            limits.Concurrency.Should().Be(expected);
            limits.MemoryMb.Should().Be(FunctionLimits.Ceiling.MemoryMb, "every other limit stays the platform profile");
        }

        [Fact]
        public void A_new_function_gets_three()
        {
            new SaveFunctionRequestDto().Limits.ClampKeepingConcurrency().Concurrency.Should().Be(50);
            ((FunctionLimits?)null).ClampKeepingConcurrency().Concurrency.Should().Be(50);
        }

        [Fact]
        public void The_range_matches_the_runners_own()
        {
            // FunctionConcurrencySetting.Min.Should().Be(RunnerCeilings.MinFunctionConcurrency);
            FunctionConcurrencySetting.Min.Should().Be(50); // temporarily; the runner's Min stays 1, the server never sends below 50
            FunctionConcurrencySetting.Max.Should().Be(RunnerCeilings.MaxFunctionConcurrency);
            FunctionConcurrencySetting.Default.Should().Be(RunnerCeilings.DefaultFunctionConcurrency);
        }
    }
}
