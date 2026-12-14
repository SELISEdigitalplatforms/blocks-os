"use client";
import { type ComponentProps, useState } from "react";
import { Upload } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import { WorkflowImportDialog } from "@/modules/logic/workflow/components/workflow-import-dialog";
import { useT } from "@seliseblocks/genesis-os";

type ImportWorkflowProps = {
  buttonClassName?: string;
  hideLabelOnMobile?: boolean;
  label?: string;
  showIcon?: boolean;
  variant?: ComponentProps<typeof Button>["variant"];
};

/** The Import button of the Workflows page; opens the import dialog. */
export const ImportWorkflow = ({
  buttonClassName,
  hideLabelOnMobile = true,
  label,
  showIcon = true,
  variant = "ghost",
}: ImportWorkflowProps) => {
  const { t } = useT("logic.workflow");
  const [open, setOpen] = useState(false);

  return (
    <>
      <Button
        type="button"
        size="sm"
        variant={variant}
        onClick={() => setOpen(true)}
        className={cn(
          variant === "ghost" && "text-primary hover:text-primary gap-1",
          buttonClassName,
        )}
      >
        {showIcon && <Upload className="h-4 w-4" />}
        <span className={cn(hideLabelOnMobile && "sr-only sm:not-sr-only", showIcon && "ml-2.5")}>
          {label ?? t("IMPORT_WORKFLOW.IMPORT")}
        </span>
      </Button>
      <WorkflowImportDialog open={open} onOpenChange={setOpen} />
    </>
  );
};
