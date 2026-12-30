import { render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router";
import { describe, expect, it } from "vitest";
import { LMTQueryAgentChatItem } from "./lmt-query-agent-chat-item";

const TIME = "2026-12-15T05:41:00.000Z";

const renderItem = (props: Partial<Parameters<typeof LMTQueryAgentChatItem>[0]> = {}) =>
  render(
    <MemoryRouter initialEntries={["/app/p-1/lmt/tracing"]}>
      <Routes>
        <Route
          path="/app/:itemId/lmt/tracing"
          element={<LMTQueryAgentChatItem type="bot" message="Answer" time={TIME} {...props} />}
        />
      </Routes>
    </MemoryRouter>,
  );

const caretOf = (container: HTMLElement) => container.querySelector("span.animate-pulse");

describe("LMTQueryAgentChatItem", () => {
  it("renders a human message as plain text", () => {
    renderItem({ type: "human", message: "**not bold**" });
    expect(screen.getByText("**not bold**")).toBeTruthy();
  });

  it("shows the caret only while the bot message is streaming (H3)", () => {
    const { container, unmount } = renderItem({ streaming: true });
    const caret = caretOf(container);
    expect(caret).not.toBeNull();
    expect(caret?.getAttribute("aria-hidden")).toBe("true");
    unmount();

    const done = renderItem({ streaming: false });
    expect(caretOf(done.container)).toBeNull();
  });

  it("does not treat partial JSON-looking text as JSON while streaming", () => {
    const { container } = renderItem({ streaming: true, message: '{"a":1}' });
    expect(container.querySelector("pre")).toBeNull();
  });

  it("keeps the JSON branch for a finished object answer, with the Stopped note", () => {
    const { container } = renderItem({ message: '{"a":1}', stopped: true });
    expect(container.querySelector("pre")?.textContent).toBe('{\n  "a": 1\n}');
    expect(screen.getByText("Stopped")).toBeTruthy();
  });

  it("shows the Stopped note under a stopped answer (H10)", () => {
    renderItem({ message: "Partial", stopped: true });
    expect(screen.getByText("Partial")).toBeTruthy();
    expect(screen.getByText("Stopped")).toBeTruthy();
  });

  it("links to the project's AI credits page (H11, D3)", () => {
    renderItem({ message: "No credits", creditsLink: true });
    const link = screen.getByRole("link", { name: "Open AI credits" });
    expect(link.getAttribute("href")).toBe("/app/p-1/ai-credits");
  });

  it("renders no script and no javascript: link from Markdown (C16)", () => {
    const { container } = renderItem({
      message:
        "Hi <script>window.__x = 1</script> [click](javascript:alert(1)) [ok](https://example.com)",
    });
    expect(container.querySelector("script")).toBeNull();
    const hrefs = Array.from(container.querySelectorAll("a")).map((a) => a.getAttribute("href"));
    expect(hrefs.some((href) => /^\s*(javascript|data|vbscript):/i.test(href ?? ""))).toBe(false);
    const ok = screen.getByRole("link", { name: "ok" });
    expect(ok.getAttribute("target")).toBe("_blank");
    expect(ok.getAttribute("rel")).toBe("noreferrer");
  });
});
