import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import {
  mockSuccessResponse,
} from "@/modules/data/storage/test-utils/__mocks__";
import { http } from "@/modules/data/lib/http";
import { StorageService } from "@/modules/data/storage/services/storage.service";
import { StorageConfiguration } from "@/modules/data/storage/services/storage-configuration.service";
import { StorageFile } from "@/modules/data/storage/services/storage-file.service";
import { STORAGE_FILE_ENDPOINTS } from "@/modules/data/storage/constants/endpoint.constant";

vi.mock("@/modules/data/lib/http", () => mockHttpClientFactory());

describe("StorageService", () => {
  let service: StorageService;

  beforeEach(() => {
    service = new StorageService(new StorageConfiguration(), new StorageFile());
    vi.clearAllMocks();
  });

  afterEach(() => {
    vi.clearAllMocks();
  });

  // ─── uploadFile ────────────────────────────────────────────────────────────

  describe("uploadFile", () => {
    it("should call http.put with absolute URL, file body, provider-required headers, and options", async () => {
      vi.mocked(http.put).mockResolvedValue({});

      const file = new File(["content"], "upload.pdf", { type: "application/pdf" });
      const payload = {
        url: "https://s3.amazonaws.com/bucket/upload.pdf?X-Amz-Signature=abc",
        file,
        headers: { "x-ms-blob-type": "BlockBlob" },
      };

      await service.uploadFile(payload);

      expect(http.put).toHaveBeenCalledWith(
        payload.url,
        payload.file,
        {
          "Content-Type": "application/pdf",
          "x-ms-blob-type": "BlockBlob",
        },
        { skipBlocksKey: true, absoluteUrl: true, withCredentials: false },
      );
    });

    it("should send only Content-Type when the server returns no required headers", async () => {
      vi.mocked(http.put).mockResolvedValue({});

      const file = new File(["content"], "upload.pdf", { type: "application/pdf" });
      await service.uploadFile({ url: "https://example.com/upload.pdf", file });

      expect(http.put).toHaveBeenCalledWith(
        expect.any(String),
        file,
        { "Content-Type": "application/pdf" },
        expect.any(Object),
      );
    });

    it("should use the file MIME type as Content-Type header", async () => {
      vi.mocked(http.put).mockResolvedValue({});

      const pngFile = new File(["data"], "image.png", { type: "image/png" });
      await service.uploadFile({ url: "https://example.com/image.png", file: pngFile });

      expect(http.put).toHaveBeenCalledWith(
        expect.any(String),
        pngFile,
        expect.objectContaining({ "Content-Type": "image/png" }),
        expect.any(Object),
      );
    });

    it("should handle upload errors", async () => {
      vi.mocked(http.put).mockRejectedValue(new Error("Upload failed"));

      const file = new File(["content"], "upload.pdf", { type: "application/pdf" });
      await expect(
        service.uploadFile({ url: "https://example.com/upload.pdf", file }),
      ).rejects.toThrow("Upload failed");
    });
  });

  // ─── uploadFileToLocalStorage ──────────────────────────────────────────────

  describe("uploadFileToLocalStorage", () => {
    it("should call correct endpoint with FormData built from payload", async () => {
      vi.mocked(http.post).mockResolvedValue(mockSuccessResponse);

      const file = new File(["content"], "local-upload.pdf", { type: "application/pdf" });
      const payload = {
        ItemId: "item-1",
        File: file,
        MetaData: "{}",
        Name: "local-upload.pdf",
        ParentDirectoryId: "dir-1",
        Tags: ["tag1"],
        AccessModifier: "public",
        ConfigurationName: "Amazon S3 Config",
        ProjectKey: "project-key",
      };

      await service.uploadFileToLocalStorage(payload);

      expect(http.post).toHaveBeenCalledWith(
        STORAGE_FILE_ENDPOINTS.UPLOAD_TO_LOCAL_STORAGE,
        expect.any(FormData),
      );
    });

    it("sends tags as a JSON array, keeps an empty parent and leaves out omitted fields", async () => {
      vi.mocked(http.post).mockResolvedValue(mockSuccessResponse);

      await service.uploadFileToLocalStorage({
        File: new File(["x"], "a.txt"),
        MetaData: "{}",
        Name: "a.txt",
        ParentDirectoryId: "",
        Tags: [],
        AccessModifier: "Private",
        ConfigurationName: "sftp",
        ProjectKey: "project-key",
        ObjectAccessLevel: undefined,
      });

      const form = vi.mocked(http.post).mock.calls.at(-1)![1] as FormData;
      expect(form.get("Tags")).toBe("[]");
      expect(form.get("ParentDirectoryId")).toBe("");
      expect(form.has("ItemId")).toBe(false);
      expect(form.has("ObjectAccessLevel")).toBe(false);
    });

    it("should handle API errors", async () => {
      vi.mocked(http.post).mockRejectedValue(new Error("Local storage upload failed"));

      const file = new File(["content"], "file.pdf", { type: "application/pdf" });
      await expect(
        service.uploadFileToLocalStorage({
          ItemId: "item-1",
          File: file,
          MetaData: "{}",
          Name: "file.pdf",
          ParentDirectoryId: "dir-1",
          Tags: [],
          AccessModifier: "public",
          ConfigurationName: "config",
          ProjectKey: "project-key",
        }),
      ).rejects.toThrow("Local storage upload failed");
    });
  });

  // ─── uploadPublicCertificateFile ───────────────────────────────────────────

  describe("uploadPublicCertificateFile", () => {
    it("should call correct endpoint with FormData and TenantId query param", async () => {
      vi.mocked(http.post).mockResolvedValue({ downloadUrl: "https://cert.example.com/cert.pfx" });

      const file = new File(["cert-data"], "client.pfx", { type: "application/x-pkcs12" });
      const payload = { TenantId: "tenant-1", file };

      const result = await service.uploadPublicCertificateFile(payload);

      expect(http.post).toHaveBeenCalledWith(
        `${STORAGE_FILE_ENDPOINTS.UPLOAD_PUBLIC_CERTIFICATE}?TenantId=tenant-1&IsThirdParty=true`,
        expect.any(FormData),
        { Accept: "*/*" },
      );
      expect(result).toEqual({ downloadUrl: "https://cert.example.com/cert.pfx" });
    });

    it("should handle API errors", async () => {
      vi.mocked(http.post).mockRejectedValue(new Error("Certificate upload failed"));

      const file = new File(["cert"], "cert.pfx", { type: "application/x-pkcs12" });
      await expect(
        service.uploadPublicCertificateFile({ TenantId: "tenant-1", file }),
      ).rejects.toThrow("Certificate upload failed");
    });
  });

  // ─── facade delegates ──────────────────────────────────────────────────────

  describe("facade composition", () => {
    it("should expose configuration sub-service", () => {
      expect(service.configuration).toBeInstanceOf(StorageConfiguration);
    });

    it("should expose file sub-service", () => {
      expect(service.file).toBeInstanceOf(StorageFile);
    });
  });
});
