namespace DataGateway.DomainService.Tests.LockIn;

// #271 (G0-G9): Product's OwnerUserId has its own Write and Edit levels Custom and no column policy covers it (Address:
// its own Edit Custom). A non-impersonated caller is refused when it sets or changes such a field; sending the stored
// value back, changing other fields, or a client's null are accepted as before. The goldens show the data unchanged
// and no events for each refusal.
public partial class MutationLockInTests
{
    private static string UpdateP1(string input) =>
        $$"""mutation { updateProduct(where: { ItemId: { eq: "p1" } }, input: { {{input}} }) { {{Single}} } }""";

    [Fact]
    public Task UpdateUncoveredCustom_NoColumnPolicyAtAll_Refused_G0() => RunAsync("update-uncovered-custom-no-policy-refused",
        UpdateP1("""OwnerUserId: "u2" """), LockInCaller.User("u1"), LockInTenant.WithUncoveredCustomFieldOnly);

    [Fact]
    public Task UpdateUncoveredCustom_OtherColumnPolicies_Refused_G1() => RunAsync("update-uncovered-custom-refused",
        UpdateP1("""OwnerUserId: "u2" """), LockInCaller.User("u1"), LockInTenant.WithUncoveredCustomField);

    [Fact]
    public Task InsertUncoveredCustom_Refused_G2() => RunAsync("insert-uncovered-custom-refused",
        Insert("""{ ItemId: "p9", Title: "Lamp", OwnerUserId: "u1" }"""), LockInCaller.User("u1"), LockInTenant.WithUncoveredCustomField);

    [Fact]
    public Task InsertManyUncoveredCustom_OneItem_NothingStored_G3() => RunAsync("insertMany-uncovered-custom-refused", $$"""
        mutation { insertManyProduct(input: [{ ItemId: "p7", Title: "Lamp" }, { ItemId: "p8", Title: "Desk", OwnerUserId: "u1" }]) { {{Bulk}} } }
        """, LockInCaller.User("u1"), LockInTenant.WithUncoveredCustomField);

    [Fact]
    public Task UpdateManyUncoveredCustom_RefusedPerRecord_NothingChanged_G4() => RunAsync("updateMany-uncovered-custom-refused", $$"""
        mutation { updateManyProduct(where: { Owner: { eq: "u1" } }, input: { OwnerUserId: "u2" }) { {{Single}} } }
        """, LockInCaller.User("u1"), LockInTenant.WithUncoveredCustomField);

    [Fact]
    public Task UpdateUncoveredCustom_StoredValueSentBack_Accepted_G5() => RunAsync("update-uncovered-custom-same-value",
        UpdateP1("""OwnerUserId: "u1", Title: "Alpha 2" """), LockInCaller.User("u1"), LockInTenant.WithUncoveredCustomField);

    [Fact]
    public Task UpdateUncoveredCustom_NestedChange_NamesTheTopLevelField_G6() => RunAsync("update-uncovered-custom-nested-refused",
        UpdateP1("""Address: { City: "Bern", Zip: "8000" }"""), LockInCaller.User("u1"), LockInTenant.WithUncoveredCustomField);

    [Fact]
    public Task UpdateUncoveredCustom_OtherFieldOnly_Accepted_G7() => RunAsync("update-uncovered-custom-other-field",
        UpdateP1("""Title: "Alpha 2" """), LockInCaller.User("u1"), LockInTenant.WithUncoveredCustomField);

    [Fact]
    public Task UpdateUncoveredCustom_ClientNull_IgnoredAndOtherFieldsApplied_G8() => RunAsync("update-uncovered-custom-null-ignored",
        UpdateP1("""OwnerUserId: null, Title: "Alpha 3" """), LockInCaller.User("u1"), LockInTenant.WithUncoveredCustomField);

    [Fact]
    public Task UpdateUncoveredCustom_Anonymous_Refused_G9() => RunAsync("update-uncovered-custom-anonymous-refused",
        UpdateP1("""OwnerUserId: "u2" """), LockInCaller.Anonymous, LockInTenant.WithUncoveredCustomFieldPublic);
}
