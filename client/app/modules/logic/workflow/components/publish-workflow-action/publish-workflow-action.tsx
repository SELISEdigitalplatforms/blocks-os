import { useState } from "react";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { Button } from "@/components/ui-kits/button/button";
import { ChevronDown, Loader2 } from "lucide-react";
import { useParams } from "react-router";
import { useWorkflowActions } from "@/modules/logic/workflow/hooks/use-workflow-actions";
import {
  PublishConfirmationModal,
  UnpublishConfirmationModal,
} from "@/modules/logic/workflow/components/workflow-confirmation-modals";
import { PublishWorkflowModal } from "@/modules/logic/workflow/components/publish-workflow-modal/publish-workflow-modal";
import { useT } from "@seliseblocks/genesis-os";
import { Banner } from "@/components/ui-kits/banner/banner";
import { useWorkflowStore } from "@/modules/logic/workflow/store";
import { manualPublishWarning } from "@/modules/logic/workflow/utils/manual-trigger";
import { useFunctionStepWarningLines } from "@/modules/logic/workflow/hooks/use-function-step-warnings";

interface PublishWorkflowActionProps {
  isDirty?: boolean;
  hasUnsavedChanges?: boolean;
  isPublished?: boolean;
  onActionComplete?: () => void;
}

export const PublishWorkflowAction = ({
  isDirty,
  hasUnsavedChanges,
  isPublished,
  onActionComplete,
}: PublishWorkflowActionProps) => {
  const { t } = useT("logic.workflow");
  const { id: workflowId } = useParams<{ id: string }>();

  const [isPublishDialogOpen, setIsPublishDialogOpen] = useState(false);
  const [isPublishConfirmOpen, setIsPublishConfirmOpen] = useState(false);
  const [isUnpublishDialogOpen, setIsUnpublishDialogOpen] = useState(false);
  const [publishVersionName, setPublishVersionName] = useState("");
  const [publishDescription, setPublishDescription] = useState("");

  const {
    handlePublishNew,
    handlePublishUnversioned: publishUnversioned,
    handleUnpublish: unpublish,
    isPublishingNew,
    isPublishingUnversioned,
    isUnpublishing,
  } = useWorkflowActions();

  // Manual Triggers never start a published workflow; the warning comes from the editor's nodes, no request.
  // A string selector: the header re-renders only when the warning itself changes, not on every node move.
  const warning = useWorkflowStore((state) => manualPublishWarning(Object.values(state.nodesMap)));
  // Only Manual Triggers: the published workflow could never run, so publishing is refused (the server refuses too).
  const publishBlocked = warning === "all";
  const manualTriggerBanner =
    warning === "none" ? null : publishBlocked ? (
      <Banner variant="destructive">{t("PUBLISH_WORKFLOW_ACTION.ONLY_MANUAL_TRIGGERS")}</Banner>
    ) : (
      <Banner variant="warning">{t("PUBLISH_WORKFLOW_ACTION.MANUAL_TRIGGERS_NEVER_START")}</Banner>
    );
  // Function steps that will (or may) be refused: a private function in a workflow that can run without a user, etc.
  const functionWarnings = useFunctionStepWarningLines();
  const functionStepBanner =
    functionWarnings.length === 0 ? null : (
      <Banner variant="warning" title={t("PUBLISH_WORKFLOW_ACTION.FUNCTION_STEPS_MAY_FAIL")}>
        {functionWarnings.map((line) => (
          <span key={line} className="block">{line}</span>
        ))}
      </Banner>
    );
  const manualTriggerNotice =
    manualTriggerBanner || functionStepBanner ? (
      <>
        {manualTriggerBanner}
        {functionStepBanner}
      </>
    ) : undefined;

  const handleOpenPublishDialog = () => {
    if (!isPublished && !isDirty) {
      setIsPublishConfirmOpen(true);
    } else {
      const id = Math.random().toString(16).substring(2, 10);
      setPublishVersionName(`Version ${id}`);
      setPublishDescription("");
      setIsPublishDialogOpen(true);
    }
  };

  const handlePublish = () => {
    if (!workflowId || publishBlocked) return;
    handlePublishNew(workflowId, publishVersionName, publishDescription, () => {
      setIsPublishDialogOpen(false);
      onActionComplete?.();
    });
  };

  const handlePublishUnversioned = () => {
    if (!workflowId || publishBlocked) return;
    publishUnversioned(workflowId, undefined, () => {
      setIsPublishConfirmOpen(false);
      onActionComplete?.();
    });
  };

  const handleUnpublish = () => {
    if (!workflowId) return;
    unpublish(workflowId, () => {
      setIsUnpublishDialogOpen(false);
      onActionComplete?.();
    });
  };

  const isPending = isPublishingNew || isPublishingUnversioned || isUnpublishing;
  const isPublishedAndClean = isPublished && !isDirty;
  const isPublishDisabled = isPending || hasUnsavedChanges || isPublishedAndClean;
  const isDropdownDisabled = isPending || hasUnsavedChanges;

  return (
    <>
      <DropdownMenu>
        <div className="inline-flex overflow-hidden rounded-sm border border-input bg-background">
          <Button
            variant="outline"
            size="sm"
            className="gap-2 rounded-none border-0 border-r border-input px-4 hover:bg-accent disabled:opacity-50"
            disabled={isPublishDisabled}
            onClick={handleOpenPublishDialog}
          >
            {isPending && <Loader2 className="h-4 w-4 animate-spin" />}
            {isPublishedAndClean && <span className="h-2.5 w-2.5 rounded-full bg-green-500" />}
            {isPublishedAndClean
              ? t("PUBLISH_WORKFLOW_ACTION.PUBLISHED")
              : t("PUBLISH_WORKFLOW_ACTION.PUBLISH")}
          </Button>
          <DropdownMenuTrigger asChild>
            <Button
              variant="outline"
              size="sm"
              aria-label={t("PUBLISH_WORKFLOW_ACTION.OPEN_PUBLISH_ACTIONS")}
              className="rounded-none border-0 px-3 hover:bg-accent"
              disabled={isDropdownDisabled}
            >
              <ChevronDown className="h-4 w-4" />
            </Button>
          </DropdownMenuTrigger>
        </div>
        <DropdownMenuContent align="end">
          <DropdownMenuItem
            onClick={(e) => {
              if (hasUnsavedChanges || isPublishedAndClean) {
                e.preventDefault();
                return;
              }
              handleOpenPublishDialog();
            }}
            disabled={hasUnsavedChanges || isPublishedAndClean}
          >
            {t("PUBLISH_WORKFLOW_ACTION.PUBLISH")}
          </DropdownMenuItem>
          <DropdownMenuItem
            onClick={(e) => {
              if (!isPublished) {
                e.preventDefault();
                return;
              }
              setIsUnpublishDialogOpen(true);
            }}
            disabled={!isPublished}
          >
            {t("PUBLISH_WORKFLOW_ACTION.UNPUBLISH")}
          </DropdownMenuItem>
        </DropdownMenuContent>
      </DropdownMenu>

      <PublishWorkflowModal
        open={isPublishDialogOpen}
        onOpenChange={setIsPublishDialogOpen}
        publishVersionName={publishVersionName}
        setPublishVersionName={setPublishVersionName}
        publishDescription={publishDescription}
        setPublishDescription={setPublishDescription}
        onPublish={handlePublish}
        isPublishing={isPublishingNew}
        notice={manualTriggerNotice}
        publishBlocked={publishBlocked}
      />

      <PublishConfirmationModal
        open={isPublishConfirmOpen}
        onOpenChange={setIsPublishConfirmOpen}
        onConfirm={handlePublishUnversioned}
        isPending={isPublishingUnversioned}
        notice={manualTriggerNotice}
        publishBlocked={publishBlocked}
      />

      <UnpublishConfirmationModal
        open={isUnpublishDialogOpen}
        onOpenChange={setIsUnpublishDialogOpen}
        onConfirm={handleUnpublish}
        isPending={isUnpublishing}
      />
    </>
  );
};
