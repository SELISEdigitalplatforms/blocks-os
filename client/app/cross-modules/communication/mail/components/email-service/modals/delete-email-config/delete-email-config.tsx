import { Button } from "@/components/ui-kits/button/button";
import {
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from "@/components/ui-kits/dialog/dialog";
import React from "react";
import { useT } from "@seliseblocks/genesis-os";
import { toast } from "@/hooks/use-toast";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Banner } from "@/components/ui-kits/banner/banner";
import { useDeleteEmailConfig, useGetEmailConfigUsage } from "../../../../hooks/use-email-config";
interface DeleteEmailConfigProps {
  configId: string;
  onClose: () => void;
  /**
   * The configuration's name when it is the project default: the dialog then warns that
   * organizations without a default of their own fall back to the platform default.
   */
  projectDefaultName?: string;
  /**
   * The configuration's name and how many organizations share it as their default: with any, the
   * dialog warns where their mail goes next.
   */
  sharedDefault?: { name: string; count: number };
}
const DeleteEmailConfig: React.FC<DeleteEmailConfigProps> = ({
  configId,
  onClose,
  projectDefaultName,
  sharedDefault,
}) => {
  const { t } = useT("os.communication.mail");
  const { isPending, mutateAsync } = useDeleteEmailConfig();
  // Read when the dialog opens. Deleting never depends on it: templates that name the
  // configuration fall back at send time, so a failed count only hides the number.
  const usage = useGetEmailConfigUsage(configId);
  const deleteConfig = async () => {
    try {
      const res = await mutateAsync({ configurationId: configId });
      if (res?.isSuccess) {
        toast({
          variant: "success",
          title: t("common:SUCCESS"),
          description: t("DELETE_EMAIL_CONFIG.DELETED_SUCCESS"),
        });
        onClose();
      } else {
        toast({
          variant: "destructive",
          title: t("common:ERROR"),
          description: JSON.stringify(res?.errors),
        });
      }
    } catch (error) {
      toast({
        variant: "destructive",
        title: t("common:ERROR"),
        description: JSON.stringify(error),
      });
    }
  };
  return (
    <DialogContent className="rounded-md sm:max-w-[450px]">
      <DialogHeader>
        <DialogTitle className="text-left">{t("DELETE_EMAIL_CONFIG.TITLE")}</DialogTitle>
        <DialogDescription className="mt-4 text-left">
          <div>{t("DELETE_EMAIL_CONFIG.CONFIRM")}</div>
          <div className="mt-3 text-high-emphasis">
            {usage.isLoading && <Skeleton className="h-5 w-3/4 rounded" />}
            {usage.isError && t("DELETE_EMAIL_CONFIG.USAGE_UNAVAILABLE")}
            {!usage.isLoading &&
              !usage.isError &&
              typeof usage.data === "number" &&
              t("DELETE_EMAIL_CONFIG.USAGE", { count: usage.data })}
          </div>
          <span className="opacity-0">{configId}</span>
        </DialogDescription>
      </DialogHeader>
      {projectDefaultName && (
        <Banner variant="warning" className="mb-0">
          {t("DELETE_EMAIL_CONFIG.PROJECT_DEFAULT_WARNING", { name: projectDefaultName })}
        </Banner>
      )}
      {!!sharedDefault?.count && (
        <Banner variant="warning" className="mb-0">
          {t("DELETE_EMAIL_CONFIG.SHARED_DEFAULT_WARNING", sharedDefault)}
        </Banner>
      )}
      <DialogFooter className="flex flex-row gap-2">
        <DialogTrigger>
          <Button variant="outline" size="default" disabled={false}>
            {t("common:CANCEL")}
          </Button>
        </DialogTrigger>
        <Button size="default" className="bg-error" onClick={deleteConfig} disabled={isPending}>
          {t("DELETE_EMAIL_CONFIG.DELETE_CONFIGURATION")}
        </Button>
      </DialogFooter>
    </DialogContent>
  );
};
export default DeleteEmailConfig;
