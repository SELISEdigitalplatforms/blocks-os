import { describe, expect, it } from "vitest";
import {
  mapOrganizationConfigFromApi,
  mapSignUpSettingFromApi,
} from "@blocks-idp/iam/utils/normalize-tenant-config";

describe("normalize-tenant-config", () => {
  it("maps organization config from PascalCase API keys", () => {
    expect(
      mapOrganizationConfigFromApi({
        ItemId: "org-1",
        AllowOrgCreationFromCloud: true,
        AllowOrgCreationFromConstruct: false,
        AllowOrgCreationFromSignup: true,
        AllowOrgCreationFromPortal: false,
        IsMultiOrgEnabled: true,
        ConsentForMultiOrgEnable: true,
        DefaultRoleOnOrgCreation: ["member"],
        DefaultPermissionOnOrgCreation: ["read"],
      }),
    ).toMatchObject({
      itemId: "org-1",
      allowCreationFromCloud: true,
      allowCreationFromConstruct: false,
      allowOrgCreationFromSignup: true,
      allowOrgCreationFromPortal: false,
      isMultiOrgEnabled: true,
      consentForMultiOrgEnable: true,
      defaultRoleOnOrgCreation: ["member"],
      defaultPermissionOnOrgCreation: ["read"],
    });
  });

  it("maps organization config from camelCase API keys with plural role fields", () => {
    expect(
      mapOrganizationConfigFromApi({
        itemId: "org-1",
        allowOrgCreationFromCloud: true,
        allowOrgCreationFromConstruct: false,
        allowOrgCreationFromSignup: true,
        allowOrgCreationFromPortal: false,
        isMultiOrgEnabled: true,
        defaultRolesOnOrgCreation: ["member"],
        defaultPermissionsOnOrgCreation: ["read"],
        keepOrgRolesSameAsDefaultRoles: false,
        keepOrgPermissionsSameAsDefaultPermissions: true,
      }),
    ).toMatchObject({
      itemId: "org-1",
      allowCreationFromCloud: true,
      allowCreationFromConstruct: false,
      allowOrgCreationFromSignup: true,
      allowOrgCreationFromPortal: false,
      isMultiOrgEnabled: true,
      consentForMultiOrgEnable: false,
      defaultRoleOnOrgCreation: ["member"],
      defaultPermissionOnOrgCreation: ["read"],
      keepOrgRolesSameAsDefaultRoles: false,
      keepOrgPermissionsSameAsDefaultPermissions: true,
    });
  });

  it("does not infer consent from isMultiOrgEnabled when consent is false", () => {
    expect(
      mapOrganizationConfigFromApi({
        allowOrgCreationFromCloud: true,
        allowOrgCreationFromConstruct: true,
        allowOrgCreationFromSignup: false,
        allowOrgCreationFromPortal: false,
        isMultiOrgEnabled: true,
        consentForMultiOrgEnable: false,
        itemId: "6daed74c-976c-460e-8ec4-a34186f58452",
      }),
    ).toMatchObject({
      itemId: "6daed74c-976c-460e-8ec4-a34186f58452",
      isMultiOrgEnabled: true,
      consentForMultiOrgEnable: false,
    });
  });

  it("maps signup settings from camelCase API keys", () => {
    expect(
      mapSignUpSettingFromApi({
        isSignUpEnable: true,
        isEmailPasswordSignUpEnabled: true,
        isSSoSignUpEnabled: false,
        defaultRolesForNewUser: ["user"],
        defaultPermissionsForNewUser: ["view"],
      }),
    ).toMatchObject({
      itemId: "",
      isSignUpEnable: true,
      isEmailPasswordSignUpEnabled: true,
      isSSoSignUpEnabled: false,
      defaultRolesForNewUser: ["user"],
      defaultPermissionsForNewUser: ["view"],
    });
  });

  // C1: missing or not a boolean reads as off; it never turns on isSignUpEnable.
  it.each([
    ["missing", {}, false],
    ["null", { isEmailOtpSignUpEnabled: null }, false],
    ["a string", { isEmailOtpSignUpEnabled: "true" }, false],
    ["true (camelCase)", { isEmailOtpSignUpEnabled: true }, true],
    ["true (PascalCase)", { IsEmailOtpSignUpEnabled: true }, true],
  ])("maps isEmailOtpSignUpEnabled when %s", (_case, raw, expected) => {
    const mapped = mapSignUpSettingFromApi(raw);
    expect(mapped.isEmailOtpSignUpEnabled).toBe(expected);
    expect(mapped.isSignUpEnable).toBe(false);
    expect(mapped.isEmailPasswordSignUpEnabled).toBe(false);
    expect(mapped.isSSoSignUpEnabled).toBe(false);
  });

  it("computes isSignUpEnable when omitted from API response", () => {
    expect(
      mapSignUpSettingFromApi({
        isEmailPasswordSignUpEnabled: false,
        isSSoSignUpEnabled: true,
        defaultRolesForNewUser: [],
        defaultPermissionsForNewUser: [],
      }).isSignUpEnable,
    ).toBe(true);
  });

  it("maps auto-join fields from either casing and defaults when missing", () => {
    expect(
      mapOrganizationConfigFromApi({
        IsSignupAutoJoinEnabled: true,
        SignupAutoJoinOrganizationId: "org-sales",
      }),
    ).toMatchObject({ isSignupAutoJoinEnabled: true, signupAutoJoinOrganizationId: "org-sales" });
    expect(
      mapOrganizationConfigFromApi({
        isSignupAutoJoinEnabled: true,
        signupAutoJoinOrganizationId: "default",
      }),
    ).toMatchObject({ isSignupAutoJoinEnabled: true, signupAutoJoinOrganizationId: "default" });
    expect(mapOrganizationConfigFromApi({})).toMatchObject({
      isSignupAutoJoinEnabled: false,
      signupAutoJoinOrganizationId: null,
    });
  });

  it("maps the disabled-organization sign-in flag from either casing and defaults to false", () => {
    expect(
      mapOrganizationConfigFromApi({ AllowNoOrgSignInForDisabledOrganizations: true }),
    ).toMatchObject({ allowNoOrgSignInForDisabledOrganizations: true });
    expect(
      mapOrganizationConfigFromApi({ allowNoOrgSignInForDisabledOrganizations: true }),
    ).toMatchObject({ allowNoOrgSignInForDisabledOrganizations: true });
    // An older IAM omits the key (C2).
    expect(mapOrganizationConfigFromApi({})).toMatchObject({
      allowNoOrgSignInForDisabledOrganizations: false,
    });
  });
});
