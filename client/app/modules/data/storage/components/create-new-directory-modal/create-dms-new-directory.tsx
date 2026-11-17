"use client";

import { z } from "zod";
import { zodResolver } from "@hookform/resolvers/zod";

import {
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
  DialogDescription,
  DialogClose,
  DialogFooter,
} from "@/components/ui-kits/dialog/dialog";

import { Button } from "@/components/ui-kits/button/button";
import { Input } from "@/components/ui-kits/input/input";
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@/components/ui-kits/form/form";
import { useForm } from "react-hook-form";
import { useCreateDmsDirectory } from "@/modules/data/storage/hooks/use-dms";
import { CreateDirectoryDto } from "@/modules/data/storage/models/dms.model";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { cn } from "@/lib/utils";
import { FolderPlus, LoaderCircle } from "lucide-react";
import { useT, tStatic } from "@seliseblocks/genesis-os/i18n";

const DATA_STORAGE_MODULE = "data.storage";

const createDirectorySchema = z.lazy(() => z.object({
  name: z.string().min(1, tStatic(DATA_STORAGE_MODULE, "CREATE_DMS_NEW_DIRECTORY.DIRECTORY_NAME_IS_REQUIRED")),
  objectAccessLevel: z.union([z.literal("Creator"), z.literal("Organization"), z.literal("")]),
}));

const GENERAL_ACCESS_OPTIONS = [
  { value: "", get label() { return tStatic(DATA_STORAGE_MODULE, "CREATE_DMS_NEW_DIRECTORY.DEFAULT_UNRESTRICTED_UNTIL_SHARED"); } },
  { value: "Creator", get label() { return tStatic(DATA_STORAGE_MODULE, "CREATE_DMS_NEW_DIRECTORY.ONLY_ME_UNTIL_I_SHARE_IT"); } },
  { value: "Organization", get label() { return tStatic(DATA_STORAGE_MODULE, "CREATE_DMS_NEW_DIRECTORY.ANYONE_IN_MY_ORGANIZATION"); } },
] as const;

type CreateDirectoryFormData = z.infer<typeof createDirectorySchema>;

type CreateDmsDirectoryModalProps = {
  open: boolean;
  onOpenChange: (value: boolean) => void;
  parentId: string;
  configurationName: string;
  onSuccess?: () => void;
};

export const CreateDmsNewDirectory = ({
  open,
  onOpenChange,
  parentId,
  configurationName,
  onSuccess,
}: CreateDmsDirectoryModalProps) => {
  const { t } = useT(DATA_STORAGE_MODULE);
  const projectKey = useProjectStore().selectedProject?.tenantId || "";
  const { mutateAsync: createDmsDirectoryMutate, isPending } = useCreateDmsDirectory();
  const form = useForm<CreateDirectoryFormData>({
    resolver: zodResolver(createDirectorySchema),
    defaultValues: {
      name: "",
      objectAccessLevel: "",
    },
    mode: "onChange",
  });

  const { isValid } = form.formState;

  const handleOpenChange = (nextOpen: boolean) => {
    if (!nextOpen && !isPending) {
      form.reset();
    }

    onOpenChange(nextOpen);
  };

  const onSubmit = async (data: CreateDirectoryFormData) => {
    try {
      // The directory service routes a payload with a parent to /Directory/CreateDirectory and one
      // without to /Directory/CreateRootDirectory, so the empty root id creates a root directory
      // rather than being sent as a nested one with a blank parent.
      const payload: CreateDirectoryDto = {
        name: data.name,
        parentDirectoryId: parentId || undefined,
        description: t("CREATE_DMS_NEW_DIRECTORY.DIRECTORY_CREATION"),
        configurationName,
        projectKey,
        objectAccessLevel: data.objectAccessLevel || undefined,
      };

      await createDmsDirectoryMutate(payload);
      showSuccessToast({ description: t("CREATE_DMS_NEW_DIRECTORY.DIRECTORY_CREATED_SUCCESSFULLY") });

      form.reset();
      handleOpenChange(false);
      onSuccess?.();
    } catch (error) {
      form.reset();
      return showErrorToast({ errors: error });
    }
  };

  return (
    <Dialog open={open} onOpenChange={handleOpenChange}>
      <DialogContent
        className="max-w-lg gap-0 overflow-hidden p-0"
        onCloseAutoFocus={(event) => {
          event.preventDefault();
          (document.activeElement as HTMLElement | null)?.blur();
          document.body.style.pointerEvents = "";
        }}
      >
        <DialogHeader className="border-b bg-muted/30 px-6 py-5 pr-12">
          <div className="flex items-start gap-3">
            <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg bg-primary/10 text-primary">
              <FolderPlus className="h-5 w-5" aria-hidden="true" />
            </div>
            <div className="space-y-1">
              <DialogTitle>{t("CREATE_DMS_NEW_DIRECTORY.CREATE_DIRECTORY")}</DialogTitle>
              <DialogDescription>
                {t("CREATE_DMS_NEW_DIRECTORY.KEEP_RELATED_FILES_TOGETHER_WITH_A")}
              </DialogDescription>
            </div>
          </div>
        </DialogHeader>

        <Form {...form}>
          <form
            className="space-y-5 px-6 py-5"
            onSubmit={form.handleSubmit(onSubmit)}
            aria-busy={isPending}
          >
            <FormField
              control={form.control}
              name="name"
              render={({ field }) => (
                <FormItem>
                  <FormLabel>{t("CREATE_DMS_NEW_DIRECTORY.DIRECTORY_NAME")}</FormLabel>
                  <FormControl>
                    <Input
                      placeholder={t("CREATE_DMS_NEW_DIRECTORY.ENTER_DIRECTORY_NAME")}
                      disabled={isPending}
                      autoFocus
                      {...field}
                    />
                  </FormControl>
                  <FormMessage />
                </FormItem>
              )}
            />
            <FormField
              control={form.control}
              name="objectAccessLevel"
              render={({ field }) => (
                <FormItem>
                  <FormLabel>{t("CREATE_DMS_NEW_DIRECTORY.DEFAULT_ACCESS")}</FormLabel>
                  <fieldset
                    aria-label={t("CREATE_DMS_NEW_DIRECTORY.DEFAULT_ACCESS")}
                    className="m-0 min-w-0 inline-flex overflow-hidden rounded-sm border border-input"
                  >
                    {GENERAL_ACCESS_OPTIONS.map((o) => {
                      const active = field.value === o.value;
                      return (
                        <button
                          key={o.value}
                          type="button"
                          onClick={() => field.onChange(o.value)}
                          disabled={isPending}
                          className={cn(
                            "border-r border-input px-3 py-1.5 text-sm font-medium transition-colors last:border-r-0 focus:relative focus:outline-hidden focus:ring-2 focus:ring-ring disabled:pointer-events-none disabled:opacity-50",
                            active
                              ? "bg-primary text-primary-foreground"
                              : "bg-background text-muted-foreground hover:bg-muted hover:text-foreground",
                          )}
                          aria-pressed={active}
                        >
                          {o.label}
                        </button>
                      );
                    })}
                  </fieldset>
                  <FormMessage />
                </FormItem>
              )}
            />
            {isPending ? (
              <div
                role="status"
                aria-live="polite"
                className="flex items-center gap-2 rounded-lg bg-muted px-3 py-2 text-sm text-muted-foreground"
              >
                <LoaderCircle className="h-4 w-4 animate-spin" aria-hidden="true" />
                {t("CREATE_DMS_NEW_DIRECTORY.CREATING_DIRECTORY")}
              </div>
            ) : null}
            <DialogFooter className="-mx-6 -mb-5 mt-6 border-t bg-muted/20 px-6 py-4 sm:gap-2">
              <DialogClose asChild>
                <Button variant="outline" disabled={isPending}>
                  {t("common:CANCEL")}
                </Button>
              </DialogClose>
              <Button type="submit" variant="default" disabled={!isValid || isPending}>
                {isPending ? t("CREATE_DMS_NEW_DIRECTORY.CREATING") : t("common:CREATE")}
              </Button>
            </DialogFooter>
          </form>
        </Form>
      </DialogContent>
    </Dialog>
  );
};
