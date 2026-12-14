import { describe, expect, it } from "vitest";
import {
  importNotification,
  reviewNotification,
} from "@/modules/localization/test-utils/helpers/import-result";
import { parseImportReviewNotification } from "./import-review-notification";

describe("parseImportReviewNotification (#305 §6.4)", () => {
  it("reads the worker's analysis notification", () => {
    expect(parseImportReviewNotification(reviewNotification("r1", true))).toEqual({
      reviewId: "r1",
      isSuccess: true,
      fileId: "file-1",
      errorCode: null,
    });
    expect(
      parseImportReviewNotification(reviewNotification("r1", false, "MISSING_COLUMNS")),
    ).toEqual({ reviewId: "r1", isSuccess: false, fileId: "file-1", errorCode: "MISSING_COLUMNS" });
  });

  it("reads the envelope as a JSON string, wrapped in a message, in either casing", () => {
    const wrapped = JSON.stringify({
      Message: {
        ResponseKey: "r2",
        DenormalizedPayload: { message: { kind: "review", isSuccess: "true" } },
      },
    });
    expect(parseImportReviewNotification(wrapped)).toEqual({
      reviewId: "r2",
      isSuccess: true,
      fileId: null,
      errorCode: null,
    });
    expect(
      parseImportReviewNotification({
        Payload: { ResponseKey: "r3" },
        denormalizedPayload: '{"Kind":"review","IsSuccess":false}',
      }),
    ).toMatchObject({ reviewId: "r3", isSuccess: false });
  });

  it("is null for imports, exports and anything unreadable (C14)", () => {
    expect(parseImportReviewNotification(importNotification("corr-1", true))).toBeNull();
    expect(
      parseImportReviewNotification({
        denormalizedPayload: JSON.stringify({ Message: { FileId: "export-1", IsSuccess: true } }),
      }),
    ).toBeNull();
    expect(
      parseImportReviewNotification({ denormalizedPayload: '{"Message":{"Kind":"review"}}' }),
    ).toBeNull();
    expect(parseImportReviewNotification("not json")).toBeNull();
    expect(parseImportReviewNotification("[1]")).toBeNull();
    expect(parseImportReviewNotification(42)).toBeNull();
    expect(parseImportReviewNotification(null)).toBeNull();
  });
});
