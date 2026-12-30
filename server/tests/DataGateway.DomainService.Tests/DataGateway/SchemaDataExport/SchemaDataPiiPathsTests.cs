using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Helpers;
using FluentAssertions;

namespace DataGateway.DomainService.Tests.SchemaDataExport;

/// <summary>#345 §6.5, H4, C7: the PII paths of a published entity, its DTOs, arrays of DTOs and dotted inner copies.</summary>
public class SchemaDataPiiPathsTests
{
    private static FieldDefinition Field(string name, string type = "String", bool pii = false, bool isArray = false) =>
        new() { Name = name, Type = type, IsPIIData = pii, IsArray = isArray };

    private static SchemaDefinition Schema(string name, SchemaType type, params FieldDefinition[] fields) =>
        new() { SchemaName = name, SchemaType = type, Fields = [.. fields] };

    private static Dictionary<string, SchemaDefinition> Dtos(params SchemaDefinition[] dtos) =>
        dtos.ToDictionary(d => d.SchemaName, StringComparer.Ordinal);

    [Fact]
    public void TopLevel_Dto_And_ArrayOfDto_Are_Collected_Distinct_And_Ordinally_Sorted_H4()
    {
        var address = Schema("AddressDto", SchemaType.Dto, Field("street"), Field("zip", pii: true));
        var customer = Schema("CustomerDto", SchemaType.Dto, Field("name"), Field("email", pii: true), Field("addresses", "AddressDto", isArray: true));
        var entity = Schema("Order", SchemaType.Entity,
            Field("total", "Float"), Field("phone", pii: true), Field("customer", "CustomerDto"), Field("Zeta", pii: true),
            // the dotted inner copy of customer.email, flagged too: listed once
            Field("customer.email", pii: true));

        var paths = SchemaDataPiiPaths.Collect(entity, Dtos(address, customer));

        paths.Should().Equal("Zeta", "customer.addresses.zip", "customer.email", "phone");
    }

    [Fact]
    public void A_Flag_Only_On_The_Dotted_Inner_Copy_Still_Counts()
    {
        var customer = Schema("CustomerDto", SchemaType.Dto, Field("email"));
        var entity = Schema("Order", SchemaType.Entity, Field("customer", "CustomerDto"), Field("customer.email", pii: true));

        SchemaDataPiiPaths.Collect(entity, Dtos(customer)).Should().Equal("customer.email");
    }

    [Fact]
    public void No_Pii_Gives_An_Empty_List()
    {
        var entity = Schema("Order", SchemaType.Entity, Field("total", "Float"), Field("customer", "Unknown"));

        SchemaDataPiiPaths.Collect(entity, Dtos()).Should().BeEmpty();
    }

    [Fact]
    public void Dtos_That_Refer_To_Each_Other_Stop_At_The_Nesting_Limit()
    {
        var a = Schema("A", SchemaType.Dto, Field("secret", pii: true), Field("b", "B"));
        var b = Schema("B", SchemaType.Dto, Field("a", "A"));
        var entity = Schema("Order", SchemaType.Entity, Field("a", "A"));

        var paths = SchemaDataPiiPaths.Collect(entity, Dtos(a, b));

        // a (level 1) -> b (2) -> a (3): the limit of three DTO levels ends the cycle.
        paths.Should().Equal("a.b.a.secret", "a.secret");
    }

    [Fact]
    public void A_Pii_Dto_Field_And_Its_Flagged_Children_Are_All_Listed()
    {
        var customer = Schema("CustomerDto", SchemaType.Dto, Field("email", pii: true), Field("name"));
        var entity = Schema("Order", SchemaType.Entity, Field("customer", "CustomerDto", pii: true));

        SchemaDataPiiPaths.Collect(entity, Dtos(customer)).Should().Equal("customer", "customer.email");
    }
}
