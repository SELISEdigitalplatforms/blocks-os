"use client";

import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import {
  useDeleteMockData,
  useGetMockData,
} from "@/modules/data/data-gateway/hooks/use-configuration";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { Loader, Trash2 } from "lucide-react";
import { useEffect, useState } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";

interface CleanTestDataModalProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
}

export const CleanTestDataModal = ({
  open,
  onOpenChange,
}: CleanTestDataModalProps) => {
  const { t } = useT("data.gateway.schema");
  const selectedProject = useProjectStore().selectedProject;
  const projectKey = selectedProject?.tenantId || "";

  const { data: mockDataResponse, isLoading, refetch } = useGetMockData();
  const { mutateAsync: deleteMockData, isPending: isDeleting } =
    useDeleteMockData();

  const [selectedSchemas, setSelectedSchemas] = useState<string[]>([]);
  const [selectAll, setSelectAll] = useState(false);

  const mockDataItems = mockDataResponse?.data?.items || [];

  // Refetch data when modal opens
  const [prevOpen, setPrevOpen] = useState<boolean | null>(null);
  if (open !== prevOpen) {
    setPrevOpen(open);
    if (open) {
      setSelectedSchemas([]);
      setSelectAll(false);
    }
  }

  useEffect(() => {
    if (open) {
      refetch();
    }
  }, [open, refetch]);

  // Handle select all
  const handleSelectAll = (checked: boolean) => {
    setSelectAll(checked);
    if (checked) {
      setSelectedSchemas(mockDataItems.map((item) => item.schemaName));
    } else {
      setSelectedSchemas([]);
    }
  };

  // Handle individual selection
  const handleSelectSchema = (schemaName: string, checked: boolean) => {
    if (checked) {
      setSelectedSchemas([...selectedSchemas, schemaName]);
    } else {
      setSelectedSchemas(selectedSchemas.filter((name) => name !== schemaName));
      setSelectAll(false);
    }
  };

  // Handle delete
  const handleDelete = async () => {
    try {
      await deleteMockData({
        projectKey,
        schemaNames: selectedSchemas,
      });

      showSuccessToast({
        description: t("CLEAN_TEST_DATA_MODAL.SUCCESSFULLY_DELETED_TEST_DATA_FOR", { length: selectedSchemas.length }),
      });

      // Reset selections and close modal
      setSelectedSchemas([]);
      setSelectAll(false);
      onOpenChange(false);
    } catch (error) {
      showErrorToast({ errors: error });
    }
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-xl rounded-sm border border-border/40">
        <DialogHeader>
          <DialogTitle className="flex items-center gap-2 text-sm font-semibold text-foreground">
            <Trash2 className="h-4 w-4 text-indigo-400" />
            {t("CLEAN_TEST_DATA_MODAL.CLEAN_TEST_DATA")}
          </DialogTitle>
          <DialogDescription className="text-xs text-muted-foreground">
            {t("CLEAN_TEST_DATA_MODAL.SELECT_SCHEMAS_TO_DELETE_THEIR_TEST")}
          </DialogDescription>
        </DialogHeader>

        <div className="max-h-[380px] overflow-y-auto">
          {isLoading && (
            <div className="flex items-center justify-center py-10">
              <Loader className="h-5 w-5 animate-spin text-muted-foreground" />
            </div>
          )}
          {!isLoading && mockDataItems.length === 0 && (
            <div className="py-10 text-center text-xs text-muted-foreground">
              {t("CLEAN_TEST_DATA_MODAL.NO_TEST_DATA_FOUND")}
            </div>
          )}
          {!isLoading && mockDataItems.length !== 0 && (
            <div className="space-y-3">
              {/* Select All */}
              <div className="flex items-center gap-2 border-b border-border/40 pb-3">
                <Checkbox
                  id="select-all"
                  checked={selectAll}
                  onCheckedChange={handleSelectAll}
                />
                <label htmlFor="select-all" className="flex-1 cursor-pointer text-xs font-medium text-muted-foreground">
                  {t("CLEAN_TEST_DATA_MODAL.SELECT_ALL_LENGTH", { length: mockDataItems.length })}
                </label>
              </div>

              {/* Grid */}
              <div className="grid grid-cols-2 gap-2">
                {mockDataItems.map((item) => (
                  <label
                    key={item.schemaName}
                    htmlFor={item.schemaName}
                    className="flex cursor-pointer items-start gap-2.5 rounded-sm border border-border/40 bg-muted/10 p-3 transition-colors hover:border-primary/40 hover:bg-muted/20"
                  >
                    <Checkbox
                      id={item.schemaName}
                      checked={selectedSchemas.includes(item.schemaName)}
                      onCheckedChange={(checked) =>
                        handleSelectSchema(item.schemaName, checked as boolean)
                      }
                      className="mt-0.5 shrink-0"
                    />
                    <span className="text-xs font-medium text-foreground">
                      {item.collectionName}
                      <span className="ml-1 text-muted-foreground">
                        ({t("CLEAN_TEST_DATA_MODAL.RECORD_COUNT", { count: item.count })})
                      </span>
                    </span>
                  </label>
                ))}
              </div>
            </div>
          )}
        </div>

        <DialogFooter className="gap-2">
          {/* `outline`, not `ghost` — ghost has no resting border/background of
              its own, only a hover state, so paired with muted text it read
              as a disabled control until the cursor found it. */}
          <Button
            variant="outline"
            size="sm"
            className="text-muted-foreground hover:text-foreground"
            onClick={() => onOpenChange(false)}
            disabled={isDeleting}
          >
            {t("common:CANCEL")}
          </Button>
          <Button
            size="sm"
            onClick={handleDelete}
            disabled={isDeleting || selectedSchemas.length === 0}
            className="gap-1.5 bg-rose-600/90 text-white shadow-[0_0_12px_-2px_rgba(225,29,72,0.4)] hover:bg-rose-600 hover:shadow-[0_0_16px_-2px_rgba(225,29,72,0.5)] disabled:opacity-40"
          >
            {isDeleting ? (
              <>
                <Loader className="h-3.5 w-3.5 animate-spin" />
                {t("CLEAN_TEST_DATA_MODAL.DELETING")}
              </>
            ) : (
              t("common:DELETE")
            )}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
