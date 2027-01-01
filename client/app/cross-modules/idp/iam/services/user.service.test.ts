import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import { http } from "@/lib/http/http-client";
import { UserService } from "./user.service";
import { UserAccountService } from "./account.service";
import {
  PERMISSION_ENDPOINTS,
  ROLE_ENDPOINTS,
  USER_ENDPOINTS,
} from "../constants/endpoint.constant";
import { TEST_PROJECT_KEY } from "@/test-utils/__mocks__/data.mock";
import {
  mockGetUsersPayload,
  mockUsersResponse,
  mockUser,
  mockCreateUserPayload,
  mockUpdateUserPayload,
  mockGetSignUpSettingPayload,
  mockSaveSignUpSettingPayload,
  mockSaveRolesAndPermissionsPayload,
  mockGetSessionsPayload,
  mockGetHistoriesPayload,
  mockGetUserRolesPayload,
  mockGetUserPermissionsPayload,
  mockSuccessResponse,
  MOCK_USER_ITEM_ID,
} from "../../test-utils/__mocks__";

vi.mock("@/lib/http/http-client", () => mockHttpClientFactory());
vi.mock("@/lib/utils", () => ({
  parseMongoDBString: vi.fn((str: string) => str),
}));

describe("UserService", () => {
  let service: UserService;

  beforeEach(() => {
    service = new UserService(new UserAccountService());
    vi.clearAllMocks();
  });

  afterEach(() => {
    vi.clearAllMocks();
  });

  // ─── getUsers ─────────────────────────────────────────────────────────────
  describe("getUsers", () => {
    it("should POST to the correct endpoint with payload", async () => {
      vi.mocked(http.post).mockResolvedValue(mockUsersResponse);

      const result = await service.getUsers(mockGetUsersPayload);

      expect(http.post).toHaveBeenCalledWith(
        USER_ENDPOINTS.GET_USERS,
        mockGetUsersPayload,
        undefined,
        { absoluteUrl: true },
      );
      expect(result).toEqual(mockUsersResponse);
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.post).mockRejectedValue(new Error("Network error"));

      await expect(service.getUsers(mockGetUsersPayload)).rejects.toThrow("Network error");
    });
  });

  // ─── getUser ──────────────────────────────────────────────────────────────
  describe("getUser", () => {
    it("should GET from the correct endpoint", async () => {
      const mockResponse = { data: mockUser };
      vi.mocked(http.get).mockResolvedValue(mockResponse);

      const result = await service.getUser();

      expect(http.get).toHaveBeenCalledWith(USER_ENDPOINTS.GET_USERS, undefined, {
        absoluteUrl: true,
      });
      expect(result).toEqual(mockResponse);
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.get).mockRejectedValue(new Error("Network error"));

      await expect(service.getUser()).rejects.toThrow("Network error");
    });
  });

  // ─── getUserById ──────────────────────────────────────────────────────────
  describe("getUserById", () => {
    it("should GET with correct query params", async () => {
      const payload = { id: MOCK_USER_ITEM_ID, projectKey: TEST_PROJECT_KEY };
      vi.mocked(http.get).mockResolvedValue({ data: mockUser });

      const result = await service.getUserById(payload);

      expect(http.get).toHaveBeenCalledWith(
        `${USER_ENDPOINTS.GET_USERS}/${payload.id}`,
        undefined,
        { absoluteUrl: true },
      );
      // The service normalizes the API record: roles/permissions become
      // org-scoped records and the Organizations* aliases are backfilled.
      expect(result).toEqual({
        data: {
          ...mockUser,
          OrganizationsRoles: mockUser.roles,
          OrganizationsPermissions: mockUser.permissions,
        },
      });
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.get).mockRejectedValue(new Error("Network error"));

      await expect(
        service.getUserById({ id: MOCK_USER_ITEM_ID, projectKey: TEST_PROJECT_KEY }),
      ).rejects.toThrow("Network error");
    });

    // IAM answers 200 with an empty `data` for an id it has no user for.
    it("should resolve with data null when IAM returns data null", async () => {
      vi.mocked(http.get).mockResolvedValue({ data: null, errors: null });

      const result = await service.getUserById({
        id: MOCK_USER_ITEM_ID,
        projectKey: TEST_PROJECT_KEY,
      });

      expect(result).toEqual({ data: null, errors: null });
    });

    it("should resolve with data null when IAM returns no data field", async () => {
      vi.mocked(http.get).mockResolvedValue({});

      const result = await service.getUserById({
        id: MOCK_USER_ITEM_ID,
        projectKey: TEST_PROJECT_KEY,
      });

      expect(result).toEqual({ data: null });
    });

    it("should still read the legacy OrganizationIds field for an existing user", async () => {
      vi.mocked(http.get).mockResolvedValue({
        data: { ...mockUser, organizationIds: [], OrganizationIds: ["org-1"], roles: ["admin"] },
      });

      const result = await service.getUserById({
        id: MOCK_USER_ITEM_ID,
        projectKey: TEST_PROJECT_KEY,
      });

      expect(result.data?.organizationIds).toEqual(["org-1"]);
      expect(result.data?.roles).toEqual({ "org-1": ["admin"] });
    });
  });

  // ─── addUser ──────────────────────────────────────────────────────────────
  describe("isUserExist", () => {
    it("should POST the address in the body, never in the URL", async () => {
      vi.mocked(http.post).mockResolvedValue({ userId: "u1", organizationIds: ["org-a"] });

      const result = await service.isUserExist("a+b@test.com");

      expect(http.post).toHaveBeenCalledWith(
        USER_ENDPOINTS.EXISTS,
        { email: "a+b@test.com" },
        undefined,
        { absoluteUrl: true },
      );
      expect(http.get).not.toHaveBeenCalled();
      expect(result).toEqual({ userId: "u1", organizationIds: ["org-a"] });
    });
  });

  describe("addUser", () => {
    it("should POST to the correct endpoint with payload", async () => {
      vi.mocked(http.post).mockResolvedValue(mockSuccessResponse);

      const result = await service.addUser(mockCreateUserPayload);

      expect(http.post).toHaveBeenCalledWith(
        USER_ENDPOINTS.CREATE,
        mockCreateUserPayload,
        undefined,
        { absoluteUrl: true },
      );
      expect(result).toEqual(mockSuccessResponse);
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.post).mockRejectedValue(new Error("Network error"));

      await expect(service.addUser(mockCreateUserPayload)).rejects.toThrow("Network error");
    });
  });

  // ─── updateUser ───────────────────────────────────────────────────────────
  describe("updateUser", () => {
    it("reads the current record and POSTs the merged body", async () => {
      // updateUser is read-modify-write: the endpoint replaces the whole
      // record, so the service GETs the latest record first and merges the
      // requested changes on top.
      vi.mocked(http.get).mockResolvedValue({ data: mockUser });
      vi.mocked(http.post).mockResolvedValue(mockSuccessResponse);

      const result = await service.updateUser(mockUpdateUserPayload);

      expect(http.get).toHaveBeenCalledWith(
        `${USER_ENDPOINTS.GET_USERS}/${mockUpdateUserPayload.itemId}`,
        undefined,
        { absoluteUrl: true },
      );
      expect(http.post).toHaveBeenCalledWith(
        `${USER_ENDPOINTS.GET_USERS}/${mockUpdateUserPayload.itemId}`,
        expect.objectContaining({
          itemId: mockUpdateUserPayload.itemId,
          firstName: mockUpdateUserPayload.firstName,
          // Untouched fields of the current record survive the update.
          email: mockUser.email,
        }),
        undefined,
        { absoluteUrl: true },
      );
      expect(result).toEqual(mockSuccessResponse);
    });

    it("should reject before posting when the user does not exist", async () => {
      vi.mocked(http.get).mockResolvedValue({ data: null, errors: null });

      await expect(service.updateUser(mockUpdateUserPayload)).rejects.toThrow("User not found");
      expect(http.post).not.toHaveBeenCalled();
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.get).mockResolvedValue({ data: mockUser });
      vi.mocked(http.post).mockRejectedValue(new Error("Network error"));

      await expect(service.updateUser(mockUpdateUserPayload)).rejects.toThrow("Network error");
    });
  });

  // ─── getSignUpSetting ─────────────────────────────────────────────────────
  describe("getSignUpSetting", () => {
    it("should GET without query params and map the response", async () => {
      vi.mocked(http.get).mockResolvedValue({
        IsEmailPasswordSignUpEnabled: true,
        IsSSoSignUpEnabled: false,
        ItemId: "signup-001",
      });

      const result = await service.getSignUpSetting(mockGetSignUpSettingPayload);

      expect(http.get).toHaveBeenCalledWith(USER_ENDPOINTS.GET_SIGNUP_SETTING, undefined, {
        absoluteUrl: true,
      });
      expect(result).toEqual({
        itemId: "signup-001",
        createdDate: "",
        lastUpdatedDate: "",
        createdBy: "",
        language: "",
        lastUpdatedBy: "",
        organizationIds: [],
        tags: [],
        isSignUpEnable: true,
        isEmailPasswordSignUpEnabled: true,
        isSSoSignUpEnabled: false,
        isEmailOtpSignUpEnabled: false,
        defaultRolesForNewUser: [],
        defaultPermissionsForNewUser: [],
      });
    });

    it("should map isEmailOtpSignUpEnabled from the response", async () => {
      vi.mocked(http.get).mockResolvedValue({ isEmailOtpSignUpEnabled: true });

      const result = await service.getSignUpSetting(mockGetSignUpSettingPayload);

      expect(result.isEmailOtpSignUpEnabled).toBe(true);
      expect(result.isSignUpEnable).toBe(false);
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.get).mockRejectedValue(new Error("Network error"));

      await expect(service.getSignUpSetting(mockGetSignUpSettingPayload)).rejects.toThrow(
        "Network error",
      );
    });
  });

  // ─── saveSignUpSetting ────────────────────────────────────────────────────
  describe("saveSignUpSetting", () => {
    it("should POST to the correct endpoint with payload", async () => {
      vi.mocked(http.post).mockResolvedValue(mockSuccessResponse);

      const result = await service.saveSignUpSetting(mockSaveSignUpSettingPayload);

      expect(http.post).toHaveBeenCalledWith(
        USER_ENDPOINTS.SAVE_SIGNUP_SETTING,
        {
          isSignUpEnable: true,
          isEmailPasswordSignUpEnabled: true,
          isSSoSignUpEnabled: false,
          isEmailOtpSignUpEnabled: false,
          defaultRolesForNewUserOnSignUp: ["user"],
          defaultPermissionsForNewUserOnSignUp: ["blocks-idp::self-service"],
        },
        undefined,
        { absoluteUrl: true },
      );
      expect(result).toEqual(mockSuccessResponse);
    });

    it("should always send isEmailOtpSignUpEnabled", async () => {
      vi.mocked(http.post).mockResolvedValue(mockSuccessResponse);

      await service.saveSignUpSetting({
        ...mockSaveSignUpSettingPayload,
        isEmailOtpSignUpEnabled: true,
      });

      expect(vi.mocked(http.post).mock.calls[0][1]).toMatchObject({
        isSignUpEnable: true,
        isEmailOtpSignUpEnabled: true,
      });
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.post).mockRejectedValue(new Error("Network error"));

      await expect(service.saveSignUpSetting(mockSaveSignUpSettingPayload)).rejects.toThrow(
        "Network error",
      );
    });
  });

  // ─── saveRolesAndPermissions ──────────────────────────────────────────────
  describe("saveRolesAndPermissions", () => {
    it("should POST to the correct endpoint with payload", async () => {
      vi.mocked(http.post).mockResolvedValue(mockSuccessResponse);

      const result = await service.saveRolesAndPermissions(mockSaveRolesAndPermissionsPayload);

      expect(http.post).toHaveBeenCalledWith(
        USER_ENDPOINTS.SAVE_ROLES_AND_PERMISSIONS,
        mockSaveRolesAndPermissionsPayload,
        undefined,
        { absoluteUrl: true },
      );
      expect(result).toEqual(mockSuccessResponse);
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.post).mockRejectedValue(new Error("Network error"));

      await expect(
        service.saveRolesAndPermissions(mockSaveRolesAndPermissionsPayload),
      ).rejects.toThrow("Network error");
    });
  });

  // ─── getSessions ──────────────────────────────────────────────────────────
  describe("getSessions", () => {
    it("should GET with correct query params and parse response", async () => {
      const rawResponse = {
        data: ['{"device":"Chrome"}', '{"device":"Firefox"}'],
        totalCount: 2,
        errors: null,
      };
      vi.mocked(http.get).mockResolvedValue(rawResponse);

      const result = await service.getSessions(mockGetSessionsPayload);

      expect(http.get).toHaveBeenCalledWith(
        `${USER_ENDPOINTS.GET_SESSIONS}?page=${mockGetSessionsPayload.page}&pageSize=${mockGetSessionsPayload.pageSize}&projectkey=${mockGetSessionsPayload.projectKey}&filter.userId=${mockGetSessionsPayload.filter.UserId}`,
        undefined,
        { absoluteUrl: true },
      );
      expect(result.totalCount).toBe(2);
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.get).mockRejectedValue(new Error("Network error"));

      await expect(service.getSessions(mockGetSessionsPayload)).rejects.toThrow("Network error");
    });
  });

  // ─── getHistories ─────────────────────────────────────────────────────────
  describe("getHistories", () => {
    it("should GET with correct query params and parse response", async () => {
      const rawResponse = {
        data: ['{"action":"login"}'],
        totalCount: 1,
        errors: null,
      };
      vi.mocked(http.get).mockResolvedValue(rawResponse);

      const result = await service.getHistories(mockGetHistoriesPayload);

      expect(http.get).toHaveBeenCalledWith(
        `${USER_ENDPOINTS.GET_HISTORIES}?page=${mockGetHistoriesPayload.page}&pageSize=${mockGetHistoriesPayload.pageSize}&projectkey=${mockGetHistoriesPayload.projectKey}&filter.userId=${mockGetHistoriesPayload.filter.UserId}`,
        undefined,
        { absoluteUrl: true },
      );
      expect(result.totalCount).toBe(1);
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.get).mockRejectedValue(new Error("Network error"));

      await expect(service.getHistories(mockGetHistoriesPayload)).rejects.toThrow("Network error");
    });
  });

  // ─── getUserRoles ─────────────────────────────────────────────────────────
  describe("getUserRoles", () => {
    it("should resolve the user's role slugs through the role list endpoint", async () => {
      const mockResponse = { data: [{ slug: "admin" }], totalCount: 1, errors: null };
      vi.mocked(http.get).mockResolvedValue({
        data: { ...mockUser, organizationIds: ["org-1", "org-2"], roles: ["admin", "viewer"] },
        errors: null,
      });
      vi.mocked(http.post).mockResolvedValue(mockResponse);

      const result = await service.getUserRoles(mockGetUserRolesPayload);

      expect(http.get).toHaveBeenCalledWith(
        `${USER_ENDPOINTS.GET_USERS}/${mockGetUserRolesPayload.userId}`,
        undefined,
        { absoluteUrl: true },
      );
      // The same slugs are scoped to both organizations; they must be sent once.
      expect(http.post).toHaveBeenCalledWith(
        ROLE_ENDPOINTS.GET_ROLES,
        { page: 0, pageSize: 2, filter: { slugs: ["admin", "viewer"] } },
        undefined,
        { absoluteUrl: true },
      );
      expect(result).toEqual(mockResponse);
    });

    it("should not call the role endpoint when the user has no roles", async () => {
      vi.mocked(http.get).mockResolvedValue({
        data: { ...mockUser, organizationIds: [], roles: [] },
        errors: null,
      });

      const result = await service.getUserRoles(mockGetUserRolesPayload);

      expect(http.post).not.toHaveBeenCalled();
      expect(result).toEqual({ data: [], totalCount: 0, errors: null });
    });

    it("should return an empty list when the user does not exist", async () => {
      vi.mocked(http.get).mockResolvedValue({ data: null, errors: null });

      const result = await service.getUserRoles(mockGetUserRolesPayload);

      expect(http.post).not.toHaveBeenCalled();
      expect(result).toEqual({ data: [], totalCount: 0, errors: null });
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.get).mockRejectedValue(new Error("Network error"));

      await expect(service.getUserRoles(mockGetUserRolesPayload)).rejects.toThrow("Network error");
    });
  });

  // ─── getUserPermissions ───────────────────────────────────────────────────
  describe("getUserPermissions", () => {
    it("should resolve the user's resources through the permission list endpoint", async () => {
      const mockResponse = { data: [{ resource: "read" }], totalCount: 1, errors: null };
      vi.mocked(http.get).mockResolvedValue({
        data: { ...mockUser, organizationIds: ["org-1"], permissions: ["read", "write"] },
        errors: null,
      });
      vi.mocked(http.post).mockResolvedValue(mockResponse);

      const result = await service.getUserPermissions(mockGetUserPermissionsPayload);

      expect(http.post).toHaveBeenCalledWith(
        PERMISSION_ENDPOINTS.GET_PERMISSIONS,
        { page: 0, pageSize: 2, filter: { resources: ["read", "write"] } },
        undefined,
        { absoluteUrl: true },
      );
      expect(result).toEqual(mockResponse);
    });

    it("should not call the permission endpoint when the user has none", async () => {
      vi.mocked(http.get).mockResolvedValue({
        data: { ...mockUser, organizationIds: [], permissions: [] },
        errors: null,
      });

      const result = await service.getUserPermissions(mockGetUserPermissionsPayload);

      expect(http.post).not.toHaveBeenCalled();
      expect(result).toEqual({ data: [], totalCount: 0, errors: null });
    });

    it("should return an empty list when the user does not exist", async () => {
      vi.mocked(http.get).mockResolvedValue({});

      const result = await service.getUserPermissions(mockGetUserPermissionsPayload);

      expect(http.post).not.toHaveBeenCalled();
      expect(result).toEqual({ data: [], totalCount: 0, errors: null });
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.get).mockRejectedValue(new Error("Network error"));

      await expect(service.getUserPermissions(mockGetUserPermissionsPayload)).rejects.toThrow(
        "Network error",
      );
    });
  });

  // ─── adminResetPassword ───────────────────────────────────────────────────
  describe("adminResetPassword", () => {
    // Must hit the protected admin endpoint, not the public auth/recover (which asks a captcha).
    it("should POST the user id to the admin reset endpoint", async () => {
      vi.mocked(http.post).mockResolvedValue(mockSuccessResponse);

      const result = await service.adminResetPassword({ userId: "u1" });

      expect(http.post).toHaveBeenCalledWith(
        USER_ENDPOINTS.RESET_PASSWORD,
        { userId: "u1" },
        undefined,
        { absoluteUrl: true },
      );
      expect(USER_ENDPOINTS.RESET_PASSWORD).toMatch(/\/iam\/users\/reset-password$/);
      expect(result).toEqual(mockSuccessResponse);
    });
  });

  // ─── accountDeactivate ────────────────────────────────────────────────────
  describe("accountDeactivate", () => {
    // IAM's deactivate takes only the user id; the tenant comes from the impersonated token.
    it("should POST exactly the user id to users/deactivate", async () => {
      vi.mocked(http.post).mockResolvedValue(mockSuccessResponse);

      const result = await service.accountDeactivate({ userId: "u1" });

      expect(http.post).toHaveBeenCalledWith(
        USER_ENDPOINTS.DEACTIVATE,
        { userId: "u1" },
        undefined,
        { absoluteUrl: true },
      );
      expect(USER_ENDPOINTS.DEACTIVATE).toMatch(/\/iam\/users\/deactivate$/);
      expect(result).toEqual(mockSuccessResponse);
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.post).mockRejectedValue(new Error("Network error"));

      await expect(service.accountDeactivate({ userId: "u1" })).rejects.toThrow("Network error");
    });
  });

  // ─── accountActivateByAdmin ───────────────────────────────────────────────
  describe("accountActivateByAdmin", () => {
    // The admin reinstatement, not the user's own code-based auth/activate.
    it("should POST the user id and reason to users/activate", async () => {
      const response = { isSuccess: true, itemId: "u1", errors: null };
      vi.mocked(http.post).mockResolvedValue(response);

      const result = await service.accountActivateByAdmin({ userId: "u1", reason: "Rejoined" });

      expect(http.post).toHaveBeenCalledWith(
        USER_ENDPOINTS.ACTIVATE,
        { userId: "u1", reason: "Rejoined" },
        undefined,
        { absoluteUrl: true },
      );
      expect(USER_ENDPOINTS.ACTIVATE).toMatch(/\/iam\/users\/activate$/);
      expect(result).toEqual(response);
    });

    it("should throw when the API call fails", async () => {
      vi.mocked(http.post).mockRejectedValue(new Error("Network error"));

      await expect(
        service.accountActivateByAdmin({ userId: "u1", reason: "Rejoined" }),
      ).rejects.toThrow("Network error");
    });
  });
});
