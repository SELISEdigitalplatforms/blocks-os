using Blocks.Genesis.Entities.Data;
using DomainService.Storage;
using FluentAssertions;
using Storage.DomainService.Utilities;

namespace Storage.DomainService.Tests;

/// <summary>
/// Private files are stored in a private container per tenant (`{tenant}-private`) instead of the tenant's
/// public container. The provider builds its Azure clients internally, so the pure parts are tested here:
/// which keys count as private, the private container's name, and how the delete outcomes of the private
/// and the legacy public container are combined while existing private files are being moved.
/// </summary>
public class AzurePrivateContainerRoutingTests
{
    // ---------------- IsPrivateKey ----------------

    [Fact]
    public void Final_keys_built_for_private_files_are_private()
    {
        var key = StorageKeyBuilder.BuildFinalKey(AccessModifier.Private, "file-1", "version-1", "contract.pdf");

        AzureBlobStorageService.IsPrivateKey(key).Should().BeTrue();
    }

    [Fact]
    public void Final_keys_built_for_public_files_are_not_private()
    {
        var key = StorageKeyBuilder.BuildFinalKey(AccessModifier.Public, "file-1", "version-1", "logo.png");

        AzureBlobStorageService.IsPrivateKey(key).Should().BeFalse();
    }

    [Theory]
    [InlineData("Private/file-1/version-1/contract.pdf", true)]
    [InlineData("Public/file-1/version-1/logo.png", false)]
    [InlineData("private/file-1/version-1/contract.pdf", false)]
    [InlineData("PrivateFile.pdf", false)]
    [InlineData("Public/Private/contract.pdf", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_keys_starting_with_the_exact_Private_segment_are_private(string? key, bool expected)
    {
        AzureBlobStorageService.IsPrivateKey(key).Should().Be(expected);
    }

    // ---------------- GetPrivateContainerName ----------------

    [Theory]
    [InlineData("a1b2c3d4", "a1b2c3d4-private")]
    [InlineData("ABCD1234", "abcd1234-private")]
    public void Private_container_is_the_sanitized_tenant_plus_private_suffix(string tenant, string expected)
    {
        AzureBlobStorageService.GetPrivateContainerName(tenant).Should().Be(expected);
    }

    [Fact]
    public void Private_container_name_never_exceeds_the_Azure_limit()
    {
        var longTenant = new string('a', 80);

        var name = AzureBlobStorageService.GetPrivateContainerName(longTenant);

        name.Length.Should().BeLessThanOrEqualTo(63);
        name.Should().EndWith("-private");
    }

    [Fact]
    public void Private_container_name_differs_from_the_tenant_container()
    {
        AzureBlobStorageService.GetPrivateContainerName("a1b2c3d4").Should().NotBe("a1b2c3d4");
    }

    // ---------------- CombineDeleteOutcomes ----------------

    public static IEnumerable<object[]> CombinedOutcomes()
    {
        var skippedPrimary = BlobDeleteOutcome.Skipped(409, "LeaseIdMissing");
        var skippedLegacy = BlobDeleteOutcome.Skipped(400, "InvalidUri");

        yield return new object[] { BlobDeleteOutcome.Deleted, BlobDeleteOutcome.NotFound, BlobDeleteOutcome.Deleted };
        yield return new object[] { BlobDeleteOutcome.NotFound, BlobDeleteOutcome.Deleted, BlobDeleteOutcome.Deleted };
        yield return new object[] { BlobDeleteOutcome.Deleted, BlobDeleteOutcome.Deleted, BlobDeleteOutcome.Deleted };
        yield return new object[] { BlobDeleteOutcome.NotFound, BlobDeleteOutcome.NotFound, BlobDeleteOutcome.NotFound };
        yield return new object[] { skippedPrimary, BlobDeleteOutcome.Deleted, skippedPrimary };
        yield return new object[] { BlobDeleteOutcome.Deleted, skippedLegacy, skippedLegacy };
        yield return new object[] { skippedPrimary, skippedLegacy, skippedPrimary };
    }

    [Theory]
    [MemberData(nameof(CombinedOutcomes))]
    public void Delete_outcomes_of_both_containers_combine_into_one(BlobDeleteOutcome primary, BlobDeleteOutcome legacy, BlobDeleteOutcome expected)
    {
        AzureBlobStorageService.CombineDeleteOutcomes(primary, legacy).Should().Be(expected);
    }
}
