import { act, render } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { useAppSettingsStore } from "@seliseblocks/genesis-os";
import { applyDocumentDirection, DocumentDirection } from "./document-direction";

const root = () => document.documentElement;
const setLanguage = (language: string) =>
  act(() => useAppSettingsStore.getState().setSettings({ language }));

describe("applyDocumentDirection", () => {
  beforeEach(() => root().removeAttribute("dir"));
  afterEach(() => {
    vi.restoreAllMocks();
    root().removeAttribute("dir");
  });

  it.each([
    ["ar", "rtl"],
    ["he", "rtl"],
    ["fa", "rtl"],
    ["ur", "rtl"],
    ["en", "ltr"],
    ["de-DE", "ltr"],
    ["x--", "ltr"],
    ["", "ltr"],
    [null, "ltr"],
    [undefined, "ltr"],
  ] as const)("%j sets dir=%s (H12, C8)", (code, dir) => {
    applyDocumentDirection(code);
    expect(root().getAttribute("dir")).toBe(dir);
  });

  it("does not write dir again when it is unchanged (C9)", () => {
    applyDocumentDirection("ar");
    const setAttribute = vi.spyOn(root(), "setAttribute");
    applyDocumentDirection("ar-SA");
    applyDocumentDirection("fa");
    expect(setAttribute).not.toHaveBeenCalled();
    applyDocumentDirection("en");
    expect(setAttribute).toHaveBeenCalledTimes(1);
    expect(root().getAttribute("dir")).toBe("ltr");
  });

  it("does nothing and does not throw without a document (C8)", () => {
    vi.stubGlobal("document", undefined);
    try {
      expect(() => applyDocumentDirection("ar")).not.toThrow();
    } finally {
      vi.unstubAllGlobals();
    }
  });
});

describe("DocumentDirection", () => {
  afterEach(() => {
    setLanguage("en");
    root().removeAttribute("dir");
  });

  it("follows the UI language: ar → rtl, en → ltr, malformed → ltr (H12, C8)", () => {
    setLanguage("ar");
    render(<DocumentDirection />);
    expect(root().getAttribute("dir")).toBe("rtl");

    setLanguage("en");
    expect(root().getAttribute("dir")).toBe("ltr");

    setLanguage("ar");
    expect(root().getAttribute("dir")).toBe("rtl");

    setLanguage("x--");
    expect(root().getAttribute("dir")).toBe("ltr");
  });

  it("does not write dir on re-renders while the language is unchanged (C9)", () => {
    setLanguage("ar");
    const { rerender } = render(<DocumentDirection />);
    const setAttribute = vi.spyOn(root(), "setAttribute");
    rerender(<DocumentDirection />);
    rerender(<DocumentDirection />);
    expect(setAttribute).not.toHaveBeenCalled();
    setAttribute.mockRestore();
  });
});
