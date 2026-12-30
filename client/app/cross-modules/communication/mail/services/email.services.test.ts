import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import {
  mockEmailConfigList,
  mockEmailTemplatesResponse,
  mockEmailTemplate,
  mockEmailUsageResponse,
  mockGetMailBoxMailResponse,
  mockSuccessResponse,
} from "../../test-utils/__mocks__";
import { http } from "@/lib/http/http-client";
import EmailService from "./email.services";
import {
  EMAIL_TEMPLATE_ENDPOINTS,
  MAIL_CONFIG_ENDPOINTS,
  MAIL_ENDPOINTS,
} from "../constants/endpoint.constant";

vi.mock("@/lib/http/http-client", () => mockHttpClientFactory());

const ABSOLUTE_OPTIONS = undefined;
const ABSOLUTE_FLAGS = { absoluteUrl: true };
const mockSaveConfigPayloadForOrg = {
  configurationName: "Acme SMTP",
  configurationId: "",
  host: "smtp.example.com",
  port: 587,
  enableSSL: true,
  senderName: "Acme",
  senderAddress: "orders@acme.example",
  isInbound: false,
  provider: 1,
};

describe("EmailService", () => {
  let service: EmailService;

  beforeEach(() => {
    service = new EmailService();
    vi.clearAllMocks();
  });

  afterEach(() => {
    vi.clearAllMocks();
  });

  describe("fetchEmailConfigs", () => {
    it("should call correct endpoint with pagination params", async () => {
      vi.mocked(http.get).mockResolvedValue(mockEmailConfigList);

      const result = await service.fetchEmailConfigs(0, 10);

      expect(http.get).toHaveBeenCalledWith(
        `${MAIL_CONFIG_ENDPOINTS.GET_CONFIGS}?pageNumber=1&pageSize=10`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(result).toEqual(mockEmailConfigList);
    });

    it("should convert pageNumber from 0-based to 1-based", async () => {
      vi.mocked(http.get).mockResolvedValue(mockEmailConfigList);

      await service.fetchEmailConfigs(2, 20);

      expect(http.get).toHaveBeenCalledWith(
        `${MAIL_CONFIG_ENDPOINTS.GET_CONFIGS}?pageNumber=3&pageSize=20`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
    });

    it("should handle API errors", async () => {
      const error = new Error("Network error");
      vi.mocked(http.get).mockRejectedValue(error);

      await expect(service.fetchEmailConfigs(0, 10)).rejects.toThrow("Network error");
    });

    it("should handle different page sizes", async () => {
      vi.mocked(http.get).mockResolvedValue([]);

      await service.fetchEmailConfigs(0, 50);

      expect(http.get).toHaveBeenCalledWith(
        `${MAIL_CONFIG_ENDPOINTS.GET_CONFIGS}?pageNumber=1&pageSize=50`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
    });
  });

  describe("getEmailSecretConfigs", () => {
    it("should GET Mail/Gets with 1-based pageNumber", async () => {
      vi.mocked(http.get).mockResolvedValue([
        {
          itemId: "cfg-1",
          name: "Default",
          host: "smtp.example.com",
          port: 587,
          enableSSL: false,
          senderName: "Sender",
          senderAddress: "test@example.com",
          senderUserName: "user",
          accountPassword: "pwd",
          isDefault: true,
          isInbound: false,
          provider: 0,
        },
      ]);

      const result = await service.getEmailSecretConfigs(0, 10);

      expect(http.get).toHaveBeenCalledWith(
        `${MAIL_CONFIG_ENDPOINTS.GET_CONFIGS}?pageNumber=1&pageSize=10`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(result.configurations).toHaveLength(1);
      expect(result.configurations[0].itemId).toBe("cfg-1");
      expect(result.configurations[0].configurationName).toBe("Default");
    });

    it("should return empty configurations on empty response", async () => {
      vi.mocked(http.get).mockResolvedValue([]);

      const result = await service.getEmailSecretConfigs();

      expect(result).toEqual({ configurations: [] });
    });
  });

  describe("fetchEmailTemplates", () => {
    // Story #373 Phase 3 H6, H7, C8: the UI's 0-based page index goes out as the os route's 1-based page.
    it.each([
      [0, 1],
      [1, 2],
      [4, 5],
    ])("sends UI page index %i as pageNumber=%i, never 0", async (index, sent) => {
      vi.mocked(http.get).mockResolvedValue(mockEmailTemplatesResponse);

      await service.fetchEmailTemplates({
        pageNumber: index,
        pageSize: 10,
        searchKey: "",
        sortProperty: "Name",
        isDescending: false,
        language: "",
        mailConfigurationId: "",
      });

      const url = new URL(String(vi.mocked(http.get).mock.calls[0][0]), "http://host");
      expect(url.searchParams.get("pageNumber")).toBe(String(sent));
    });

    it("should call correct endpoint with all parameters", async () => {
      vi.mocked(http.get).mockResolvedValue(mockEmailTemplatesResponse);

      const result = await service.fetchEmailTemplates({
        pageNumber: 1,
        pageSize: 10,
        searchKey: "welcome",
        sortProperty: "Name",
        isDescending: false,
        language: "en",
        mailConfigurationId: "config-1",
      });

      expect(http.get).toHaveBeenCalledWith(
        `${EMAIL_TEMPLATE_ENDPOINTS.GET_TEMPLATES}?pageNumber=2&pageSize=10&searchKey=welcome&sortProperty=Name&isDescending=false&language=en&mailConfigurationId=config-1`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(result).toEqual(mockEmailTemplatesResponse);
    });

    it("should use default sort property and direction", async () => {
      vi.mocked(http.get).mockResolvedValue(mockEmailTemplatesResponse);

      await service.fetchEmailTemplates({
        pageNumber: 0,
        pageSize: 10,
        searchKey: "",
        sortProperty: "Name",
        isDescending: false,
        language: "",
        mailConfigurationId: "",
      });

      expect(http.get).toHaveBeenCalledWith(
        `${EMAIL_TEMPLATE_ENDPOINTS.GET_TEMPLATES}?pageNumber=1&pageSize=10&searchKey=&sortProperty=Name&isDescending=false&language=&mailConfigurationId=`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
    });

    it("should handle descending sort", async () => {
      vi.mocked(http.get).mockResolvedValue(mockEmailTemplatesResponse);

      await service.fetchEmailTemplates({
        pageNumber: 0,
        pageSize: 10,
        searchKey: "",
        sortProperty: "CreatedDate",
        isDescending: true,
        language: "en",
        mailConfigurationId: "",
      });

      expect(http.get).toHaveBeenCalledWith(
        `${EMAIL_TEMPLATE_ENDPOINTS.GET_TEMPLATES}?pageNumber=1&pageSize=10&searchKey=&sortProperty=CreatedDate&isDescending=true&language=en&mailConfigurationId=`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
    });

    it("should handle API errors", async () => {
      const error = new Error("Failed to fetch templates");
      vi.mocked(http.get).mockRejectedValue(error);

      await expect(
        service.fetchEmailTemplates({
          pageNumber: 0,
          pageSize: 10,
          searchKey: "",
          sortProperty: "Name",
          isDescending: false,
          language: "",
          mailConfigurationId: "",
        }),
      ).rejects.toThrow("Failed to fetch templates");
    });
  });

  describe("fetchEmailTemplate", () => {
    it("should call correct endpoint with itemId", async () => {
      vi.mocked(http.get).mockResolvedValue(mockEmailTemplate);

      const result = await service.fetchEmailTemplate("template-1");

      expect(http.get).toHaveBeenCalledWith(
        `${EMAIL_TEMPLATE_ENDPOINTS.GET_TEMPLATE}?itemId=template-1`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(result).toEqual(mockEmailTemplate);
    });

    it("should handle API errors", async () => {
      const error = new Error("Template not found");
      vi.mocked(http.get).mockRejectedValue(error);

      await expect(service.fetchEmailTemplate("invalid-id")).rejects.toThrow("Template not found");
    });
  });

  describe("getMailBoxMails", () => {
    // Story #373 Phase 3 H6, H7, C8: the UI's 0-based page index goes out as the os route's 1-based page.
    it.each([
      [0, 1],
      [1, 2],
      [4, 5],
    ])("sends UI page index %i as PageNumber=%i, never 0", async (index, sent) => {
      vi.mocked(http.get).mockResolvedValue(mockEmailUsageResponse);

      await service.getMailBoxMails(index, 10, true);

      const url = new URL(String(vi.mocked(http.get).mock.calls[0][0]), "http://host");
      expect(url.searchParams.get("PageNumber")).toBe(String(sent));
    });

    it("should call correct endpoint with required params only", async () => {
      vi.mocked(http.get).mockResolvedValue(mockEmailUsageResponse);

      const result = await service.getMailBoxMails(1, 10, false);

      expect(http.get).toHaveBeenCalledWith(
        expect.stringContaining(`${MAIL_ENDPOINTS.GET_MAILBOX_MAILS}?`),
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(http.get).toHaveBeenCalledWith(
        expect.stringContaining("PageNumber=2"),
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(http.get).toHaveBeenCalledWith(
        expect.stringContaining("PageSize=10"),
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(http.get).toHaveBeenCalledWith(
        expect.stringContaining("IsInbound=false"),
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(result).toEqual(mockEmailUsageResponse);
    });

    it("should include optional searchText parameter", async () => {
      vi.mocked(http.get).mockResolvedValue(mockEmailUsageResponse);

      await service.getMailBoxMails(0, 10, false, "test search");

      expect(http.get).toHaveBeenCalledWith(
        expect.stringContaining("SearchText=test+search"),
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
    });

    it("should include optional status parameter", async () => {
      vi.mocked(http.get).mockResolvedValue(mockEmailUsageResponse);

      await service.getMailBoxMails(0, 10, false, undefined, "Delivered");

      expect(http.get).toHaveBeenCalledWith(
        expect.stringContaining("Status=Delivered"),
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
    });

    it("should include optional mail server configuration parameter", async () => {
      vi.mocked(http.get).mockResolvedValue(mockEmailUsageResponse);

      await service.getMailBoxMails(
        0,
        10,
        true,
        undefined,
        undefined,
        undefined,
        undefined,
        "cfg-1",
      );

      expect(http.get).toHaveBeenCalledWith(
        expect.stringContaining("MailServerConfigurationId=cfg-1"),
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
    });

    it("should include optional date range parameters", async () => {
      vi.mocked(http.get).mockResolvedValue(mockEmailUsageResponse);

      await service.getMailBoxMails(0, 10, false, undefined, undefined, "2024-01-01", "2024-01-31");

      expect(http.get).toHaveBeenCalledWith(
        expect.stringContaining("SendDateRange.StartDate=2024-01-01"),
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(http.get).toHaveBeenCalledWith(
        expect.stringContaining("SendDateRange.EndDate=2024-01-31"),
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
    });

    it("should include all optional parameters when provided", async () => {
      vi.mocked(http.get).mockResolvedValue(mockEmailUsageResponse);

      await service.getMailBoxMails(0, 10, true, "test", "Sent", "2024-01-01", "2024-01-31");

      const call = vi.mocked(http.get).mock.calls[0][0];
      expect(call).toContain("IsInbound=true");
      expect(call).toContain("SearchText=test");
      expect(call).toContain("Status=Sent");
      expect(call).toContain("SendDateRange.StartDate=2024-01-01");
      expect(call).toContain("SendDateRange.EndDate=2024-01-31");
    });

    it("should handle API errors", async () => {
      const error = new Error("Failed to fetch emails");
      vi.mocked(http.get).mockRejectedValue(error);

      await expect(service.getMailBoxMails(0, 10, false)).rejects.toThrow("Failed to fetch emails");
    });
  });

  describe("getMailBoxMail", () => {
    it("should call correct endpoint with itemId", async () => {
      vi.mocked(http.get).mockResolvedValue(mockGetMailBoxMailResponse);

      const result = await service.getMailBoxMail("msg-123");

      expect(http.get).toHaveBeenCalledWith(
        `${MAIL_ENDPOINTS.GET_MAILBOX_MAIL}?ItemId=msg-123`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(result).toEqual(mockGetMailBoxMailResponse);
    });

    it("should handle API errors", async () => {
      const error = new Error("Email not found");
      vi.mocked(http.get).mockRejectedValue(error);

      await expect(service.getMailBoxMail("invalid-id")).rejects.toThrow("Email not found");
    });
  });

  describe("getMailBoxMailSource", () => {
    it("requests the stored message by its encoded ItemId and returns the file", async () => {
      const file = new Blob(["Subject: hi"], { type: "application/octet-stream" });
      vi.mocked(http.get).mockResolvedValue(file);

      const result = await service.getMailBoxMailSource("row 1/&x");

      expect(http.get).toHaveBeenCalledWith(
        `${MAIL_ENDPOINTS.GET_MAILBOX_MAIL_SOURCE}?ItemId=row%201%2F%26x`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(MAIL_ENDPOINTS.GET_MAILBOX_MAIL_SOURCE).toMatch(/\/api\/os\/Mail\/GetMailBoxMailSource$/);
      expect(result).toBe(file);
    });

    it.each([
      ["JSON", { isSuccess: false, errors: {} }],
      ["text", "Subject: hi"],
      ["nothing", undefined],
    ])("throws when an older API answers with %s instead of a file", async (_, answer) => {
      vi.mocked(http.get).mockResolvedValue(answer);

      await expect(service.getMailBoxMailSource("row-1")).rejects.toThrow(
        "Unexpected message source response",
      );
    });

    it("passes HTTP errors through", async () => {
      vi.mocked(http.get).mockRejectedValue(new Error("Mail not found"));

      await expect(service.getMailBoxMailSource("nope")).rejects.toThrow("Mail not found");
    });
  });

  describe("getMailBoxMailAttachmentFile", () => {
    it("requests the attachment by ItemId and Index and returns the file", async () => {
      const file = new Blob(["pdf"], { type: "application/octet-stream" });
      vi.mocked(http.get).mockResolvedValue(file);

      const result = await service.getMailBoxMailAttachmentFile("row 1/&x", 2);

      expect(http.get).toHaveBeenCalledWith(
        `${MAIL_ENDPOINTS.GET_MAILBOX_MAIL_ATTACHMENT_FILE}?ItemId=row+1%2F%26x&Index=2`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(MAIL_ENDPOINTS.GET_MAILBOX_MAIL_ATTACHMENT_FILE).toMatch(
        /\/api\/os\/Mail\/GetMailBoxMailAttachmentFile$/,
      );
      expect(result).toBe(file);
    });

    it("throws when the answer is not a file", async () => {
      vi.mocked(http.get).mockResolvedValue({ attachment: null, isSuccess: true, errors: null });

      await expect(service.getMailBoxMailAttachmentFile("row-1", 0)).rejects.toThrow(
        "Unexpected attachment response",
      );
    });

    it("passes HTTP errors through", async () => {
      vi.mocked(http.get).mockRejectedValue(new Error("Attachment not found"));

      await expect(service.getMailBoxMailAttachmentFile("row-1", 5)).rejects.toThrow(
        "Attachment not found",
      );
    });
  });

  describe("saveMailConfig", () => {
    it("should call correct endpoint with flat payload", async () => {
      const payload = {
        configurationId: "",
        configurationName: "New Config",
        host: "smtp.example.com",
        port: 587,
        enableSSL: true,
        senderName: "Test",
        senderAddress: "test@example.com",
        senderUserName: "test@example.com",
        accountPassword: "password",
        isInbound: false,
        provider: 1,
      };
      vi.mocked(http.post).mockResolvedValue({ isSuccess: true, errors: null });

      const result = await service.saveMailConfig(payload);

      expect(http.post).toHaveBeenCalledWith(
        MAIL_CONFIG_ENDPOINTS.SAVE_CONFIG,
        payload,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(result.isSuccess).toBe(true);
      expect(result.itemId).toBe("");
    });

    it("should echo configurationId back as itemId for updates", async () => {
      const payload = {
        configurationId: "config-123",
        configurationName: "Updated Config",
        host: "smtp.example.com",
        port: 587,
        enableSSL: true,
        senderName: "Test",
        senderAddress: "test@example.com",
        senderUserName: "test@example.com",
        accountPassword: "password",
        isInbound: false,
        provider: 1,
      };
      vi.mocked(http.post).mockResolvedValue({ isSuccess: true, errors: null });

      const result = await service.saveMailConfig(payload);

      expect(http.post).toHaveBeenCalledWith(
        MAIL_CONFIG_ENDPOINTS.SAVE_CONFIG,
        payload,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(result.itemId).toBe("config-123");
    });

    it("should handle API errors", async () => {
      const error = new Error("Failed to save config");
      vi.mocked(http.post).mockRejectedValue(error);

      const payload = {
        configurationId: "",
        configurationName: "New Config",
        host: "smtp.example.com",
        port: 587,
        enableSSL: true,
        senderName: "Test",
        senderAddress: "test@example.com",
        senderUserName: "test@example.com",
        accountPassword: "password",
        isInbound: false,
        provider: 1,
      };

      await expect(service.saveMailConfig(payload)).rejects.toThrow("Failed to save config");
    });
  });

  describe("sendTestMail", () => {
    it("should call correct endpoint with transformed payload", async () => {
      const data = {
        to: "test@example.com",
        purpose: "test-purpose",
        language: "en",
      };
      const expectedPayload = {
        to: ["test@example.com"],
        purpose: "test-purpose",
        language: "en",
        replyTo: ["test@example.com"],
        isTestMail: true,
      };
      vi.mocked(http.post).mockResolvedValue(mockSuccessResponse);

      const result = await service.sendTestMail(data);

      expect(http.post).toHaveBeenCalledWith(
        MAIL_ENDPOINTS.SEND_TO_ANY,
        expectedPayload,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(result).toEqual(mockSuccessResponse);
    });

    it("should handle API errors", async () => {
      const error = new Error("Failed to send test email");
      vi.mocked(http.post).mockRejectedValue(error);

      const data = {
        to: "test@example.com",
        purpose: "test-purpose",
        language: "en",
      };

      await expect(service.sendTestMail(data)).rejects.toThrow("Failed to send test email");
    });
  });

  describe("saveMailTemplate", () => {
    it("should call correct endpoint with payload", async () => {
      const requestBody = {
        itemId: "",
        mailConfigurationId: "config-1",
        language: "en",
        name: "New Template",
        templateSubject: "Subject",
        generatedBy: "BeeJS",
        templateBody: "<html></html>",
        jsonContent: "{}",
      };
      vi.mocked(http.post).mockResolvedValue(mockSuccessResponse);

      const result = await service.saveMailTemplate(requestBody);

      expect(http.post).toHaveBeenCalledWith(
        EMAIL_TEMPLATE_ENDPOINTS.SAVE_TEMPLATE,
        requestBody,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(result).toEqual(mockSuccessResponse);
    });

    it("should handle update request with itemId", async () => {
      const requestBody = {
        itemId: "template-123",
        name: "Updated Template",
      };
      vi.mocked(http.post).mockResolvedValue(mockSuccessResponse);

      await service.saveMailTemplate(requestBody);

      expect(http.post).toHaveBeenCalledWith(
        EMAIL_TEMPLATE_ENDPOINTS.SAVE_TEMPLATE,
        requestBody,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
    });

    it("should handle API errors", async () => {
      const error = new Error("Failed to save template");
      vi.mocked(http.post).mockRejectedValue(error);

      const requestBody = {
        itemId: "",
        name: "New Template",
      };

      await expect(service.saveMailTemplate(requestBody)).rejects.toThrow(
        "Failed to save template",
      );
    });
  });

  describe("cloneMailTemplate", () => {
    it("should call correct endpoint with payload", async () => {
      const requestBody = {
        itemId: "template-1",
        mailConfigurationId: "config-1",
        language: "en",
        name: "Cloned Template",
        templateSubject: "Cloned Subject",
      };
      vi.mocked(http.post).mockResolvedValue(mockSuccessResponse);

      const result = await service.cloneMailTemplate(requestBody);

      expect(http.post).toHaveBeenCalledWith(
        EMAIL_TEMPLATE_ENDPOINTS.CLONE_TEMPLATE,
        requestBody,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(result).toEqual(mockSuccessResponse);
    });

    it("should handle API errors", async () => {
      const error = new Error("Failed to clone template");
      vi.mocked(http.post).mockRejectedValue(error);

      const requestBody = {
        itemId: "template-1",
        name: "Cloned Template",
      };

      await expect(service.cloneMailTemplate(requestBody)).rejects.toThrow(
        "Failed to clone template",
      );
    });
  });

  describe("deleteMailTemplate", () => {
    it("should call correct endpoint with itemId", async () => {
      const payload = {
        itemId: "template-1",
      };
      vi.mocked(http.delete).mockResolvedValue(mockSuccessResponse);

      const result = await service.deleteMailTemplate(payload);

      expect(http.delete).toHaveBeenCalledWith(
        `${EMAIL_TEMPLATE_ENDPOINTS.DELETE_TEMPLATE}?itemId=template-1`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
      expect(result).toEqual(mockSuccessResponse);
    });

    it("should handle API errors", async () => {
      const error = new Error("Failed to delete template");
      vi.mocked(http.delete).mockRejectedValue(error);

      const payload = {
        itemId: "template-1",
      };

      await expect(service.deleteMailTemplate(payload)).rejects.toThrow(
        "Failed to delete template",
      );
    });
  });

  describe("deleteMailConfig", () => {
    it("should call correct endpoint with configurationId", async () => {
      const payload = {
        configurationId: "config-1",
      };
      vi.mocked(http.delete).mockResolvedValue({ isSuccess: true, errors: null });

      await service.deleteMailConfig(payload);

      expect(http.delete).toHaveBeenCalledWith(
        `${MAIL_CONFIG_ENDPOINTS.DELETE_CONFIG}?configurationId=config-1`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
    });

    it("should handle API errors", async () => {
      const error = new Error("Failed to delete config");
      vi.mocked(http.delete).mockRejectedValue(error);

      const payload = {
        configurationId: "config-1",
      };

      await expect(service.deleteMailConfig(payload)).rejects.toThrow("Failed to delete config");
    });
  });
  describe("organizations (blocks-os#732)", () => {
    it("asks Mail/Gets for one organization when given one (H4)", async () => {
      vi.mocked(http.get).mockResolvedValue([]);

      await service.getEmailSecretConfigs(0, 10, "acme corp");

      expect(http.get).toHaveBeenCalledWith(
        `${MAIL_CONFIG_ENDPOINTS.GET_CONFIGS}?pageNumber=1&pageSize=10&organizationId=acme%20corp`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
    });

    it("keeps the unfiltered Mail/Gets call without one (H5)", async () => {
      vi.mocked(http.get).mockResolvedValue([]);

      await service.getEmailSecretConfigs(0, 10, undefined);

      expect(http.get).toHaveBeenCalledWith(
        `${MAIL_CONFIG_ENDPOINTS.GET_CONFIGS}?pageNumber=1&pageSize=10`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
    });

    it("returns a configuration's template count (H6)", async () => {
      vi.mocked(http.get).mockResolvedValue({ isSuccess: true, templateCount: 6 });

      await expect(service.getConfigurationUsage("acme smtp")).resolves.toBe(6);

      expect(http.get).toHaveBeenCalledWith(
        `${MAIL_CONFIG_ENDPOINTS.GET_CONFIG_USAGE}?configurationId=acme%20smtp`,
        ABSOLUTE_OPTIONS,
        ABSOLUTE_FLAGS,
      );
    });

    it("fails the usage read when the server reports a failure (C8)", async () => {
      vi.mocked(http.get).mockResolvedValue({
        isSuccess: false,
        errors: { ConfigurationId: "Configuration not found" },
      });

      await expect(service.getConfigurationUsage("missing")).rejects.toThrow();
    });

    it("sends the organization fields on save", async () => {
      vi.mocked(http.post).mockResolvedValue({ isSuccess: true, itemId: "cfg-9" });

      await service.saveMailConfig({
        ...mockSaveConfigPayloadForOrg,
        organizationId: "acme",
        isOrganizationDefault: true,
      });

      expect(http.post).toHaveBeenCalledWith(
        MAIL_CONFIG_ENDPOINTS.SAVE_CONFIG,
        expect.objectContaining({ organizationId: "acme", isOrganizationDefault: true }),
        undefined,
        ABSOLUTE_FLAGS,
      );
    });
  });
});
