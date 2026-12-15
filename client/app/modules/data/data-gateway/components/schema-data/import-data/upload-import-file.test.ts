import { beforeEach, describe, expect, it, vi } from "vitest";
import { ModuleName } from "@/constants/modules.constants";
import {
  uploadImportFile,
  type UploadSteps,
} from "@/modules/data/data-gateway/components/schema-data/import-data/upload-import-file";

const presign = vi.fn();
const put = vi.fn();
const complete = vi.fn();
const steps = (extra: Partial<UploadSteps> = {}): UploadSteps => ({
  projectKey: "p1",
  presign,
  put,
  complete,
  ...extra,
});
const file = () => new File(["[{}]"], "Product_sample.json", { type: "application/json" });

const presigned = (extra: Record<string, unknown> = {}) => ({
  isSuccess: true,
  errors: null,
  fileId: "f-1",
  uploadUrl: "https://storage.example/upload",
  requiredHeaders: { "x-ms-blob-type": "BlockBlob" },
  ...extra,
});

describe("uploadImportFile (§6.3)", () => {
  beforeEach(() => {
    presign.mockReset().mockResolvedValue(presigned());
    put.mockReset().mockResolvedValue(undefined);
    complete.mockReset();
  });

  it("presigns a Private Data Gateway file with the declared size, then PUTs it with the required headers (H6)", async () => {
    const chosen = file();
    expect(await uploadImportFile(chosen, steps())).toEqual({ ok: true, fileId: "f-1" });
    expect(presign).toHaveBeenCalledWith({
      itemId: "",
      name: "Product_sample.json",
      projectKey: "p1",
      configurationName: "Default",
      accessModifier: "Private",
      objectAccessLevel: undefined,
      metaData: "",
      parentDirectoryId: "",
      tags: "",
      moduleName: ModuleName.DataGateway,
      sizeInBytes: chosen.size,
      contentType: "application/json",
      checksum: expect.stringMatching(/^[0-9a-f]{64}$/),
      checksumAlgorithm: "SHA256",
    });
    expect(ModuleName.DataGateway).toBe(11);
    expect(put).toHaveBeenCalledWith({
      url: "https://storage.example/upload",
      file: chosen,
      headers: { "x-ms-blob-type": "BlockBlob" },
    });
    expect(complete).not.toHaveBeenCalled();
  });

  it("sends application/json for a file without a type, and no checksum when hashing is unavailable", async () => {
    const digest = vi.spyOn(crypto.subtle, "digest").mockRejectedValueOnce(new Error("no crypto"));
    await uploadImportFile(new File(["[]"], "a.json"), steps());
    const sent = put.mock.calls[0][0].file as File;
    expect(sent.type).toBe("application/json");
    expect(sent.name).toBe("a.json");
    expect(presign).toHaveBeenCalledWith(
      expect.objectContaining({
        contentType: "application/json",
        checksum: undefined,
        checksumAlgorithm: undefined,
      }),
    );
    digest.mockRestore();
  });

  it("completes the upload when Storage requires it and continues only when Verified (H6, C5)", async () => {
    presign.mockResolvedValue(presigned({ uploadCompletionRequired: true, fileVersionId: "v-1" }));
    complete.mockResolvedValue({ isSuccess: true, verificationStatus: "Verified" });
    expect(await uploadImportFile(file(), steps())).toEqual({ ok: true, fileId: "f-1" });
    expect(complete).toHaveBeenCalledWith({ fileId: "f-1", fileVersionId: "v-1" });

    complete.mockResolvedValue({
      isSuccess: true,
      verificationStatus: "Quarantined",
      rejectionReason: null,
    });
    expect(await uploadImportFile(file(), steps())).toEqual({ ok: false, reason: "refused" });

    complete.mockResolvedValue({
      verificationStatus: "Rejected",
      rejectionReason: "actual_size_exceeds_maximum_allowed",
    });
    expect(await uploadImportFile(file(), steps())).toEqual({ ok: false, reason: "storage-limit" });

    complete.mockRejectedValue(new Error("boom"));
    expect(await uploadImportFile(file(), steps())).toEqual({ ok: false, reason: "refused" });
  });

  it("skips completion when it is required but no version id came back", async () => {
    presign.mockResolvedValue(presigned({ uploadCompletionRequired: true }));
    expect(await uploadImportFile(file(), steps())).toEqual({ ok: true, fileId: "f-1" });
    expect(complete).not.toHaveBeenCalled();
  });

  it.each([
    [
      "a declared-size refusal in the answer",
      () =>
        presign.mockResolvedValue({
          isSuccess: false,
          errors: { SizeInBytes: "declared_size_exceeds_maximum_allowed" },
        }),
      "storage-limit",
    ],
    [
      "a thrown declared-size refusal",
      () =>
        presign.mockRejectedValue({
          status: 400,
          errors: { SizeInBytes: "declared_size_exceeds_maximum_allowed" },
        }),
      "storage-limit",
    ],
    [
      "an access refusal in the answer",
      () => presign.mockResolvedValue({ isSuccess: false, errors: { access: "forbidden" } }),
      "forbidden",
    ],
    ["an HTTP 403", () => presign.mockRejectedValue({ status: 403, errors: [] }), "forbidden"],
    [
      "any other refusal",
      () => presign.mockResolvedValue({ isSuccess: false, errors: { Name: "bad" } }),
      "refused",
    ],
    [
      "an answer without a file id",
      () => presign.mockResolvedValue(presigned({ fileId: "" })),
      "refused",
    ],
    ["a network failure", () => presign.mockRejectedValue(new Error("offline")), "refused"],
  ])("stops without uploading on %s (C4)", async (_, arrange, reason) => {
    arrange();
    expect(await uploadImportFile(file(), steps())).toEqual({ ok: false, reason });
    expect(put).not.toHaveBeenCalled();
  });

  it("stops when the PUT fails", async () => {
    put.mockRejectedValue(new Error("network"));
    expect(await uploadImportFile(file(), steps())).toEqual({ ok: false, reason: "upload-failed" });
  });

  it("sends no further request once the user cancelled (Q2)", async () => {
    let live = true;
    presign.mockImplementation(async () => {
      live = false;
      return presigned({ uploadCompletionRequired: true, fileVersionId: "v-1" });
    });
    expect(await uploadImportFile(file(), steps({ shouldContinue: () => live }))).toBeNull();
    expect(put).not.toHaveBeenCalled();

    expect(await uploadImportFile(file(), steps({ shouldContinue: () => false }))).toBeNull();

    live = true;
    presign.mockResolvedValue(presigned({ uploadCompletionRequired: true, fileVersionId: "v-1" }));
    put.mockImplementation(async () => {
      live = false;
    });
    expect(await uploadImportFile(file(), steps({ shouldContinue: () => live }))).toBeNull();
    expect(complete).not.toHaveBeenCalled();
  });
});
