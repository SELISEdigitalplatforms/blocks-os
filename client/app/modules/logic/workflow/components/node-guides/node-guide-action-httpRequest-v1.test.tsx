import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { NodeGuideActionHttpRequestV1 } from "@/modules/logic/workflow/components/node-guides/node-guide-action-httpRequest-v1";

describe("NodeGuideActionHttpRequestV1 (H13)", () => {
  it("shows one example for each body type, in the select's order", () => {
    const { container } = render(<NodeGuideActionHttpRequestV1 />);

    expect(screen.getByText("Body examples")).toBeTruthy();
    const captions = [
      "JSON: a JSON template.",
      "Text: plain text, sent as text/plain.",
      "XML: sent as application/xml.",
      "HTML: sent as text/html.",
      "Form URL-encoded: one row per field (name and value), sent as name=value pairs.",
      "Multipart form-data: here title is a Text part and doc a File part, whose value is a Storage file ID or a list of IDs.",
      "Binary file: one Storage file ID; the file is the whole body.",
      "Binary base64: base64 text or a data: URI, sent as bytes.",
    ];
    const text = container.textContent ?? "";
    const positions = captions.map((caption) => text.indexOf(caption));
    expect(positions.every((position) => position >= 0)).toBe(true);
    expect([...positions].sort((a, b) => a - b)).toEqual(positions);
    expect(container.querySelectorAll("pre")).toHaveLength(8);
    expect(text).toContain("data:text/plain;base64,aGVsbG8=");
    expect(text).toContain("doc   = {{$json.files[0].fileId}}");
  });

  it("explains the body type choice, the Content-Type header and how files are read", () => {
    render(<NodeGuideActionHttpRequestV1 />);

    expect(screen.getByText(/choose the Body Content Type, and fill in its editor/)).toBeTruthy();
    expect(screen.getByText(/the editor follows the selected body content type/)).toBeTruthy();
    expect(
      screen.getByText(
        /A Content-Type header replaces the body's content type, except for multipart/,
      ),
    ).toBeTruthy();
    expect(screen.getByText(/at most 10 files and 50 MiB/)).toBeTruthy();
  });
});
