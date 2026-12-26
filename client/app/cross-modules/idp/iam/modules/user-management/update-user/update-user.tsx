import { Button } from "@/components/ui-kits/button/button";
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from "@/components/ui-kits/dialog/dialog";
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@/components/ui-kits/form/form";
import { Input } from "@/components/ui-kits/input/input";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import { useGetUserById, useUpdateUser } from "@blocks-idp/iam/hooks/use-user";
import { DisabledReason } from "@blocks-idp/iam/components/disabled-reason";
import { useUserManageability } from "@blocks-idp/iam/hooks/use-user-manageability";
import { getCannotManageUserTooltip } from "@blocks-idp/iam/utils/grant-scope";
import { zodResolver } from "@hookform/resolvers/zod";
import { Pen } from "lucide-react";
import { useState } from "react";
import { useForm } from "react-hook-form";
import { z } from "zod";
import { useT } from "@seliseblocks/genesis-os";
import {
  buildUpdateUserFormSchema,
  inviteUserFormDefaultValue,
  type inviteUserFormSchema,
} from "./utils";
import { useCan } from "@/lib/feature-access/feature-access-context";

type UpdateUserProps = {
  id: string;
  projectKey: string;
  iconOnly?: boolean;
};

export const UpdateUser = ({ id, projectKey, iconOnly = false }: UpdateUserProps) => {
  const { t } = useT("os.idp.users");
  const [open, setOpen] = useState<boolean>(false);
  const { data: userData, isLoading, isFetching } = useGetUserById({ id, projectKey });
  const { isPending, mutateAsync } = useUpdateUser({ id, projectKey });

  const { canManage } = useUserManageability();
  const isBlocked = !canManage(userData?.data);
  // Editing a person's profile needs `users::edit` (SPEC37 H13).
  const canEdit = useCan()("users", "edit");

  const form = useForm({
    defaultValues: inviteUserFormDefaultValue,
    resolver: zodResolver(buildUpdateUserFormSchema()),
  });

  const {
    formState: { isDirty },
  } = form;
  const onSubmitHandler = async (values: z.infer<typeof inviteUserFormSchema>) => {
    try {
      // Only the explicitly edited fields should travel in the PATCH body.
      // Spreading `userData.data` (the full record) and reusing every value
      // defeats the server's partial-update semantics and overwrites state
      // the form never touches (active, MFA flags, roles, etc.).
      const res = await mutateAsync({
        itemId: id,
        firstName: values.firstName,
        lastName: values.lastName,
      });
      if (!res.isSuccess) return showErrorToast({ errors: res.errors });
      showSuccessToast({ description: t("UPDATE_USER.USER_UPDATED") });
      form.reset();
      setOpen(false);
    } catch (error) {
      if (isErrorWithErrors(error)) return showErrorToast({ errors: error.errors });
      showErrorToast({ errors: t("UPDATE_USER.SOMETHING_WENT_WRONG") });
    }
  };

  if (!canEdit) return null;

  if (isBlocked) {
    return (
      <DisabledReason reason={getCannotManageUserTooltip()}>
        <Button
          variant="ghost"
          size="icon"
          aria-label={t("UPDATE_USER.EDIT_USER_LABEL")}
          disabled
          className="h-7 w-7 shrink-0 rounded-full"
        >
          <Pen className="h-3.5 w-3.5" />
        </Button>
      </DisabledReason>
    );
  }

  return (
    <Dialog
      open={open}
      onOpenChange={(value) => {
        if (userData?.data) {
          form.reset({
            firstName: userData.data.firstName || "",
            lastName: userData.data.lastName || "",
          });
        } else {
          form.reset(inviteUserFormDefaultValue);
        }
        setOpen(value);
      }}
    >
      <DialogTrigger asChild>
        {iconOnly ? (
          <Button
            variant="ghost"
            size="icon"
            aria-label={t("UPDATE_USER.EDIT_USER_LABEL")}
            className="h-7 w-7 shrink-0 rounded-full text-muted-foreground hover:bg-muted hover:text-foreground"
          >
            <Pen className="h-3.5 w-3.5" />
          </Button>
        ) : (
          <Button variant="outline" size="sm" className="gap-2">
            <Pen className="h-4 w-4" />
            <span className="sr-only sm:not-sr-only">{t("UPDATE_USER.EDIT_USER")}</span>
          </Button>
        )}
      </DialogTrigger>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{t("UPDATE_USER.EDIT_USER")}</DialogTitle>
        </DialogHeader>
        <Form {...form}>
          <form onSubmit={form.handleSubmit(onSubmitHandler)}>
            <div className="flex flex-col gap-4">
              <FormField
                control={form.control}
                name="firstName"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel>{t("UPDATE_USER.FIRST_NAME")}</FormLabel>
                    <FormControl>
                      <Input placeholder={t("UPDATE_USER.FIRST_NAME_PLACEHOLDER")} {...field} />
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
              <FormField
                control={form.control}
                name="lastName"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel>{t("UPDATE_USER.LAST_NAME")}</FormLabel>
                    <FormControl>
                      <Input placeholder={t("UPDATE_USER.LAST_NAME_PLACEHOLDER")} {...field} />
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
            </div>
            <DialogFooter className="mt-6">
              <DialogClose asChild>
                <Button variant="secondary" disabled={isPending}>
                  {t("common:CANCEL")}
                </Button>
              </DialogClose>
              <Button disabled={isPending || isLoading || isFetching || !isDirty}>
                {t("common:SAVE")}
              </Button>
            </DialogFooter>
          </form>
        </Form>
      </DialogContent>
    </Dialog>
  );
};
