using System.Text.Json;
using DataGateway.Rest.Import;
using FluentAssertions;

namespace DataGateway.DomainService.Tests.Rest.Import;

/// <summary>T5: a message that would show a value of the file is replaced; field names and rule text are kept.</summary>
public sealed class ImportValueGuardTests
{
    private static JsonElement Record(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Theory]
    [InlineData("The value 'abc-12' is not allowed.", true)]
    [InlineData("abc-12 is taken", true)]
    [InlineData("Reference abc-12.", true)]
    [InlineData("Field 'Name' is required.", false)]
    [InlineData("Value xabc-12 differs", false)]
    [InlineData("Value abc-123 differs", false)]
    [InlineData("ABC-12 differs in case", false)]
    public void A_string_value_counts_only_as_a_whole_token(string message, bool shows) =>
        ImportValueGuard.ShowsAnyValue(message, [Record("""{"Name":"abc-12"}""")]).Should().Be(shows);

    [Fact]
    public void Numbers_and_nested_values_count_and_field_names_do_not()
    {
        var record = Record("""{"Price":4711,"Address":{"City":"Springfield"},"Tags":["blue-tag"]}""");

        ImportValueGuard.ShowsAnyValue("Price must be at most 100, not 4711.", [record]).Should().BeTrue();
        ImportValueGuard.ShowsAnyValue("Springfield is unknown", [record]).Should().BeTrue();
        ImportValueGuard.ShowsAnyValue("Tag blue-tag is unknown", [record]).Should().BeTrue();
        ImportValueGuard.ShowsAnyValue("Field 'Address.City' is required.", [record]).Should().BeFalse();
        ImportValueGuard.ShowsAnyValue("Price must be at most 47110.", [record]).Should().BeFalse();
    }

    [Fact]
    public void A_one_character_value_counts_only_when_quoted()
    {
        var record = Record("""{"Grade":"A"}""");

        ImportValueGuard.ShowsAnyValue("A record with the same value already exists.", [record]).Should().BeFalse();
        ImportValueGuard.ShowsAnyValue("Value 'A' is not allowed.", [record]).Should().BeTrue();
    }

    [Fact]
    public void A_value_the_gateway_prints_after_reading_it_counts_too()
    {
        var record = Record("""{"Weight":2.0,"Size":1e3,"Code":"  padded-code  ","When":"2024-01-01T10:00:00Z"}""");
        var when = DateTime.Parse("2024-01-01T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind);

        ImportValueGuard.ShowsAnyValue("Weight '2' is too small", [record]).Should().BeTrue();
        ImportValueGuard.ShowsAnyValue("Size 1000 is too big", [record]).Should().BeTrue();
        ImportValueGuard.ShowsAnyValue("Code padded-code is unknown", [record]).Should().BeTrue();
        ImportValueGuard.ShowsAnyValue($"Date {when} is too early", [record]).Should().BeTrue();
    }

    [Fact]
    public void The_gateways_default_reference_messages_are_always_hidden()
    {
        var record = Record("""{"ParentId":"x"}""");

        ImportValueGuard.ShowsAnyValue("Value '42' of Product.ParentId was not found in Product.ItemId.", [record]).Should().BeTrue();
        ImportValueGuard.ShowsAnyValue("Value 'y' of Product.Code already exists in Blocked.Code.", [record]).Should().BeTrue();
        ImportValueGuard.ShowsAnyValue("The parent must exist.", [record]).Should().BeFalse();
    }

    [Theory]
    [InlineData(4, "Duplicate.", 5)]
    [InlineData(null, "Item 2: Value is missing.", 3)]
    [InlineData(null, "A record with the same value already exists.", null)]
    public void An_engine_error_names_its_record_from_the_item_index_or_the_item_prefix(int? itemIndex, string message, int? record) =>
        DataImportJob.RecordOf(itemIndex, message).Should().Be(record);
}
