import type { ReactNode } from "react";
import { renderRichText } from "@/modules/logic/lib/rich-text";

/** Inline code inside a translated sentence. */
export const mono = (text: string): ReactNode => <code className="font-mono text-xs">{text}</code>;

/** Bold text inside a translated sentence. */
export const strong = (text: string): ReactNode => <span className="font-semibold text-high-emphasis">{text}</span>;

/** A translated sentence whose `<0>…</0>` parts are code. */
export const withCode = (text: string): ReactNode[] => renderRichText(text, [mono, mono, mono, mono]);
