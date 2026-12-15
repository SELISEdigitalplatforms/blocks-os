import { beforeEach, describe, expect, it, vi } from "vitest";
import { act, renderHook, waitFor } from "@testing-library/react";
import { makeHookWrapper } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
// The Function BE and gateway call services: the same mock answers them.
vi.mock("@/modules/logic/function-app/services/function-be.service", () => ({
  get functionBeService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/services/function-call.service", () => ({
  get functionCallService() {
    return service.current;
  },
}));

import { useFileDraft } from "@/modules/logic/function-app/hooks/use-file-draft";

const PATH = "functions/create-order.ts";
const stale = { status: 409, errors: { code: "FN_CONFLICT", message: "The working copy changed since you loaded it" } };

describe("useFileDraft", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getWorkspace.mockResolvedValue(
      workspaceFixture({ version: 5, files: [{ path: PATH, hash: "h1", size: 3, status: "unchanged" }] }),
    );
    service.current.getFile.mockResolvedValue({ path: PATH, hash: "h1", content: "old" });
  });

  it("saves the draft with the working copy version", async () => {
    service.current.saveFile.mockResolvedValue({ version: 6, hash: "h2", findings: [] });
    const { result } = renderHook(() => useFileDraft(PATH), { wrapper: makeHookWrapper() });
    await waitFor(() => expect(result.current.savedText).toBe("old"));

    act(() => result.current.setDraft("mine"));
    let saved = false;
    await act(async () => {
      saved = await result.current.saveDraft();
    });

    expect(saved).toBe(true);
    expect(service.current.saveFile).toHaveBeenCalledWith(PATH, "mine", 5);
  });

  it("after a save the file is not loading again (the editor stays open): the saved text is cached under its new hash", async () => {
    service.current.saveFile.mockResolvedValue({ version: 6, hash: "h2", findings: [] });
    const renders: { isLoading: boolean; draft: string }[] = [];
    const { result } = renderHook(
      () => {
        const draft = useFileDraft(PATH);
        renders.push({ isLoading: draft.isLoading, draft: draft.draft });
        return draft;
      },
      { wrapper: makeHookWrapper() },
    );
    await waitFor(() => expect(result.current.savedText).toBe("old"));
    act(() => result.current.setDraft("mine"));

    service.current.getWorkspace.mockResolvedValue(
      workspaceFixture({ version: 6, files: [{ path: PATH, hash: "h2", size: 4, status: "modified" }] }),
    );
    service.current.getFile.mockClear();
    renders.length = 0;
    await act(async () => {
      await result.current.saveDraft();
    });
    await waitFor(() => expect(result.current.status).toBe("modified"));

    expect(renders.every((render) => !render.isLoading && render.draft === "mine")).toBe(true);
    expect(result.current.isDirty).toBe(false);
    // The editor already has the text: no file request after the save.
    expect(service.current.getFile).not.toHaveBeenCalled();
  });

  it("keys typed while a save is on its way stay in the draft", async () => {
    let answer: (value: { version: number; hash: string; findings: [] }) => void = () => undefined;
    service.current.saveFile.mockReturnValue(new Promise((resolve) => (answer = resolve)));
    const { result } = renderHook(() => useFileDraft(PATH), { wrapper: makeHookWrapper() });
    await waitFor(() => expect(result.current.savedText).toBe("old"));
    act(() => result.current.setDraft("mine"));

    let saving: Promise<boolean> = Promise.resolve(false);
    act(() => {
      saving = result.current.saveDraft();
    });
    act(() => result.current.setDraft("mine and more"));
    service.current.getWorkspace.mockResolvedValue(
      workspaceFixture({ version: 6, files: [{ path: PATH, hash: "h2", size: 4, status: "modified" }] }),
    );
    await act(async () => {
      answer({ version: 6, hash: "h2", findings: [] });
      await saving;
    });

    await waitFor(() => expect(result.current.savedText).toBe("mine"));
    expect(result.current.draft).toBe("mine and more");
    expect(result.current.isDirty).toBe(true);
  });

  it("a save with a stale version is stopped and keeps both texts as a conflict", async () => {
    service.current.saveFile.mockRejectedValueOnce(stale).mockResolvedValueOnce({ version: 8, hash: "h3", findings: [] });
    const { result } = renderHook(() => useFileDraft(PATH), { wrapper: makeHookWrapper() });
    await waitFor(() => expect(result.current.savedText).toBe("old"));
    act(() => result.current.setDraft("mine"));

    service.current.getWorkspace.mockResolvedValue(
      workspaceFixture({ version: 7, files: [{ path: PATH, hash: "h9", size: 6, status: "modified" }] }),
    );
    service.current.getFile.mockResolvedValue({ path: PATH, hash: "h9", content: "theirs" });
    let saved = true;
    await act(async () => {
      saved = await result.current.saveDraft();
    });

    expect(saved).toBe(false);
    expect(result.current.conflict).toEqual({ theirs: "theirs", version: 7 });
    expect(result.current.draft).toBe("mine");

    // Keeping mine saves with the newer version, so nothing is overwritten blindly.
    await act(async () => {
      await result.current.keepMine();
    });
    expect(service.current.saveFile).toHaveBeenLastCalledWith(PATH, "mine", 7);
    expect(result.current.conflict).toBeNull();
  });

  it("any other save error is thrown to the screen, not turned into a conflict", async () => {
    service.current.saveFile.mockRejectedValue({ status: 400, errors: { code: "FN_BAD_REQUEST", message: "A settings file is one JSON object." } });
    const { result } = renderHook(() => useFileDraft(PATH), { wrapper: makeHookWrapper() });
    await waitFor(() => expect(result.current.savedText).toBe("old"));
    act(() => result.current.setDraft("{"));

    await expect(act(() => result.current.saveDraft())).rejects.toMatchObject({ status: 400 });
    expect(result.current.conflict).toBeNull();
  });
});
