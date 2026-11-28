import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { ImportDiffEditor } from "@/components/import-review/import-diff-editor";

// A failed lazy chunk: loading Monaco's React wrapper rejects.
vi.mock("@/lib/monaco-bundled", () => ({}));
vi.mock("@monaco-editor/react", () => {
  throw new Error("Failed to fetch dynamically imported module");
});

describe("ImportDiffEditor when Monaco cannot be loaded", () => {
  it("shows the load-failure message in place of the diff and keeps the page usable (C13)", async () => {
    const error = vi.spyOn(console, "error").mockImplementation(() => undefined);
    const onClick = vi.fn();
    render(
      <>
        <ImportDiffEditor
          original="a"
          modified="b"
          language="plaintext"
          height={280}
          originalAriaLabel="Current value of X"
          modifiedAriaLabel="Incoming value of X"
        />
        <button type="button" onClick={onClick}>
          Next
        </button>
      </>,
    );

    expect(await screen.findByRole("alert")).toHaveTextContent(
      "The diff could not be loaded. Reload the page and try again.",
    );
    await userEvent.setup().click(screen.getByRole("button", { name: "Next" }));
    expect(onClick).toHaveBeenCalledOnce();
    expect(error).toHaveBeenCalled();
    error.mockRestore();
  });
});
