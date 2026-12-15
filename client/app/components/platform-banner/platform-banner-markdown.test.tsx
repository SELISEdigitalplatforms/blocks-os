import { render } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import {
  PlatformBannerMarkdown,
  isSafeBannerLink,
} from "@/components/platform-banner/platform-banner-markdown";

const renderMarkdown = (content: string) =>
  render(<PlatformBannerMarkdown content={content} />).container;

describe("PlatformBannerMarkdown", () => {
  it("keeps headings below the window title", () => {
    const view = renderMarkdown("# Big\n\n## Middle\n\n#### Small");

    expect(view.querySelectorAll("h1, h2")).toHaveLength(0);
    expect(view.querySelectorAll("h3")).toHaveLength(2);
    expect(view.querySelector("h4")?.textContent).toBe("Small");
  });

  it("renders bold, italic and both kinds of list", () => {
    const view = renderMarkdown("**bold** _italic_\n\n- one\n- two\n\n1. first\n2. second");

    expect(view.querySelector("strong")?.textContent).toBe("bold");
    expect(view.querySelector("em")?.textContent).toBe("italic");
    expect(view.querySelectorAll("ul > li")).toHaveLength(2);
    expect(view.querySelectorAll("ol > li")).toHaveLength(2);
  });

  it("opens web and e-mail links in a new tab without access to this page", () => {
    const view = renderMarkdown(
      "[status](https://status.example.com) [mail](mailto:ops@example.com)",
    );
    const links = view.querySelectorAll("a");

    expect(links).toHaveLength(2);
    links.forEach((link) => {
      expect(link.getAttribute("target")).toBe("_blank");
      expect(link.getAttribute("rel")).toBe("noopener noreferrer");
    });
    expect(links[0].getAttribute("href")).toBe("https://status.example.com");
  });

  it.each([
    ["javascript", "[click](javascript:alert(1))"],
    ["data", "[click](data:text/html;base64,PHNjcmlwdD4=)"],
    ["relative", "[click](/app/settings)"],
    ["protocol-relative", "[click](//evil.example.com)"],
  ])("shows a %s link as plain text", (_kind, content) => {
    const view = renderMarkdown(content);

    expect(view.querySelector("a")).toBeNull();
    expect(view.textContent).toContain("click");
  });

  it("shows raw HTML as text and never creates its elements", () => {
    const view = renderMarkdown(
      'Hello <b>there</b>\n\n<script>alert(1)</script>\n\n<img src="x" onerror="alert(1)">',
    );

    expect(view.querySelector("script, b, img, iframe")).toBeNull();
    expect(view.textContent).toContain("<b>");
    expect(view.textContent).toContain("<script>alert(1)</script>");
    expect(view.textContent).toContain('<img src="x" onerror="alert(1)">');
  });

  it("loads no picture: an image is its alt text", () => {
    const view = renderMarkdown("![Status chart](https://example.com/chart.png)");

    expect(view.querySelector("img")).toBeNull();
    expect(view.textContent).toBe("Status chart");
  });

  it("turns note and warning boxes into labelled boxes without their marker", () => {
    const view = renderMarkdown("> [!NOTE]\n> Plan ahead.\n\n> [!WARNING]\n> Save your work.");

    expect(view.querySelector("blockquote")).toBeNull();
    expect(view.textContent).toContain("Note");
    expect(view.textContent).toContain("Plan ahead.");
    expect(view.textContent).toContain("Warning");
    expect(view.textContent).toContain("Save your work.");
    expect(view.textContent).not.toContain("[!");
  });

  it("keeps an ordinary quote a quote", () => {
    const view = renderMarkdown("> Just a quote");

    expect(view.querySelector("blockquote")?.textContent).toContain("Just a quote");
  });
});

describe("isSafeBannerLink", () => {
  it.each([
    ["https://a.example", true],
    ["HTTP://a.example", true],
    ["mailto:a@example.com", true],
    ["javascript:alert(1)", false],
    [" javascript:alert(1)", false],
    ["vbscript:x", false],
    ["https:", false],
    ["", false],
    [undefined, false],
  ])("%s → %s", (href, expected) => {
    expect(isSafeBannerLink(href)).toBe(expected);
  });
});
