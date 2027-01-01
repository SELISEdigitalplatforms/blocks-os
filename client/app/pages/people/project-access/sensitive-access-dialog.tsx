import type { RefObject } from "react";
import { AlertTriangle } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { I18N_MODULE, featureName, operationName, operationWarning } from "./access-labels";
import type { SensitiveBlock } from "./sensitive-changes";

export interface SensitiveAccessDialogProps {
  open: boolean;
  /** The name the access page uses: first name, or the email address. */
  personName: string;
  /** The person has not accepted the invitation yet. */
  isPending: boolean;
  blocks: SensitiveBlock[];
  isSaving: boolean;
  onCancel: () => void;
  onConfirm: () => void;
  /** Where the focus goes back when the box closes: the page's "Save changes" (§4 Accessibility). */
  returnFocusRef?: RefObject<HTMLElement | null>;
}

const Block = ({ block }: { block: SensitiveBlock }) => {
  const { t } = useT(I18N_MODULE);
  if (block.kind === "full") {
    return (
      <li className="rounded-lg border p-3">
        <p className="font-medium">
          {t("SENSITIVE_CONFIRM.WHOLE_ENVIRONMENT", { environment: block.environment })}
        </p>
        <p>{t("SENSITIVE_CONFIRM.FULL_ACCESS")}</p>
        <p className="flex items-start gap-1.5 text-xs text-warning-700">
          <AlertTriangle className="mt-0.5 h-3 w-3 shrink-0" aria-hidden />
          {t("SENSITIVE_CONFIRM.FULL_INCLUDES")}
        </p>
      </li>
    );
  }
  return (
    <li className="rounded-lg border p-3">
      <p className="font-medium">
        {t("SENSITIVE_CONFIRM.MENU_IN_ENVIRONMENT", {
          menu: featureName(block.feature),
          environment: block.environment,
        })}
      </p>
      <ul className="mt-1 flex flex-col gap-1">
        {block.operations.map((operation) => (
          <li key={operation.id}>
            <p>{operationName(block.feature.id, operation)}</p>
            <p className="flex items-start gap-1.5 text-xs text-warning-700">
              <AlertTriangle className="mt-0.5 h-3 w-3 shrink-0" aria-hidden />
              {operationWarning(block.feature.id, operation)}
            </p>
          </li>
        ))}
      </ul>
    </li>
  );
};

/**
 * "Give {name} sensitive access?" (SPEC38 §4 Confirmation box). Opens instead of saving when the
 * edits newly give a sensitive action or a whole environment. Cancel, Escape and the close button
 * keep every edit; "Save changes" sends the one request. A long list scrolls inside the box while
 * the title and the buttons stay visible.
 */
export const SensitiveAccessDialog = ({
  open,
  personName,
  isPending,
  blocks,
  isSaving,
  onCancel,
  onConfirm,
  returnFocusRef,
}: SensitiveAccessDialogProps) => {
  const { t } = useT(I18N_MODULE);
  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        if (!next && !isSaving) onCancel();
      }}
    >
      <DialogContent
        // The box opens without a trigger, so Radix would focus nothing on close.
        onCloseAutoFocus={(event) => {
          event.preventDefault();
          document.body.style.pointerEvents = "";
          returnFocusRef?.current?.focus();
        }}
        className="flex max-h-[calc(100dvh-2rem)] w-[calc(100%-2rem)] max-w-lg flex-col gap-4 rounded-md"
      >
        <DialogHeader>
          <DialogTitle className="pr-6 text-left text-lg font-semibold wrap-anywhere">
            {t("SENSITIVE_CONFIRM.TITLE", { person: personName })}
          </DialogTitle>
          <DialogDescription className="text-left text-sm text-medium-emphasis wrap-anywhere">
            {isPending
              ? t("SENSITIVE_CONFIRM.DESCRIPTION_PENDING", { person: personName })
              : t("SENSITIVE_CONFIRM.DESCRIPTION", { person: personName })}
          </DialogDescription>
        </DialogHeader>
        <ul className="flex min-h-0 flex-1 flex-col gap-2 overflow-y-auto text-sm">
          {blocks.map((block) => (
            <Block key={block.key} block={block} />
          ))}
        </ul>
        <DialogFooter className="flex flex-row justify-end gap-2">
          <Button variant="outline" className="min-h-11" disabled={isSaving} onClick={onCancel}>
            {t("common:CANCEL")}
          </Button>
          <Button className="min-h-11" disabled={isSaving} onClick={onConfirm}>
            {isSaving ? t("PEOPLE_ACCESS_TAB.SAVING") : t("common:SAVE_CHANGES")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
