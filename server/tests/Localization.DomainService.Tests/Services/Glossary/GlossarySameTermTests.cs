using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using GlossaryModel = Localization.DomainService.Services.Glossary;

namespace Localization.DomainService.Tests
{
    /// <summary>A save that adds a spelling of another glossary's term ("Reg Doc Blocks" for "RegDocBlocks") is refused.</summary>
    public class GlossarySameTermTests
    {
        private readonly Mock<IGlossaryRepository> _repository = new();
        private readonly GlossaryManagementService _service;

        public GlossarySameTermTests()
        {
            Localization.DomainService.Tests.Shared.TestBlocksContext.Set();
            var validator = new Mock<IValidator<GlossaryModel>>();
            validator.Setup(v => v.ValidateAsync(It.IsAny<GlossaryModel>(), default))
                .ReturnsAsync(new FluentValidation.Results.ValidationResult());
            _repository.Setup(r => r.ReplaceAsync(It.IsAny<BlocksGlossary>(), It.IsAny<int?>())).ReturnsAsync(true);
            _service = new GlossaryManagementService(validator.Object, new Mock<ILogger<GlossaryManagementService>>().Object,
                _repository.Object, new Mock<IKeyRepository>().Object);
        }

        private void Stored(params BlocksGlossary[] glossaries)
        {
            _repository.Setup(r => r.GetAllEntitiesAsync(It.IsAny<string>())).ReturnsAsync(glossaries.ToList());
            foreach (var glossary in glossaries)
                _repository.Setup(r => r.GetStoredByIdAsync(glossary.ItemId)).ReturnsAsync(glossary);
        }

        private static BlocksGlossary Term(string id, string name, GlossaryStatus status = GlossaryStatus.Approved, params string[] variants) => new()
        {
            ItemId = id,
            Name = name,
            NormalizedName = GlossaryMapper.NormalizedName(name),
            SchemaVersion = 2,
            Status = status,
            Rule = GlossaryRule.Keep,
            Variants = variants.ToList(),
            Version = 1
        };

        private void VerifyNothingWritten()
        {
            _repository.Verify(r => r.InsertAsync(It.IsAny<BlocksGlossary>()), Times.Never);
            _repository.Verify(r => r.ReplaceAsync(It.IsAny<BlocksGlossary>(), It.IsAny<int?>()), Times.Never);
        }

        [Theory]
        [InlineData("Reg Doc Blocks")]
        [InlineData("RegDoc Blocks")]
        [InlineData("regdocblocks")]
        [InlineData("Reg-Doc-Blocks")]
        public async Task Creating_another_spelling_of_a_term_is_refused_naming_the_existing_glossary(string name)
        {
            Stored(Term("g1", "RegDocBlocks"));

            var result = await _service.SaveGlossaryAsync(new GlossaryModel { Name = name });

            result.Success.Should().BeFalse();
            result.ValidationErrors.Should().ContainSingle(e => e.PropertyName == nameof(GlossaryModel.Name)
                && e.ErrorMessage == GlossaryManagementService.SameTermMessage(name, "RegDocBlocks"));
            VerifyNothingWritten();
        }

        [Fact]
        public async Task A_variant_that_is_another_glossarys_term_is_refused_on_the_variants()
        {
            Stored(Term("g1", "RegDocBlocks"));

            var result = await _service.SaveGlossaryAsync(new GlossaryModel { Name = "Registry", Variants = new List<string> { "Reg Doc Blocks" } });

            result.ValidationErrors.Should().ContainSingle(e => e.PropertyName == nameof(GlossaryModel.Variants));
            VerifyNothingWritten();
        }

        [Fact]
        public async Task A_name_matching_another_glossarys_variant_is_refused()
        {
            Stored(Term("g1", "Blocks Platform", GlossaryStatus.Approved, "RegDocBlocks"));

            var result = await _service.SaveGlossaryAsync(new GlossaryModel { Name = "Reg Doc Blocks" });

            result.ValidationErrors.Should().ContainSingle(e => e.ErrorMessage == GlossaryManagementService.SameTermMessage("Reg Doc Blocks", "Blocks Platform"));
        }

        [Fact]
        public async Task Different_terms_and_deprecated_glossaries_do_not_block()
        {
            Stored(Term("g1", "RegDocBlocks", GlossaryStatus.Deprecated), Term("g2", "Setup"));

            (await _service.SaveGlossaryAsync(new GlossaryModel { Name = "Reg Doc Blocks" })).Success.Should().BeTrue();
            (await _service.SaveGlossaryAsync(new GlossaryModel { Name = "Setup Wizard" })).Success.Should().BeTrue();
        }

        [Fact]
        public async Task A_split_spelling_of_a_one_part_term_is_refused_since_it_would_also_match_the_joined_text()
        {
            // A glossary "Set up" (two parts) also matches the text "Setup", so it would compete with "Setup".
            Stored(Term("g2", "Setup"));

            (await _service.SaveGlossaryAsync(new GlossaryModel { Name = "Set up" })).Success.Should().BeFalse();
        }

        [Fact]
        public async Task Editing_a_glossary_that_already_shares_a_spelling_is_allowed_when_its_spellings_do_not_change()
        {
            // Older data: two glossaries for one term. Editing other fields must keep working.
            var stored = Term("g2", "Reg Doc Blocks");
            Stored(Term("g1", "RegDocBlocks"), stored);

            var result = await _service.SaveGlossaryAsync(new GlossaryModel { ItemId = "g2", Name = "Reg Doc Blocks", Context = "new context" });

            result.Success.Should().BeTrue();
        }

        [Fact]
        public async Task Respelling_a_glossarys_own_name_is_allowed()
        {
            Stored(Term("g1", "Reg Doc Blocks"));

            var result = await _service.SaveGlossaryAsync(new GlossaryModel { ItemId = "g1", Name = "RegDocBlocks" });

            result.Success.Should().BeTrue();
        }
    }
}
