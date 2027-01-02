import { ReactNode, useState } from "react";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { useT } from "@seliseblocks/genesis-os";
import {
  Dialog,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from "@/components/ui-kits/dialog/dialog";
import {
  Form,
  FormControl,
  FormDescription,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@/components/ui-kits/form/form";
import { Input } from "@/components/ui-kits/input/input";
import { Button } from "@/components/ui-kits/button/button";
import { Banner } from "@/components/ui-kits/banner/banner";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import { isBrokenLinkedSecretStatus } from "@/cross-modules/secrets/models/secret.model";
import { LINKED_SECRET_REPAIR_NOTICE } from "@/cross-modules/secrets/components/linked-secret-status/linked-secret-status";
import { useSaveCaptchaV3Config } from "../../hooks/use-captcha-v3";
import type { ICaptchaV3Config } from "../../models/captcha-v3";
import { recaptchaV3RefusalMessage } from "../../utils/recaptcha-v3-refusal";
import {
  buildRecaptchaV3FormSchema,
  recaptchaV3FormDefaults,
  type RecaptchaV3FormValues,
} from "./recaptcha-v3-form";

type ConfigureRecaptchaV3ModalProps = {
  /** The saved settings to edit; null or undefined sets v3 up for the first time. */
  settings?: ICaptchaV3Config | null;
  /** The trigger, inside a `DialogTrigger`. */
  children: ReactNode;
};

/**
 * Sets up or edits the reCAPTCHA v3 settings (spec §4.4). The first save leaves v3 off; an edit
 * keeps the switch as it is. The secret field never shows a value. A refused or failed save keeps
 * the dialog open with its input and says why in a toast.
 */
export const ConfigureRecaptchaV3Modal = ({
  settings,
  children,
}: ConfigureRecaptchaV3ModalProps) => {
  const { t } = useT("os.idp.captcha");
  const [open, setOpen] = useState(false);
  const isEditing = !!settings;
  const brokenStatus = isBrokenLinkedSecretStatus(settings?.secretStatus)
    ? settings?.secretStatus
    : null;
  const needsNewSecret = !!brokenStatus;
  const secretRequired = !isEditing || !settings?.secretId;
  const defaultValues = recaptchaV3FormDefaults(settings);
  const form = useForm<RecaptchaV3FormValues>({
    defaultValues,
    resolver: zodResolver(buildRecaptchaV3FormSchema(secretRequired, needsNewSecret)),
    mode: "onChange",
  });
  const {
    formState: { isDirty, isValid },
  } = form;
  const { mutateAsync, isPending } = useSaveCaptchaV3Config();

  const onSubmit = async (values: RecaptchaV3FormValues) => {
    try {
      await mutateAsync({
        isEnable: settings?.isEnable ?? false,
        captchaKey: values.captchaKey.trim(),
        threshold: Number(values.threshold),
        // Empty keeps the stored secret: only a typed value is sent.
        ...(values.captchaSecret ? { captchaSecret: values.captchaSecret } : {}),
      });
      showSuccessToast({ description: t("RECAPTCHA_V3_MODAL.SAVED") });
      setOpen(false);
    } catch (error) {
      const message = recaptchaV3RefusalMessage(error);
      if (message) showErrorToast({ errors: message });
      else if (isErrorWithErrors(error)) showErrorToast({ errors: error.errors });
    }
  };

  let placeholder = t("CONFIGURE_GENERAL_CAPTCHA_FORM_FIELD.PLACEHOLDER_SECRET");
  if (needsNewSecret)
    placeholder = t("CONFIGURE_GENERAL_CAPTCHA_FORM_FIELD.PLACEHOLDER_NEW_SECRET");
  else if (!secretRequired)
    placeholder = t("CONFIGURE_GENERAL_CAPTCHA_FORM_FIELD.PLACEHOLDER_KEEP_SECRET");

  let submitLabel = t("common:SAVE");
  if (isPending) submitLabel = t("CONFIGURE_CAPTCHA_MODAL.SAVING");
  else if (isEditing) submitLabel = t("CONFIGURE_CAPTCHA_MODAL.UPDATE_CHANGES");

  return (
    <Dialog
      open={open}
      onOpenChange={(value) => {
        form.reset(defaultValues);
        setOpen(value);
      }}
    >
      {children}
      <DialogContent aria-describedby={undefined}>
        <DialogHeader>
          <DialogTitle>
            {isEditing ? t("RECAPTCHA_V3_MODAL.TITLE_EDIT") : t("RECAPTCHA_V3_MODAL.TITLE_SET_UP")}
          </DialogTitle>
        </DialogHeader>
        <Form {...form}>
          <form className="mt-2 flex flex-col gap-4" onSubmit={form.handleSubmit(onSubmit)}>
            <FormField
              name="captchaKey"
              control={form.control}
              render={({ field }) => (
                <FormItem>
                  <FormLabel>
                    {t("CONFIGURE_GENERAL_CAPTCHA_FORM_FIELD.SITE_KEY")}{" "}
                    <span className="text-destructive">*</span>
                  </FormLabel>
                  <FormControl>
                    <Input
                      placeholder={t("CONFIGURE_GENERAL_CAPTCHA_FORM_FIELD.PLACEHOLDER_SITE_KEY")}
                      {...field}
                    />
                  </FormControl>
                  <FormMessage />
                </FormItem>
              )}
            />
            {brokenStatus && (
              <Banner variant="warning" compact className="mb-0">
                {LINKED_SECRET_REPAIR_NOTICE[brokenStatus]}
              </Banner>
            )}
            <FormField
              name="captchaSecret"
              control={form.control}
              render={({ field }) => (
                <FormItem>
                  <FormLabel>
                    {t("CONFIGURE_GENERAL_CAPTCHA_FORM_FIELD.SECRET_KEY")}{" "}
                    {(secretRequired || needsNewSecret) && (
                      <span className="text-destructive">*</span>
                    )}
                  </FormLabel>
                  <FormControl>
                    <Input
                      type="password"
                      autoComplete="off"
                      placeholder={placeholder}
                      {...field}
                    />
                  </FormControl>
                  <FormMessage />
                </FormItem>
              )}
            />
            <FormField
              name="threshold"
              control={form.control}
              render={({ field }) => (
                <FormItem>
                  <FormLabel>
                    {t("RECAPTCHA_V3.THRESHOLD")} <span className="text-destructive">*</span>
                  </FormLabel>
                  <FormControl>
                    <Input
                      type="number"
                      inputMode="decimal"
                      min={0}
                      max={1}
                      step={0.1}
                      {...field}
                    />
                  </FormControl>
                  <FormDescription>{t("RECAPTCHA_V3_MODAL.THRESHOLD_HELP")}</FormDescription>
                  <FormMessage />
                </FormItem>
              )}
            />
            <DialogFooter className="mt-4">
              <DialogTrigger asChild>
                <Button type="button" variant="outline" size="sm">
                  {t("common:CANCEL")}
                </Button>
              </DialogTrigger>
              {/* In repair mode the button stays enabled, so an empty submit explains at the field
                  that a new secret is required, as on today's cards. */}
              <Button
                size="sm"
                type="submit"
                disabled={isPending || (!needsNewSecret && (!isDirty || !isValid))}
              >
                {submitLabel}
              </Button>
            </DialogFooter>
          </form>
        </Form>
      </DialogContent>
    </Dialog>
  );
};
