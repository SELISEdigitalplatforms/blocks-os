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
}
