import { useCallback, useEffect, useRef } from "react";
import { tStatic } from "@seliseblocks/genesis-os/i18n";
import { toast } from "@/hooks/use-toast";
import { useNotificationListener } from "@/modules/localization/notification";
import { reviewFailureToastText } from "./import-keys-errors";
import { parseImportReviewNotification } from "./import-review-notification";

const MODULE = "localization.tools";

/**
 * The page notice of a review analysed while the Import keys dialog is closed (#305 §4 Page notice,
 * A11). The dialog reports each review it starts or reopens while `analysing`; when the worker ends one
 * of those and the dialog is closed, a toast says it is ready to review or why it could not be
 * analysed. Other notifications (imports, exports, reviews of other tabs) change nothing (C14).
 */
export const useImportReviewNotice = (dialogOpen: boolean) => {
  // reviewId -> file name, for the reviews this page's dialog started.
  const tracked = useRef<Map<string, string>>(new Map());
  const isDialogOpen = useRef(dialogOpen);

  useEffect(() => {
    isDialogOpen.current = dialogOpen;
  }, [dialogOpen]);

  const onReviewStarted = useCallback((reviewId: string, fileName: string) => {
    tracked.current.set(reviewId, fileName);
  }, []);

  const handleNotification = useCallback((data: unknown) => {
    const notification = parseImportReviewNotification(data);
    if (!notification) return;
    const fileName = tracked.current.get(notification.reviewId);
    if (fileName === undefined) return;
    tracked.current.delete(notification.reviewId);
    // An open dialog shows the outcome itself.
    if (isDialogOpen.current) return;
    if (notification.isSuccess) {
      toast({
        title: tStatic(MODULE, "IMPORT_KEYS_DIALOG.REVIEW_READY_TITLE"),
        description: tStatic(MODULE, "IMPORT_KEYS_DIALOG.REVIEW_READY_DESCRIPTION", { fileName }),
      });
      return;
    }
    toast({
      variant: "destructive",
      title: tStatic(MODULE, "IMPORT_KEYS_DIALOG.REVIEW_FAILED_TITLE"),
      description: reviewFailureToastText(notification.errorCode),
    });
  }, []);
  useNotificationListener("language-import-export", handleNotification);

  return { onReviewStarted };
};
