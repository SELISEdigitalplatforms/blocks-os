import { Form, FormField } from "@/components/ui-kits/form/form";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import { SignupPermissionsSection } from "@blocks-idp/settings/components/signup-permissions-section";
import { SignupRolesSection } from "@blocks-idp/settings/components/signup-roles-section";
import { SettingsToggleCard } from "@blocks-idp/settings/components/settings-toggle-card";
import { useGetPermissions } from "@blocks-idp/iam/hooks/use-permission";
import { useGetRoles } from "@blocks-idp/iam/hooks/use-roles";
import {
  SettingsFormTabButtons,
  SettingsTabActions,
} from "@blocks-idp/settings/components/settings-tab-actions";
import { SETTINGS_FORM_LAYOUT } from "@blocks-idp/settings/constants/settings-form-layout";
import { useSaveSettingsSignUpSetting } from "@blocks-idp/settings/hooks/use-settings-config";
import { useSettingsTenantId } from "@blocks-idp/settings/hooks/use-settings-tenant-id";
import type { ISettingsSignupConfig } from "@blocks-idp/settings/models/settings.model";
import {
  applySignupDisabledOverrides,
  buildSignupSettingsSavePayload,
  isAnySignupEnabled,
  resolveSignupPermissions,
  resolveSignupRoles,
  toSignupPermissionResources,
  signupSettingsFormSchema,
  toSignupSettingsFormValues,
  type SignupSettingsFormValues,
} from "@blocks-idp/settings/utils/signup-settings-form";
import { useT } from "@seliseblocks/genesis-os";
import { zodResolver } from "@hookform/resolvers/zod";
import { useCallback, useMemo } from "react";
import { useForm, useFormState } from "react-hook-form";

type SignupSettingsFormProps = {
  config: ISettingsSignupConfig;
};

/**
 * react-hook-form merges useForm's `resetOptions` into every explicit `reset()` call, so the
 * `keepDirtyValues` we need for background refetches would otherwise make `reset()` retain the
 * edits it is meant to discard. Every deliberate reset has to opt out of it.
 */
const DISCARD_DIRTY_VALUES = { keepDirtyValues: false } as const;

export const SignupSettingsForm = ({ config }: SignupSettingsFormProps) => {
  const { t } = useT("os.idp.settings");
  const tenantId = useSettingsTenantId();
  const { mutateAsync, isPending } = useSaveSettingsSignUpSetting();

  const formValues = useMemo(() => toSignupSettingsFormValues(config), [config]);

  const form = useForm<SignupSettingsFormValues>({
    values: formValues,
    // Without this, a background refetch (window focus, cache invalidation) re-runs the
    // `values` sync, discarding unsaved edits and clearing isDirty — which disables Save.
    resetOptions: { keepDirtyValues: true },
    resolver: zodResolver(signupSettingsFormSchema),
  });

  const { isDirty } = useFormState({ control: form.control });
  const isEmailPasswordSignUpEnabled = form.watch("isEmailPasswordSignUpEnabled");
  const isEmailOtpSignUpEnabled = form.watch("isEmailOtpSignUpEnabled");
  // Default roles and permissions apply to every new user, however they signed up.
  const showAssignments = isAnySignupEnabled({
    isEmailPasswordSignUpEnabled,
    isEmailOtpSignUpEnabled,
  });
  const shouldLoadAssignments = showAssignments && Boolean(tenantId);

  const { data: rolesData } = useGetRoles(
    {
      page: 0,
      pageSize: 1000,
      sort: { property: "Name", isDescending: false },
      filter: { search: "" },
    },
    { enabled: shouldLoadAssignments },
  );

  const { data: permissionsData } = useGetPermissions(
    {
      projectKey: tenantId,
      page: 0,
      pageSize: 1000,
      search: "",
      isBuiltIn: "",
      roles: [],
      sort: { property: "Name", isDescending: false },
    },
    { enabled: shouldLoadAssignments },
  );
  const defaultRolesForNewUser = form.watch("defaultRolesForNewUser");
  const defaultPermissionsForNewUser = form.watch("defaultPermissionsForNewUser");

  const displayRoles = useMemo(
    () => resolveSignupRoles(defaultRolesForNewUser, rolesData?.data ?? []),
    [defaultRolesForNewUser, rolesData?.data],
  );

  const displayPermissions = useMemo(
    () => resolveSignupPermissions(defaultPermissionsForNewUser, permissionsData?.data ?? []),
    [defaultPermissionsForNewUser, permissionsData?.data],
  );

  const removedRoles = useMemo(
    () =>
      resolveSignupRoles(
        config.defaultRolesForNewUser.filter((slug) => !defaultRolesForNewUser.includes(slug)),
        rolesData?.data ?? [],
      ),
    [config.defaultRolesForNewUser, defaultRolesForNewUser, rolesData?.data],
  );

  // Saved values can be legacy names, current values resources, so both sides are normalized to
  // resources before comparing — otherwise every saved permission would look removed.
  const savedPermissionResources = useMemo(
    () =>
      toSignupPermissionResources(config.defaultPermissionsForNewUser, permissionsData?.data ?? []),
    [config.defaultPermissionsForNewUser, permissionsData?.data],
  );

  const removedPermissions = useMemo(() => {
    const selected = new Set(displayPermissions.map((permission) => permission.resource));

    return resolveSignupPermissions(
      savedPermissionResources.filter((resource) => !selected.has(resource)),
      permissionsData?.data ?? [],
    );
  }, [savedPermissionResources, displayPermissions, permissionsData?.data]);

  const handleReset = useCallback(() => {
    form.reset(toSignupSettingsFormValues(config), DISCARD_DIRTY_VALUES);
  }, [config, form]);

  const handleSignupSwitchChange = useCallback(
    (checked: boolean, onChange: (value: boolean) => void, otherSwitchOn: boolean) => {
      onChange(checked);

      // Role edits are discarded only once neither sign-up switch is on.
      if (checked || otherSwitchOn) return;

      const backendValues = toSignupSettingsFormValues(config);
      form.setValue("defaultRolesForNewUser", backendValues.defaultRolesForNewUser, {
        shouldDirty: true,
      });
      form.setValue("defaultPermissionsForNewUser", backendValues.defaultPermissionsForNewUser, {
        shouldDirty: true,
      });
    },
    [config, form],
  );

  const handleSubmit = useCallback(
    async (values: SignupSettingsFormValues) => {
      // Values untouched since load can still carry legacy names; every save persists resources.
      const normalized: SignupSettingsFormValues = {
        ...values,
        defaultPermissionsForNewUser: toSignupPermissionResources(
          values.defaultPermissionsForNewUser,
          permissionsData?.data ?? [],
        ),
      };

      try {
        const res = await mutateAsync(buildSignupSettingsSavePayload(normalized, config));
        if (!res.isSuccess) return showErrorToast({ errors: res.errors });
        form.reset(applySignupDisabledOverrides(normalized, config), DISCARD_DIRTY_VALUES);
        showSuccessToast({ description: t("SIGNUP_SETTINGS_FORM.UPDATED") });
      } catch (error) {
        if (isErrorWithErrors(error)) return showErrorToast({ errors: error.errors });
        showErrorToast({ errors: t("SIGNUP_SETTINGS_FORM.SOMETHING_WENT_WRONG") });
      }
    },
    [config, form, mutateAsync, permissionsData?.data, t],
  );

  const tabActions = useMemo(
    () => (
      <SettingsFormTabButtons
        onReset={handleReset}
        onSave={form.handleSubmit(handleSubmit)}
        resetDisabled={!isDirty || isPending}
        saveDisabled={!isDirty || isPending}
      />
    ),
    [form, handleReset, handleSubmit, isDirty, isPending],
  );

  return (
    <div className={SETTINGS_FORM_LAYOUT.formRoot}>
      <Form {...form}>
        <SettingsTabActions tabId="signup-settings">{tabActions}</SettingsTabActions>
        <form className={SETTINGS_FORM_LAYOUT.formStack} onSubmit={form.handleSubmit(handleSubmit)}>
          <FormField
            name="isEmailPasswordSignUpEnabled"
            control={form.control}
            render={({ field }) => (
              <SettingsToggleCard
                label={t("SIGNUP_SETTINGS_FORM.SIGN_UP_ENABLED")}
                description={t("SIGNUP_SETTINGS_FORM.SIGN_UP_ENABLED_DESCRIPTION")}
                checked={field.value}
                onCheckedChange={(checked) =>
                  handleSignupSwitchChange(checked, field.onChange, isEmailOtpSignUpEnabled)
                }
              />
            )}
          />

          <FormField
            name="isEmailOtpSignUpEnabled"
            control={form.control}
            render={({ field }) => (
              <div className="space-y-2">
                <SettingsToggleCard
                  label={t("SIGNUP_SETTINGS_FORM.EMAIL_CODE_SIGN_UP")}
                  description={t("SIGNUP_SETTINGS_FORM.EMAIL_CODE_SIGN_UP_DESCRIPTION")}
                  checked={field.value}
                  onCheckedChange={(checked) =>
                    handleSignupSwitchChange(checked, field.onChange, isEmailPasswordSignUpEnabled)
                  }
                />
                {field.value ? (
                  <p className={SETTINGS_FORM_LAYOUT.fieldDescription}>
                    {t("SIGNUP_SETTINGS_FORM.EMAIL_CODE_SIGN_UP_NOTE")}
                  </p>
                ) : null}
              </div>
            )}
          />

          {showAssignments ? (
            <div className="flex flex-col gap-6">
              <FormField
                name="defaultRolesForNewUser"
                control={form.control}
                render={({ field }) => (
                  <SignupRolesSection
                    roles={displayRoles}
                    removedRoles={removedRoles}
                    savedSlugs={config.defaultRolesForNewUser}
                    onChange={(roles) => field.onChange(roles.map((role) => role.slug))}
                  />
                )}
              />
              <FormField
                name="defaultPermissionsForNewUser"
                control={form.control}
                render={({ field }) => (
                  <SignupPermissionsSection
                    permissions={displayPermissions}
                    removedPermissions={removedPermissions}
                    savedResources={savedPermissionResources}
                    onChange={(permissions) =>
                      field.onChange(permissions.map((permission) => permission.resource))
                    }
                  />
                )}
              />
            </div>
          ) : null}
        </form>
      </Form>
    </div>
  );
};
