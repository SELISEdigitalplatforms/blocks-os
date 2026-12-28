import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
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
import { Button } from "@/components/ui-kits/button/button";
import { Input } from "@/components/ui-kits/input/input";
import { Switch } from "@/components/ui-kits/switch/switch";
import { Plus } from "lucide-react";
import { zodResolver } from "@hookform/resolvers/zod";
import { useEffect, useMemo, useState } from "react";
import { useProjectStore, useT } from "@seliseblocks/genesis-os";
import { useSaveAuthClient } from "@blocks-idp/authentication/hooks/use-auth-clients";
import { useForm, useWatch } from "react-hook-form";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import {
  IClientCredentialsConfig,
  ISaveClientCredentialPayload,
} from "@blocks-idp/authentication/models/auth.oidc.model";
import {
  buildCreateClientSchema,
  CreateClientModalFormDefaultValues,
  CreateClientModalFormValues,
} from "./utils";
import { isErrorWithErrors } from "@/lib/error";
import { SILENT_ACCESS_DENIED } from "@/lib/feature-access/access-denied";
import { useCan } from "@/lib/feature-access/feature-access-context";
import { ClientCredentialRolesSection } from "./client-credential-roles-section";
import { ClientCredentialPermissionsSection } from "./client-credential-permissions-section";
import { useGetOrganizationConfig } from "@blocks-idp/iam/hooks/use-organization";
import { OrganizationCombobox } from "@blocks-idp/iam/components/organization-combobox";
import { OneTimeSecret, OneTimeSecretDialog } from "../one-time-secret-dialog";

const MAX_PERMISSIONS = 10;

const getBackendErrorMap = (response: unknown) => {
  if (!response || typeof response !== "object") return undefined;

  const typedResponse = response as {
    errors?: unknown;
    error?: { errors?: unknown };
  };

  if (typedResponse.errors && typeof typedResponse.errors === "object") {
    return typedResponse.errors as Record<string, string | string[]>;
  }

  if (typedResponse.error?.errors && typeof typedResponse.error.errors === "object") {
    return typedResponse.error.errors as Record<string, string | string[]>;
  }

  return undefined;
};

type CreateClientCredentialProps = {
  editClient?: IClientCredentialsConfig | null;
  open?: boolean;
  onOpenChange?: (open: boolean) => void;
  hideTrigger?: boolean;
};

const submitLabelKey = (busy: boolean, flag?: boolean) => {
  if (busy) return flag ? "CREATE_CLIENT_CREDENTIAL.UPDATING" : "CREATE_CLIENT_CREDENTIAL.SAVING";
  return flag ? "CREATE_CLIENT_CREDENTIAL.UPDATE_CHANGES" : "common:ADD";
};

export const CreateClientCredential = ({
  editClient,
  open: controlledOpen,
  onOpenChange: controlledOnOpenChange,
  hideTrigger = false,
}: CreateClientCredentialProps) => {
  const { t } = useT("os.idp.client-credentials");
  const [internalOpen, setInternalOpen] = useState<boolean>(false);
  const [createdSecret, setCreatedSecret] = useState<OneTimeSecret | null>(null);
  const isControlled = controlledOpen !== undefined;
  const open = isControlled ? controlledOpen : internalOpen;
  const setOpen = (v: boolean) => {
    if (!isControlled) setInternalOpen(v);
    controlledOnOpenChange?.(v);
  };

  const tenantId = useProjectStore().selectedProject?.tenantId || "";
  const isEdit = Boolean(editClient);

  const { mutateAsync: saveServiceClient, isPending } = useSaveAuthClient({
    projectKey: tenantId,
  });

  // The page mounts this form for every visitor, so only a member who can save it asks. Client
  // Credentials access alone may not include the organization settings: the form then says so.
  const canManage = useCan()("client-credentials", "manage");
  const {
    data: organizationConfig,
    isLoading: isConfigLoading,
    isError: isConfigError,
  } = useGetOrganizationConfig(tenantId, { enabled: canManage, meta: SILENT_ACCESS_DENIED });
  const isMultiOrgEnabled = organizationConfig?.isMultiOrgEnabled ?? false;
  const isOrganizationUnknown = isConfigError && !organizationConfig && !isEdit;

  // The organization is fixed when the credential is created: it becomes the organization_id
  // claim on every token the client_credentials grant later mints, and the token endpoint
  // authenticates a client id and secret with no caller context that could re-scope it.
  const showOrganizationPicker = isMultiOrgEnabled && !isEdit;

  const schema = useMemo(
    () => buildCreateClientSchema(isMultiOrgEnabled, isEdit, t),
    [isMultiOrgEnabled, isEdit, t],
  );
  const form = useForm<CreateClientModalFormValues>({
    resolver: zodResolver(schema),
    defaultValues: CreateClientModalFormDefaultValues,
    mode: "onChange",
  });
  const {
    formState: { isDirty },
    reset,
  } = form;

  // Errors appear only on fields the user has touched, as in the OIDC dialog. Submit readiness
  // is read from the values instead of `formState.isValid`, which `reset` leaves stale; forcing
  // it with `trigger()` would paint every empty required field red the moment the dialog opens.
  const values = useWatch({ control: form.control });
  const isValid = schema.safeParse(values).success;

  useEffect(() => {
    if (!open) return;
    if (editClient) {
      reset({
        itemId: editClient.itemId,
        clientNameService: editClient.name,
        accessTokenValidForNumberMinutes: editClient.accessTokenValidForNumberMinutes,
        isActive: editClient.isActive,
        organizationId: editClient.organizationId ?? "",
        roles: editClient.roles ?? [],
        permissions: editClient.permissions ?? [],
      });
    } else {
      reset(CreateClientModalFormDefaultValues);
    }
  }, [editClient, open, reset]);

  const handleDialogOpenChange = (isOpen: boolean) => {
    if (!isOpen) {
      reset();
    }
    setOpen(isOpen);
  };

  const onSubmit = async (data: CreateClientModalFormValues) => {
    try {
      const payload: ISaveClientCredentialPayload = {
        itemId: data.itemId ?? null,
        name: data.clientNameService,
        isActive: data.isActive,
        accessTokenValidForNumberMinutes: data.accessTokenValidForNumberMinutes,
        roles: data.roles,
        permissions: data.permissions,
        projectKey: tenantId,
        // Omitted on edit and when multi-org is off. The server ignores it in both cases;
        // sending it anyway would suggest the update re-scopes the credential, which it does not.
        ...(showOrganizationPicker && data.organizationId
          ? { organizationId: data.organizationId }
          : {}),
      };
      const res = await saveServiceClient(payload);
      if (!res?.isSuccess) {
        const apiErrors = getBackendErrorMap(res);
        return showErrorToast({
          errors: apiErrors ?? t("CREATE_CLIENT_CREDENTIAL.SAVE_FAILED"),
        });
      }
      showSuccessToast({
        description: isEdit
          ? t("CREATE_CLIENT_CREDENTIAL.UPDATED_SUCCESS")
          : t("CREATE_CLIENT_CREDENTIAL.CREATED_SUCCESS"),
      });
      // Create is the only time the API returns the secret; the list never does.
      if (!isEdit && res.clientSecret) {
        setCreatedSecret({
          label: data.clientNameService,
          clientId: res.itemId,
          clientSecret: res.clientSecret,
          reason: "created",
        });
      }
      reset();
      setOpen(false);
    } catch (error) {
      if (isErrorWithErrors(error)) return showErrorToast({ errors: error.errors });
      return showErrorToast({ errors: t("CREATE_CLIENT_CREDENTIAL.ERROR_GENERIC") });
    }
  };

  return (
    <Dialog open={open} onOpenChange={handleDialogOpenChange}>
      {/* Its own dialog: it stays open after this form closes. */}
      <OneTimeSecretDialog secret={createdSecret} onClose={() => setCreatedSecret(null)} />
      {!hideTrigger && (
        <DialogTrigger asChild>
          <Button size="sm">
            <Plus className="h-5 w-5" />
            <span className="sr-only sm:not-sr-only sm:ml-2.5 sm:text-sm sm:whitespace-nowrap">
              {isEdit ? t("CREATE_CLIENT_CREDENTIAL.EDIT_TITLE") : t("common:ADD")}
            </span>
          </Button>
        </DialogTrigger>
      )}
      <DialogContent className="max-w-2xl flex max-h-[85vh] flex-col gap-0 overflow-hidden p-0">
        <DialogHeader className="shrink-0 px-6 pb-4 pt-6 pr-12">
          <DialogTitle>
            {isEdit
              ? t("CREATE_CLIENT_CREDENTIAL.EDIT_TITLE")
              : t("CREATE_CLIENT_CREDENTIAL.ADD_TITLE")}
          </DialogTitle>
          <DialogDescription>
            {isEdit
              ? t("CREATE_CLIENT_CREDENTIAL.EDIT_DESCRIPTION")
              : t("CREATE_CLIENT_CREDENTIAL.ADD_DESCRIPTION")}
          </DialogDescription>
        </DialogHeader>
        <Form {...form}>
          <form
            onSubmit={form.handleSubmit(onSubmit)}
            className="flex min-h-0 w-full min-w-0 flex-1 flex-col"
          >
            <div className="min-h-0 w-full min-w-0 flex-1 space-y-8 overflow-y-auto px-6 py-4">
              <section className="space-y-4">
                <FormField
                  control={form.control}
                  name="clientNameService"
                  render={({ field }) => (
                    <FormItem>
                      <FormLabel>
                        {t("CREATE_CLIENT_CREDENTIAL.CLIENT_NAME")}{" "}
                        <span className="text-destructive">*</span>
                      </FormLabel>
                      <FormControl>
                        <Input
                          placeholder={t("CREATE_CLIENT_CREDENTIAL.CLIENT_NAME_PLACEHOLDER")}
                          {...field}
                        />
                      </FormControl>
                      <FormMessage />
                    </FormItem>
                  )}
                />
                <FormField
                  control={form.control}
                  name="accessTokenValidForNumberMinutes"
                  render={({ field }) => (
                    <FormItem>
                      <FormLabel>
                        {t("CREATE_CLIENT_CREDENTIAL.LIFETIME_LABEL")}{" "}
                        <span className="text-xs font-normal text-muted-foreground">(5–120)</span>
                      </FormLabel>
                      <FormControl>
                        <Input
                          type="number"
                          inputMode="numeric"
                          autoComplete="off"
                          min={5}
                          max={120}
                          step={1}
                          placeholder="15"
                          aria-label={t("CREATE_CLIENT_CREDENTIAL.LIFETIME_ARIA")}
                          value={
                            !Number.isFinite(field.value) || field.value === 0
                              ? ""
                              : String(field.value)
                          }
                          onChange={(e) => {
                            const raw = e.target.value.trim();
                            if (raw !== "" && !/^\d+$/.test(raw)) return;
                            const parsed = raw === "" ? 0 : Number(raw);
                            const clamped = parsed === 0 ? 0 : Math.min(120, Math.max(5, parsed));
                            field.onChange(clamped);
                            void form.trigger("accessTokenValidForNumberMinutes");
                          }}
                          onBlur={field.onBlur}
                          name={field.name}
                        />
                      </FormControl>
                      <FormMessage />
                    </FormItem>
                  )}
                />
                {showOrganizationPicker && !isConfigLoading && (
                  <FormField
                    control={form.control}
                    name="organizationId"
                    render={({ field }) => (
                      <FormItem>
                        <FormLabel>
                          {t("CREATE_CLIENT_CREDENTIAL.ORGANIZATION")}{" "}
                          <span className="text-destructive">*</span>
                        </FormLabel>
                        <OrganizationCombobox
                          projectKey={tenantId}
                          value={field.value ?? ""}
                          onValueChange={(organizationId) =>
                            form.setValue("organizationId", organizationId, {
                              shouldValidate: true,
                              shouldDirty: true,
                            })
                          }
                        />
                        <p className="text-xs text-muted-foreground">
                          {t("CREATE_CLIENT_CREDENTIAL.ORGANIZATION_HINT")}
                        </p>
                        <FormMessage />
                      </FormItem>
                    )}
                  />
                )}
                {isOrganizationUnknown && (
                  <p className="text-xs text-muted-foreground" role="note">
                    {t("CREATE_CLIENT_CREDENTIAL.ORGANIZATION_UNKNOWN")}
                  </p>
                )}
                <FormField
                  control={form.control}
                  name="isActive"
                  render={({ field }) => (
                    <FormItem>
                      <div className="flex items-center justify-between rounded-sm border p-3">
                        <div className="space-y-0.5">
                          <FormLabel className="text-sm">{t("common:STATUS")}</FormLabel>
                          <p className="text-xs text-muted-foreground">
                            {t("CREATE_CLIENT_CREDENTIAL.STATUS_HINT")}
                          </p>
                        </div>
                        <FormControl>
                          <Switch
                            size="md"
                            checked={Boolean(field.value)}
                            onCheckedChange={field.onChange}
                          />
                        </FormControl>
                      </div>
                    </FormItem>
                  )}
                />
              </section>

              <FormField
                control={form.control}
                name="roles"
                render={({ field }) => (
                  <FormItem>
                    <FormControl>
                      <ClientCredentialRolesSection
                        selectedSlugs={field.value ?? []}
                        onChange={(slugs) => field.onChange(slugs)}
                      />
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />

              <FormField
                control={form.control}
                name="permissions"
                render={({ field }) => (
                  <FormItem>
                    <FormControl>
                      <ClientCredentialPermissionsSection
                        selectedResources={field.value ?? []}
                        onChange={(resources) => field.onChange(resources)}
                        maxPermissions={MAX_PERMISSIONS}
                      />
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
            </div>
            <DialogFooter className="shrink-0 px-6 py-4">
              <DialogClose asChild>
                <Button type="button" variant="outline">
                  {t("common:CANCEL")}
                </Button>
              </DialogClose>
              <Button disabled={isPending || isConfigLoading || !isDirty || !isValid} type="submit">
                {t(submitLabelKey(isPending, isEdit))}
              </Button>
            </DialogFooter>
          </form>
        </Form>
      </DialogContent>
    </Dialog>
  );
};
