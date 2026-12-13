import "@/modules/localization/i18n";
import { act, renderHook } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { extractExportResult } from "@/modules/localization/components/export-tracker/export-tracker";
import { parseLanguageImportNotification } from "@/modules/localization/pages/language-table/hooks/use-language-import-progress";
import {
  dispatchImportNotification,
  importNotification,
  reviewNotification,
} from "@/modules/localization/test-utils/helpers/import-result";

const mocks = vi.hoisted(() => ({ toast: vi.fn() }));
vi.mock("@/hooks/use-toast", () => ({
  toast: (...args: unknown[]) => mocks.toast(...args),
  showErrorToast: vi.fn(),
}));

import { useImportReviewNotice } from "./use-import-review-notice";

const renderNotice = (dialogOpen = false) =>
  renderHook(({ open }) => useImportReviewNotice(open), { initialProps: { open: dialogOpen } });

describe("useImportReviewNotice (#305 §4 Page notice, H4)", () => {
  beforeEach(() => mocks.toast.mockReset());

  it("says a tracked review is ready to review while the dialog is closed, once", () => {
    const { result } = renderNotice();
    act(() => result.current.onReviewStarted("r1", "keys.csv"));
    act(() => dispatchImportNotification(reviewNotification("r1", true)));
    expect(mocks.toast).toHaveBeenCalledTimes(1);
    expect(mocks.toast).toHaveBeenCalledWith({
      title: "Your import file is ready to review",
      description: "Open Import keys to review keys.csv.",
    });
    act(() => dispatchImportNotification(reviewNotification("r1", true)));
    expect(mocks.toast).toHaveBeenCalledTimes(1);
  });

  it("says why a tracked review could not be analysed, in a destructive toast (C4)", () => {
    const { result } = renderNotice();
    act(() => result.current.onReviewStarted("r1", "keys.csv"));
    act(() => dispatchImportNotification(reviewNotification("r1", false, "ANALYSIS_TIMED_OUT")));
    expect(mocks.toast).toHaveBeenCalledWith({
      variant: "destructive",
      title: "Your import file could not be analysed",
      description: "Analysing the file took too long. Try again.",
    });
  });

  it("leaves the outcome to the open dialog", () => {
    const { result, rerender } = renderNotice(false);
    act(() => result.current.onReviewStarted("r1", "keys.csv"));
    rerender({ open: true });
    act(() => dispatchImportNotification(reviewNotification("r1", true)));
    rerender({ open: false });
    act(() => dispatchImportNotification(reviewNotification("r1", true)));
    expect(mocks.toast).not.toHaveBeenCalled();
  });

  it("ignores reviews it does not track, imports and exports (C14)", () => {
    const { result } = renderNotice();
    act(() => result.current.onReviewStarted("r1", "keys.csv"));
    act(() => dispatchImportNotification(reviewNotification("other-tab", true)));
    act(() => dispatchImportNotification(importNotification("r1", true)));
    act(() =>
      dispatchImportNotification({
        denormalizedPayload: JSON.stringify({ Message: { FileId: "export-1", IsSuccess: true } }),
      }),
    );
    expect(mocks.toast).not.toHaveBeenCalled();
  });
});

describe("today's listeners and the analysis notification (C14)", () => {
  it("the page's import progress reads it as the review's id, which never matches an import's", () => {
    expect(parseLanguageImportNotification(reviewNotification("r1", true)).correlationId).toBe(
      "r1",
    );
  });

  it("the export tracker reads no export of its own from it", () => {
    // The review's id and the imported file's id: neither is an export's file id or correlation id.
    expect(extractExportResult(reviewNotification("r1", true))).toMatchObject({
      correlationId: "r1",
      fileId: "file-1",
    });
  });
});
