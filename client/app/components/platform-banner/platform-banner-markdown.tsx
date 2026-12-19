import { Info, TriangleAlert } from "lucide-react";
import type { ReactNode } from "react";
import type { Components } from "react-markdown";
import ReactMarkdown from "react-markdown";
import remarkGfm from "remark-gfm";
import { useT } from "@seliseblocks/genesis-os";
import { bannerIconClasses, bannerVariantClasses } from "@/components/ui-kits/banner/banner";
import { cn } from "@/lib/utils";

const I18N_MODULE = "os.shared";

/** Links that may open: web pages and e-mail. Anything else (javascript:, data:, relative paths) stays plain text. */
const SAFE_LINK = /^(https?:|mailto:)/i;

export const isSafeBannerLink = (href: string | undefined): href is string => {
  if (!href || !SAFE_LINK.test(href.trim())) return false;
  try {
    const url = new URL(href.trim());
    return url.protocol === "http:" || url.protocol === "https:" || url.protocol === "mailto:";
  } catch {
    return false;
  }
};

type CalloutKind = "note" | "warning";

interface IMdNode {
  type: string;
  value?: string;
  children?: IMdNode[];
  data?: { hProperties?: Record<string, unknown> };
}

const CALLOUT_MARKER = /^\[!(NOTE|WARNING)\][ \t]*(?:\r?\n|$)/i;

/**
 * GitHub's note boxes: a blockquote whose first line is `[!NOTE]` or `[!WARNING]` loses that line and is marked
 * with `data-callout`, which the `blockquote` renderer below turns into a box. Other blockquotes stay quotes.
 */
const markCallout = (blockquote: IMdNode) => {
  const paragraph = blockquote.children?.[0];
  const text = paragraph?.type === "paragraph" ? paragraph.children?.[0] : undefined;
  const match = text?.type === "text" ? CALLOUT_MARKER.exec(text.value ?? "") : null;
  if (!paragraph || !text || !match) return;

  text.value = (text.value ?? "").slice(match[0].length);
  if (!text.value) paragraph.children = paragraph.children?.slice(1);
  // A soft break right after the marker line would start the box with an empty line.
  if (paragraph.children?.[0]?.type === "break") paragraph.children = paragraph.children.slice(1);
  if (paragraph.children?.length === 0) blockquote.children = blockquote.children?.slice(1);

  const kind: CalloutKind = match[1].toUpperCase() === "WARNING" ? "warning" : "note";
  blockquote.data = { ...blockquote.data, hProperties: { dataCallout: kind } };
};

const walk = (node: IMdNode) => {
  // Raw HTML is shown as the text the admin typed: never parsed, never dropped without a trace.
  if (node.type === "html") node.type = "text";
  if (node.type === "blockquote") markCallout(node);
  node.children?.forEach(walk);
};

const remarkCallouts = () => (tree: IMdNode) => walk(tree);

function Callout({ kind, children }: Readonly<{ kind: CalloutKind; children: ReactNode }>) {
  const { t } = useT(I18N_MODULE);
  const variant = kind === "warning" ? "warning" : "info";
  const Icon = kind === "warning" ? TriangleAlert : Info;
  return (
    <div className={cn("rounded-md border p-3", bannerVariantClasses[variant])}>
      <p className="flex items-center gap-1.5 text-xs font-semibold">
        <Icon className={cn("h-4 w-4 shrink-0", bannerIconClasses[variant])} aria-hidden />
        {kind === "warning" ? t("PLATFORM_BANNER.WARNING") : t("PLATFORM_BANNER.NOTE")}
      </p>
      <div className="mt-1 space-y-2">{children}</div>
    </div>
  );
}

const heading = (Tag: "h3" | "h4") =>
  function BannerHeading({ children }: Readonly<{ children?: ReactNode }>) {
    // Never larger than the window title (text-lg).
    return <Tag className="text-sm font-semibold text-high-emphasis">{children}</Tag>;
  };

const components: Components = {
  h1: heading("h3"),
  h2: heading("h3"),
  h3: heading("h3"),
  h4: heading("h4"),
  h5: heading("h4"),
  h6: heading("h4"),
  p: ({ children }) => <p className="wrap-break-word">{children}</p>,
  ul: ({ children }) => <ul className="list-disc space-y-1 pl-5">{children}</ul>,
  ol: ({ children }) => <ol className="list-decimal space-y-1 pl-5">{children}</ol>,
  a: ({ href, children }) =>
    isSafeBannerLink(href) ? (
      <a
        href={href}
        target="_blank"
        rel="noopener noreferrer"
        className="text-primary underline underline-offset-2"
      >
        {children}
      </a>
    ) : (
      <span>{children}</span>
    ),
  // No pictures in this phase: an image is its alt text, and nothing is loaded.
  img: ({ alt }) => <span>{alt}</span>,
  blockquote: ({ children, ...props }) => {
    const kind = (props as Record<string, unknown>)["data-callout"];
    if (kind === "note" || kind === "warning") return <Callout kind={kind}>{children}</Callout>;
    return (
      <blockquote className="border-l-2 border-border pl-3 text-muted-foreground">
        {children}
      </blockquote>
    );
  },
};

const remarkPlugins = [remarkGfm, remarkCallouts];

/**
 * A banner's details content: Markdown with GitHub's extras and note boxes. Raw HTML is shown as text (turned
 * into text nodes, and there is no `rehype-raw`), only http(s) and mailto links work and open in a new tab, and images are not loaded. The admin's
 * editor preview and the users' window both use this component, so what the admin sees is what users get.
 */
export function PlatformBannerMarkdown({
  content,
  className,
}: Readonly<{ content: string; className?: string }>) {
  return (
    <div className={cn("space-y-2 text-sm leading-6", className)}>
      <ReactMarkdown remarkPlugins={remarkPlugins} components={components}>
        {content}
      </ReactMarkdown>
    </div>
  );
}
