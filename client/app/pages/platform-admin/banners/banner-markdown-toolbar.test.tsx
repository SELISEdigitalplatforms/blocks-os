import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useRef, useState } from "react";
import { describe, expect, it, vi } from "vitest";

vi.mock(
  "@/components/ui-kits/tooltip/tooltip",
  () => import("@/test-utils/__mocks__/tooltip.mock"),
);

import {
  BannerMarkdownToolbar,
  applyMarkdownAction,
  type IMarkdownEdit,
} from "@/pages/platform-admin/banners/banner-markdown-toolbar";

/** `value` with `[` `]` marking the selection (or `|` the cursor), as the tests write it. */
const at = (marked: string): IMarkdownEdit => {
  if (marked.includes("|")) {
    const index = marked.indexOf("|");
    const value = marked.slice(0, index) + marked.slice(index + 1);
    return { value, selectionStart: index, selectionEnd: index };
  }
  const start = marked.indexOf("[");
  const end = marked.indexOf("]") - 1;
  return {
    value: marked.slice(0, start) + marked.slice(start + 1, end + 1) + marked.slice(end + 2),
    selectionStart: start,
    selectionEnd: end,
  };
};

describe("applyMarkdownAction", () => {
  it("wraps the selection in bold and italic, keeping it selected", () => {
    const bold = applyMarkdownAction(at("a [word] b"), "bold");
    expect(bold.value).toBe("a **word** b");
    expect(bold.value.slice(bold.selectionStart, bold.selectionEnd)).toBe("word");

    expect(applyMarkdownAction(at("a [word] b"), "italic").value).toBe("a _word_ b");
  });

  it("puts empty markers at the cursor with the cursor between them", () => {
    const result = applyMarkdownAction(at("ab|"), "bold");
    expect(result.value).toBe("ab****");
    expect(result.selectionStart).toBe(4);
    expect(result.selectionEnd).toBe(4);
  });

  it("makes every selected line a heading or a list item", () => {
    expect(applyMarkdownAction(at("x\n[one\ntwo]"), "heading").value).toBe("x\n### one\n### two");
    expect(applyMarkdownAction(at("[one\ntwo]"), "bulletedList").value).toBe("- one\n- two");
    expect(applyMarkdownAction(at("[one\ntwo\nthree]"), "numberedList").value).toBe(
      "1. one\n2. two\n3. three",
    );
  });

  it("starts a list item on the cursor's line and keeps the cursor after the marker", () => {
    const result = applyMarkdownAction(at("first\nsec|ond"), "bulletedList");
    expect(result.value).toBe("first\n- second");
    expect(result.selectionStart).toBe("first\n- sec".length);
  });

  it("links the selection and leaves the cursor where the address goes", () => {
    const result = applyMarkdownAction(at("see [the plan]"), "link");
    expect(result.value).toBe("see [the plan](https://)");
    expect(result.selectionStart).toBe("see [the plan](https://".length);

    const empty = applyMarkdownAction(at("see |"), "link");
    expect(empty.value).toBe("see [](https://)");
    expect(empty.selectionStart).toBe("see [".length);
  });

  it("adds a note or warning box on its own line", () => {
    const note = applyMarkdownAction(at("Intro|"), "note");
    expect(note.value).toBe("Intro\n> [!NOTE]\n> ");
    expect(note.selectionStart).toBe(note.value.length);

    expect(applyMarkdownAction(at("[Mind the gap]"), "warning").value).toBe(
      "> [!WARNING]\n> Mind the gap",
    );
  });
});

function Harness({ initial }: Readonly<{ initial: string }>) {
  const ref = useRef<HTMLTextAreaElement>(null);
  const [value, setValue] = useState(initial);
  return (
    <>
      <BannerMarkdownToolbar textareaRef={ref} value={value} onChange={setValue} />
      <textarea
        aria-label="content"
        ref={ref}
        value={value}
        onChange={(e) => setValue(e.target.value)}
      />
    </>
  );
}

describe("BannerMarkdownToolbar", () => {
  it("is a labelled toolbar with one named button per tool", () => {
    render(<Harness initial="" />);

    const toolbar = screen.getByRole("toolbar", { name: "Formatting" });
    expect(toolbar).toBeTruthy();
    [
      "Heading",
      "Bold",
      "Italic",
      "Bulleted list",
      "Numbered list",
      "Link",
      "Note box",
      "Warning box",
    ].forEach((name) => expect(screen.getByRole("button", { name })).toBeTruthy());
  });

  it("writes into the textarea at its selection", async () => {
    render(<Harness initial="make this bold" />);
    const textarea = screen.getByLabelText<HTMLTextAreaElement>("content");
    textarea.setSelectionRange(10, 14);

    await userEvent.click(screen.getByRole("button", { name: "Bold" }));

    expect(textarea.value).toBe("make this **bold**");
  });
});
