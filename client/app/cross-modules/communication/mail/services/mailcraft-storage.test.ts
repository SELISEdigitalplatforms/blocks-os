import { afterAll, beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  getFiles: vi.fn(),
  getPreSignedUrlForUpload: vi.fn(),
  getFileByFileId: vi.fn(),
  deleteFileByFileId: vi.fn(),
  uploadFile: vi.fn(),
  completeUpload: vi.fn(),
  uploadPublicFileToSftp: vi.fn(),
}));

vi.mock("@blocks-storage/services/storage.service", () => ({
  storageService: {
    file: {
      getFiles: h.getFiles,
      getPreSignedUrlForUpload: h.getPreSignedUrlForUpload,
      getFileByFileId: h.getFileByFileId,
      deleteFileByFileId: h.deleteFileByFileId,
      completeUpload: h.completeUpload,
    },
    uploadFile: h.uploadFile,
    uploadPublicFileToSftp: h.uploadPublicFileToSftp,
  },
}));

import { createMailcraftStorageProvider } from "./mailcraft-storage";

describe("createMailcraftStorageProvider", () => {
  let storedValues: Map<string, string>;

  beforeEach(() => {
    vi.clearAllMocks();
    storedValues = new Map();
    vi.stubGlobal("localStorage", {
      getItem: (key: string) => storedValues.get(key) ?? null,
      setItem: (key: string, value: string) => storedValues.set(key, value),
      removeItem: (key: string) => storedValues.delete(key),
      clear: () => storedValues.clear(),
    });
    h.getFiles.mockResolvedValue([
      {
        itemId: "image-1",
        name: "welcome.png",
        url: "https://cdn.example/welcome.png",
        sizeInBytes: 10,
      },
      { itemId: "document-1", name: "guide.pdf", url: "https://cdn.example/guide.pdf" },
      {
        itemId: "image-2",
        name: "header.jpg",
        url: "https://cdn.example/header.jpg",
        sizeInBytes: 20,
      },
    ]);
    h.getPreSignedUrlForUpload.mockResolvedValue({
      isSuccess: true,
      fileId: "image-1",
      uploadUrl: "https://upload.example/image-1",
    });
    h.getFileByFileId.mockResolvedValue({
      itemId: "image-1",
      url: "https://cdn.example/image-1.png",
    });
  });

  afterAll(() => {
    vi.unstubAllGlobals();
  });

  describe("with SFTP as the Default storage", () => {
    const image = new File(["x"], "header.png", { type: "image/png" });

    beforeEach(() => {
      h.getPreSignedUrlForUpload.mockResolvedValue({
        isSuccess: false,
        errors: { StorageStrategy: "pre_signed_upload_not_supported" },
      });
    });

    it("uploads the image through the server", async () => {
      h.uploadPublicFileToSftp.mockResolvedValue({ isSuccess: true, fileId: "sftp-1" });
      h.getFileByFileId.mockResolvedValue({ itemId: "sftp-1", url: "https://os/public-file?x" });

      const asset = await createMailcraftStorageProvider("project-1").upload(image, {
        width: 10,
        height: 20,
      } as never);

      expect(h.uploadPublicFileToSftp).toHaveBeenCalledWith(image, "project-1");
      expect(h.uploadFile).not.toHaveBeenCalled();
      expect(h.getFileByFileId).toHaveBeenCalledWith({ itemId: "sftp-1", projectKey: "project-1" });
      expect(asset).toMatchObject({ id: "sftp-1", url: "https://os/public-file?x" });
    });

    it("says so when the server cannot store it", async () => {
      h.uploadPublicFileToSftp.mockResolvedValue({ isSuccess: false, fileId: "", errors: {} });

      await expect(
        createMailcraftStorageProvider("project-1").upload(image, { width: 1, height: 1 } as never),
      ).rejects.toThrow("Could not upload the image to the SFTP storage.");
    });
  });

  it("lists multiple image assets through GetFiles", async () => {
    localStorage.setItem(
      "blocks-os:mailcraft:file-ids:project-1",
      JSON.stringify(["image-1", "document-1", "image-2"]),
    );
    const provider = createMailcraftStorageProvider("project-1");

    const result = await provider.list({ cursor: null, query: null });

    expect(h.getFiles).toHaveBeenCalledWith({
      fileIds: ["image-1", "document-1", "image-2"],
      configurationName: "Default",
    });
    expect(result.items.map((item) => item.id)).toEqual(["image-1", "image-2"]);
    expect(result.items).not.toEqual(
      expect.arrayContaining([expect.objectContaining({ id: "document-1" })]),
    );
  });

  it("lists the remaining images when GetFiles returns per-id error entries", async () => {
    localStorage.setItem(
      "blocks-os:mailcraft:file-ids:project-1",
      JSON.stringify(["image-1", "gone", "image-2"]),
    );
    h.getFiles.mockResolvedValue([
      { itemId: "image-1", name: "welcome.png", url: "https://cdn.example/welcome.png" },
      { itemId: "gone", isSuccess: false, errors: { file: "not_found" } },
      { itemId: "image-2", name: "header.jpg", url: "https://cdn.example/header.jpg" },
    ]);
    const provider = createMailcraftStorageProvider("project-1");

    const result = await provider.list({ cursor: null, query: null });

    expect(result.items.map((item) => item.id)).toEqual(["image-1", "image-2"]);
    expect(result.cursor).toBeNull();
  });

  it("filters the image library by name", async () => {
    localStorage.setItem(
      "blocks-os:mailcraft:file-ids:project-1",
      JSON.stringify(["image-1", "image-2"]),
    );
    const provider = createMailcraftStorageProvider("project-1");

    const result = await provider.list({ cursor: null, query: "welcome" });

    expect(result.items.map((item) => item.id)).toEqual(["image-1"]);
  });

  it("uploads through the same presigned-url flow as Client logo", async () => {
    const provider = createMailcraftStorageProvider("project-1");
    const file = new File(["image"], "welcome.png", { type: "image/png" });

    const asset = await provider.upload(file, { width: 120, height: 80 });

    expect(h.getPreSignedUrlForUpload).toHaveBeenCalledWith({
      itemId: "",
      accessModifier: "Public",
      configurationName: "Default",
      name: "welcome.png",
      projectKey: "project-1",
      tags: "",
      metaData: "",
      parentDirectoryId: "",
      moduleName: 5,
    });
    expect(h.uploadFile).toHaveBeenCalledWith({
      url: "https://upload.example/image-1",
      file,
    });
    expect(h.getFileByFileId).toHaveBeenCalledWith({
      itemId: "image-1",
      projectKey: "project-1",
    });
    expect(asset).toEqual({
      id: "image-1",
      name: "welcome.png",
      url: "https://cdn.example/image-1.png",
      folder: "",
      w: 120,
      ht: 80,
      size: file.size,
    });
    expect(localStorage.getItem("blocks-os:mailcraft:file-ids:project-1")).toBe(
      JSON.stringify(["image-1"]),
    );
  });

  it("sends all remembered upload IDs to GetFiles after a refresh", async () => {
    const firstProvider = createMailcraftStorageProvider("project-1");
    const firstFile = new File(["first"], "first.png", { type: "image/png" });
    await firstProvider.upload(firstFile, { width: 120, height: 80 });

    h.getPreSignedUrlForUpload.mockResolvedValueOnce({
      isSuccess: true,
      fileId: "image-2",
      uploadUrl: "https://upload.example/image-2",
    });
    h.getFileByFileId.mockResolvedValueOnce({
      itemId: "image-2",
      url: "https://cdn.example/image-2.png",
    });
    const secondFile = new File(["second"], "second.png", { type: "image/png" });
    await firstProvider.upload(secondFile, { width: 120, height: 80 });

    const refreshedProvider = createMailcraftStorageProvider("project-1");
    await refreshedProvider.list({ cursor: null, query: null });

    expect(h.getFiles).toHaveBeenLastCalledWith({
      fileIds: ["image-1", "image-2"],
      configurationName: "Default",
    });
  });

  it("uses a supplied directory without trying to create one", async () => {
    const provider = createMailcraftStorageProvider("project-1", {
      parentDirectoryId: "dir-42",
    });
    const file = new File(["image"], "welcome.png", { type: "image/png" });

    await provider.upload(file, { width: 120, height: 80 });

    expect(h.getPreSignedUrlForUpload).toHaveBeenCalledWith(
      expect.objectContaining({ parentDirectoryId: "dir-42" }),
    );
  });

  it("does not upload when the presigned-url request fails", async () => {
    h.getPreSignedUrlForUpload.mockResolvedValue({ isSuccess: false });
    const provider = createMailcraftStorageProvider("project-1");
    const file = new File(["image"], "welcome.png", { type: "image/png" });

    await expect(provider.upload(file, { width: 120, height: 80 })).rejects.toThrow(
      "Could not get an upload URL for the image.",
    );
    expect(h.uploadFile).not.toHaveBeenCalled();
  });

  it("skips completion and succeeds when the upload does not require it", async () => {
    const provider = createMailcraftStorageProvider("project-1");
    const file = new File(["image"], "welcome.png", { type: "image/png" });

    const asset = await provider.upload(file, { width: 120, height: 80 });

    expect(asset.id).toBe("image-1");
    expect(h.completeUpload).not.toHaveBeenCalled();
  });

  it("calls completion and succeeds when the upload is verified", async () => {
    h.getPreSignedUrlForUpload.mockResolvedValue({
      isSuccess: true,
      fileId: "image-1",
      fileVersionId: "v1",
      uploadUrl: "https://upload.example/image-1",
      uploadCompletionRequired: true,
    });
    h.completeUpload.mockResolvedValue({ isSuccess: true, verificationStatus: "Verified" });
    const provider = createMailcraftStorageProvider("project-1");
    const file = new File(["image"], "welcome.png", { type: "image/png" });

    const asset = await provider.upload(file, { width: 120, height: 80 });

    expect(h.completeUpload).toHaveBeenCalledWith({ fileId: "image-1", fileVersionId: "v1" });
    expect(asset.id).toBe("image-1");
  });

  it("throws and does not remember the file id when completion is rejected", async () => {
    h.getPreSignedUrlForUpload.mockResolvedValue({
      isSuccess: true,
      fileId: "image-1",
      fileVersionId: "v1",
      uploadUrl: "https://upload.example/image-1",
      uploadCompletionRequired: true,
    });
    h.completeUpload.mockResolvedValue({
      isSuccess: true,
      verificationStatus: "Rejected",
      rejectionReason: "real_file_type_mismatch",
    });
    const provider = createMailcraftStorageProvider("project-1");
    const file = new File(["image"], "welcome.png", { type: "image/png" });

    await expect(provider.upload(file, { width: 120, height: 80 })).rejects.toThrow(
      "real_file_type_mismatch",
    );
    expect(localStorage.getItem("blocks-os:mailcraft:file-ids:project-1")).toBeNull();
  });

  it("removes an asset using the authenticated project key", async () => {
    localStorage.setItem(
      "blocks-os:mailcraft:file-ids:project-1",
      JSON.stringify(["image-1", "image-2"]),
    );
    const provider = createMailcraftStorageProvider("project-1");

    await provider.remove({
      id: "image-1",
      name: "welcome.png",
      url: "",
      folder: "",
      w: 0,
      ht: 0,
      size: 0,
    });

    expect(h.deleteFileByFileId).toHaveBeenCalledWith({
      fileId: "image-1",
      projectKey: "project-1",
    });
    expect(localStorage.getItem("blocks-os:mailcraft:file-ids:project-1")).toBe(
      JSON.stringify(["image-2"]),
    );
  });
});
