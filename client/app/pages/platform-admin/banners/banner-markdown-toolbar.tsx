import type { RefObject } from "react";
import { useT } from "@seliseblocks/genesis-os";
import {
  Bold,
  Heading,
  Info,
  Italic,
  Link,
  List,
  ListOrdered,
  TriangleAlert,
  type LucideIcon,
} from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";

const I18N_MODULE = "os.platform-admin";

export type MarkdownAction =
  "heading" | "bold" | "italic" | "bulletedList" | "numberedList" | "link" | "note" | "warning";

export interface IMarkdownEdit {
  value: string;
  selectionStart: number;
  selectionEnd: number;
}

const lineStartOf = (value: string, index: number) => value.lastIndexOf("\n", index - 1) + 1;

const lineEndOf = (value: string, index: number) => {
  const end = value.indexOf("\n", index);
  return end === -1 ? value.length : end;
};

/** Wraps the selection (or an empty spot at the cursor) in `before`/`after`, keeping the inner text selected. */
const wrap = (edit: IMarkdownEdit, before: string, after: string): IMarkdownEdit => {
  const { value, selectionStart: start, selectionEnd: end } = edit;
  return {
    value: value.slice(0, start) + before + value.slice(start, end) + after + value.slice(end),
    selectionStart: start + before.length,
    selectionEnd: end + before.length,
  };
};

/** Puts a prefix in front of every line the selection touches ("1. ", "2. ", ... for a numbered list). */
const prefixLines = (edit: IMarkdownEdit, prefix: (index: number) => string): IMarkdownEdit => {
  const { value, selectionStart: start, selectionEnd: end } = edit;
  const from = lineStartOf(value, start);
  const to = lineEndOf(value, Math.max(start, end > start ? end - 1 : end));
  const lines = value.slice(from, to).split("\n");
  const prefixed = lines.map((line, index) => prefix(index) + line).join("\n");
  const added = prefixed.length - (to - from);
  const cursor = start === end ? start + prefix(0).length : null;
  return {
    value: value.slice(0, from) + prefixed + value.slice(to),
    selectionStart: cursor ?? from,
    selectionEnd: cursor ?? to + added,
  };
};

/** A GitHub note box on its own lines, holding the selected lines; the cursor ends inside the box. */
const box = (edit: IMarkdownEdit, marker: string): IMarkdownEdit => {
  const { value, selectionStart: start, selectionEnd: end } = edit;
  const selected = value.slice(start, end);
  const body = selected
    .split("\n")
    .map((line) => `> ${line}`)
    .join("\n");
  const lead = start > 0 && value[start - 1] !== "\n" ? "\n" : "";
  const inserted = `${lead}> [!${marker}]\n${body}`;
  const caret = start + inserted.length;
  return {
    value: value.slice(0, start) + inserted + value.slice(end),
    selectionStart: selected ? start + lead.length : caret,
    selectionEnd: caret,
  };
};

/** The Markdown a toolbar button writes (§4): at the cursor, or around the selection where that makes sense. */
export const applyMarkdownAction = (edit: IMarkdownEdit, action: MarkdownAction): IMarkdownEdit => {
  switch (action) {
    case "heading":
      return prefixLines(edit, () => "### ");
    case "bold":
      return wrap(edit, "**", "**");
    case "italic":
      return wrap(edit, "_", "_");
    case "bulletedList":
      return prefixLines(edit, () => "- ");
    case "numberedList":
      return prefixLines(edit, (index) => `${index + 1}. `);
    case "link": {
      const linked = wrap(edit, "[", "](https://)");
      // With a selection, the cursor goes where the address is typed; without one, between the brackets.
      if (edit.selectionStart === edit.selectionEnd) return linked;
      const caret = linked.selectionEnd + "](https://".length;
      return { ...linked, selectionStart: caret, selectionEnd: caret };
    }
    case "note":
      return box(edit, "NOTE");
    case "warning":
      return box(edit, "WARNING");
  }
};

const BUTTONS: {
  action: MarkdownAction;
  icon: LucideIcon;
  labelKey: string;
  className?: string;
}[] = [
  { action: "heading", icon: Heading, labelKey: "PLATFORM_ADMIN.BANNER_TOOL_HEADING" },
  { action: "bold", icon: Bold, labelKey: "PLATFORM_ADMIN.BANNER_TOOL_BOLD" },
  { action: "italic", icon: Italic, labelKey: "PLATFORM_ADMIN.BANNER_TOOL_ITALIC" },
  { action: "bulletedList", icon: List, labelKey: "PLATFORM_ADMIN.BANNER_TOOL_BULLETED_LIST" },
  {
    action: "numberedList",
    icon: ListOrdered,
    labelKey: "PLATFORM_ADMIN.BANNER_TOOL_NUMBERED_LIST",
  },
  { action: "link", icon: Link, labelKey: "PLATFORM_ADMIN.BANNER_TOOL_LINK" },
  {
    action: "note",
    icon: Info,
    labelKey: "PLATFORM_ADMIN.BANNER_TOOL_NOTE_BOX",
    className: "text-blue-600 dark:text-blue-500",
  },
  {
    action: "warning",
    icon: TriangleAlert,
    labelKey: "PLATFORM_ADMIN.BANNER_TOOL_WARNING_BOX",
    className: "text-amber-600 dark:text-amber-500",
  },
];

interface IBannerMarkdownToolbarProps {
  textareaRef: RefObject<HTMLTextAreaElement | null>;
  value: string;
  onChange: (value: string) => void;
  /** Off in Preview: the toolbar works on the text being written. */
  disabled?: boolean;
}

/** The details content's formatting buttons (GitHub-like). */
export function BannerMarkdownToolbar({
  textareaRef,
  value,
  onChange,
  disabled = false,
}: Readonly<IBannerMarkdownToolbarProps>) {
  const { t } = useT(I18N_MODULE);

  const run = (action: MarkdownAction) => {
    const textarea = textareaRef.current;
    const edit = applyMarkdownAction(
      {
        value,
        selectionStart: textarea?.selectionStart ?? value.length,
        selectionEnd: textarea?.selectionEnd ?? value.length,
      },
      action,
    );
    onChange(edit.value);
    // After React has written the new value, put the cursor where the admin types next.
    requestAnimationFrame(() => {
      const current = textareaRef.current;
      if (!current) return;
      current.focus();
      current.setSelectionRange(edit.selectionStart, edit.selectionEnd);
    });
  };

  return (
    <div
      role="toolbar"
      aria-label={t("PLATFORM_ADMIN.BANNER_FORMATTING")}
      className="flex flex-wrap gap-0.5"
    >
      {BUTTONS.map(({ action, icon: Icon, labelKey, className }) => (
        <Tooltip key={action}>
          <TooltipTrigger asChild>
            <Button
              type="button"
              variant="ghost"
              size="icon"
              className="h-8 w-8"
              aria-label={t(labelKey)}
              disabled={disabled}
              onClick={() => run(action)}
            >
              <Icon className={className ? `h-4 w-4 ${className}` : "h-4 w-4"} aria-hidden />
            </Button>
          </TooltipTrigger>
          <TooltipContent>{t(labelKey)}</TooltipContent>
        </Tooltip>
      ))}
    </div>
  );
}
