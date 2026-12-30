import React, { useRef, useEffect, forwardRef, useCallback } from "react";
import { ArrowUp, Square } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Textarea } from "@/components/ui-kits/textarea/textarea";
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormMessage,
} from "@/components/ui-kits/form/form";
import { UseFormReturn } from "react-hook-form";
import { LmtQueryAgentForm } from "./utils";
import { useT } from "@seliseblocks/genesis-os";
interface LMTQueryAgentChatInputProps {
  form: UseFormReturn<LmtQueryAgentForm>;
  isThinking: boolean;
  onSubmit: (data: LmtQueryAgentForm) => void;
  onKeyDown?: (e: React.KeyboardEvent<HTMLTextAreaElement>) => void;
  /** Shown instead of Send while a turn is active. */
  onStop?: () => void;
}
export const LMTQueryAgentChatInput = forwardRef<HTMLTextAreaElement, LMTQueryAgentChatInputProps>(
  ({ form, isThinking, onSubmit, onKeyDown, onStop }, ref) => {
    const { t } = useT("os.ai");
    const textareaRef = useRef<HTMLTextAreaElement | null>(null);
    const currentQuery = form.watch("query");
    const isSubmitDisabled = isThinking || !currentQuery?.trim();
    // The textarea keeps its own ref for auto-height; the forwarded ref lets the panel refocus it.
    const setTextareaRef = useCallback(
      (node: HTMLTextAreaElement | null) => {
        textareaRef.current = node;
        if (typeof ref === "function") ref(node);
        else if (ref) ref.current = node;
      },
      [ref],
    );
    useEffect(() => {
      const textarea = textareaRef.current;
      if (!textarea) return;
      textarea.style.height = "auto";
      textarea.style.height = `${textarea.scrollHeight}px`;
    }, [currentQuery]);
    return (
      <div className="w-full shrink-0 px-6 pb-4">
        <Form {...form}>
          <form
            className="w-full"
            onSubmit={form.handleSubmit(onSubmit)}
            aria-label={t("LMT_QUERY_AGENT_CHAT_INPUT.SEND_MESSAGE_FORM")}
          >
            <div className="flex items-center gap-1 rounded-sm border p-2.5">
              <FormField
                control={form.control}
                name="query"
                render={({ field }) => (
                  <FormItem className="flex-1">
                    <FormControl>
                      <Textarea
                        {...field}
                        ref={setTextareaRef}
                        rows={1}
                        placeholder={t("LMT_QUERY_AGENT_CHAT_INPUT.TYPE_A_MESSAGE")}
                        className="max-h-[120px] min-h-fit w-full resize-none border-0 p-0 text-base text-medium-emphasis focus-visible:ring-0 focus-visible:ring-offset-0"
                        style={
                          { scrollbarWidth: "none", msOverflowStyle: "none" } as React.CSSProperties
                        }
                        onKeyDown={onKeyDown}
                        disabled={isThinking}
                        aria-label={t("LMT_QUERY_AGENT_CHAT_INPUT.MESSAGE_INPUT")}
                      />
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
              {isThinking && onStop ? (
                <Button
                  type="button"
                  size="sm"
                  variant="ghost"
                  className="h-8 w-8 rounded-sm bg-secondary p-1.5"
                  onClick={onStop}
                  aria-label={t("LMT_QUERY_AGENT.STOP")}
                >
                  <Square className="aspect-square w-4" aria-hidden="true" />
                </Button>
              ) : (
                <Button
                  type="submit"
                  size="sm"
                  variant="ghost"
                  className="h-8 w-8 rounded-sm bg-secondary p-1.5"
                  disabled={isSubmitDisabled}
                  aria-label={t("LMT_QUERY_AGENT_CHAT_INPUT.SEND_MESSAGE")}
                >
                  <ArrowUp className="aspect-square w-4" aria-hidden="true" />
                </Button>
              )}
            </div>
          </form>
        </Form>
      </div>
    );
  },
);
LMTQueryAgentChatInput.displayName = "LMTQueryAgentChatInput";
