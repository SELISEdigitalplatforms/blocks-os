import {
  Dialog,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from "@/components/ui-kits/dialog/dialog";
import { CAPTCHA_PROVIDERS, ICaptchaConfig } from "../../models/captcha";
import { ConfigureGeneralCaptchaFormField } from "./configure-general-captcha-from-field";
import { ConfigureBlockCaptchaFormField } from "./configure-block-captcha-form-field";
import { useSaveCaptcha } from "../../hooks/use-captcha-config";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import { captchaApiRulesCount } from "../../utils/api-rules-refusal";
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@/components/ui-kits/form/form";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import {
  buildConfigureCaptchaFormSchema,
  ConfigureCaptchaFormDefaultValue,
  ConfigureCaptchaFormValues,
} from "./utils";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { Button } from "@/components/ui-kits/button/button";
import { ReactNode, useState } from "react";
import { isBrokenLinkedSecretStatus } from "@/cross-modules/secrets/models/secret.model";
import { useT } from "@seliseblocks/genesis-os";
type ConfigureCaptchaModalProps = {
  configuration?: ICaptchaConfig | null;
  children: ReactNode;
};
export const ConfigureCaptchaModal = ({ configuration, children }: ConfigureCaptchaModalProps) => {
  const { t } = useT("os.idp.captcha");
  const [open, setOpen] = useState<boolean>(false);
  const isEditing = !!configuration;
  // Repair mode: the linked secret is archived or missing, so saving needs a new value, which
  // the server stores as a new secret and points this configuration at.
  const secretStatus = configuration?.secretStatus;
  const brokenStatus = isBrokenLinkedSecretStatus(secretStatus) ? secretStatus : null;
  const needsNewSecret = !!brokenStatus;
  const defaultValues: ConfigureCaptchaFormValues = configuration
    ? {
        provider: configuration.provider,
        captchaKey: configuration.captchaKey,
        captchaGenerator: configuration.captchaGenerator,
        // Never pre-filled with the real secret — the backend does not return it.
        captchaSecret: "",
      }
    : ConfigureCaptchaFormDefaultValue;
  const form = useForm({
    defaultValues,
    resolver: zodResolver(buildConfigureCaptchaFormSchema(isEditing, needsNewSecret)),
    mode: "onChange",
  });
  const {
    formState: { isDirty, isValid },
  } = form;
  const { mutateAsync, isPending } = useSaveCaptcha();
  const onSubmitHandler = async (values: ConfigureCaptchaFormValues) => {
    try {
      await mutateAsync({
        ...(configuration ? { id: configuration.id } : {}),
        isEnable: configuration ? configuration.isEnable : false,
        provider: values.provider,
        captchaKey: values.captchaKey,
        captchaGenerator: values.captchaGenerator,
        // Empty means "leave the existing secret untouched" — only send it when the caller
        // actually typed a new one.
        ...(values.captchaSecret ? { captchaSecret: values.captchaSecret } : {}),
      });
      showSuccessToast({
        description: configuration
          ? t("CONFIGURE_CAPTCHA_MODAL.UPDATED")
          : t("CONFIGURE_CAPTCHA_MODAL.ADDED"),
      });
      form.reset();
      setOpen(false);
    } catch (error) {
      // Refused because API Verification rules need captcha: the configuration stays as it was.
      const rules = captchaApiRulesCount(error);
      if (rules !== null) {
        showErrorToast({ errors: t("CAPTCHA_API_RULES.REQUIRED", { count: rules }) });
      } else if (isErrorWithErrors(error)) {
        showErrorToast({ errors: error.errors });
      }
    }
  };
  const ConfigureFormField = ConfigureGeneralCaptchaFormField;
  let submitLabel = t("common:SAVE");
  if (isPending) submitLabel = t("CONFIGURE_CAPTCHA_MODAL.SAVING");
  else if (configuration) submitLabel = t("CONFIGURE_CAPTCHA_MODAL.UPDATE_CHANGES");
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
            {configuration
              ? t("CONFIGURE_CAPTCHA_MODAL.TITLE_EDIT", {
                  provider: CAPTCHA_PROVIDERS[configuration.provider].label,
                })
              : t("CONFIGURE_CAPTCHA_MODAL.TITLE_ADD")}
          </DialogTitle>
        </DialogHeader>
        <div className="mt-2">
          <Form {...form}>
            <form className="flex flex-col gap-4" onSubmit={form.handleSubmit(onSubmitHandler)}>
              <FormField
                control={form.control}
                name="provider"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel>
                      {t("CONFIGURE_CAPTCHA_MODAL.PROVIDER")}{" "}
                      <span className="text-destructive">*</span>
                    </FormLabel>
                    <FormControl>
                      <Select onValueChange={field.onChange} value={field.value}>
                        <SelectTrigger className="border-default col-span-3 flex h-10 w-full items-center justify-between rounded-md border bg-background px-3 py-2 text-sm shadow-none placeholder:text-muted-foreground focus:outline-hidden focus:ring-2 focus:ring-ring focus:ring-offset-2">
                          <SelectValue
                            placeholder={t("CONFIGURE_CAPTCHA_MODAL.PROVIDER_PLACEHOLDER")}
                          />
                        </SelectTrigger>
                        <SelectContent>
                          {Object.values(CAPTCHA_PROVIDERS).map((item) => (
                            <SelectItem key={item.value} value={item.value}>
                              {item.label}
                            </SelectItem>
                          ))}
                        </SelectContent>
                      </Select>
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
              <ConfigureFormField form={form} isEditing={isEditing} brokenStatus={brokenStatus} />
              <ConfigureBlockCaptchaFormField form={form} />
              <DialogFooter className="mt-4">
                <DialogTrigger asChild>
                  <Button variant="outline" size="sm">
                    {t("common:CANCEL")}
                  </Button>
                </DialogTrigger>
                {/* In repair mode the button stays enabled so an empty submit can explain, inline,
                    that a new secret is required — rather than sitting disabled with no reason. */}
                <Button
                  size="sm"
                  disabled={isPending || (!needsNewSecret && (!isDirty || !isValid))}
                  type="submit"
                >
                  {submitLabel}
                </Button>
              </DialogFooter>
            </form>
          </Form>
        </div>
      </DialogContent>
    </Dialog>
  );
};
