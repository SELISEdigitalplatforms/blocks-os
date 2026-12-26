"use client";

import { useEffect, useState } from "react";
import {
  AlertTriangle,
  BarChart3,
  CalendarDays,
  Database,
  Loader2,
  Server,
  Settings2,
} from "lucide-react";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { useProjectStore, useT, tStatic } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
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
import { RadioGroup, RadioGroupItem } from "@/components/ui-kits/radio-group/radio-group";
import { Switch } from "@/components/ui-kits/switch/switch";
import { cn } from "@/lib/utils";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import {
  useAtomicBatchAvailability,
  useGetDataGatewayConfiguration,
  useSaveDataGatewayConfiguration,
} from "@/cross-modules/data-gateway/hooks/use-data-gateway-configuration";
import { IDataGatewayConfigurationSavePayload } from "@/cross-modules/data-gateway/models/data-gateway.model";
import {
  DEFAULT_DATA_SOURCE_VALUE,
  canOmitConnectionString,
  dataGatewayConfigurationFormDefaultValue,
  createDataGatewayConfigurationFormSchema,
  isCustomConnection,
  toConnectionStringPayload,
  toDataGatewayConfigurationFormValues,
} from "./utils";
import { AtomicBatchAvailabilityLine } from "./atomic-batch-availability-line";
import { useCan } from "@/lib/feature-access/feature-access-context";

const I18N_MODULE = "os.data-gateway";

const formatAnalyticsDate = (value: string | null | undefined) => {
  if (!value) return null;
  const date = new Date(value);
  if (Number.isNaN(date.getTime()))
    return tStatic(I18N_MODULE, "DATA_GATEWAY_CONTENTS.INVALID_DATE");
  return new Intl.DateTimeFormat(undefined, {
    dateStyle: "medium",
    timeStyle: "short",
  }).format(date);
};

export function DataGatewayContents() {
  const { t } = useT(I18N_MODULE);
  // Saving the gateway's configuration needs `data-gateway::edit` (SPEC37 H13).
  const canEdit = useCan()("data-gateway", "edit");
  const projectKey = useProjectStore().selectedProject?.tenantId || "";
  const { data: configuration, isLoading } = useGetDataGatewayConfiguration();
  const { isPending: isSavePending, mutateAsync: saveConfiguration } =
    useSaveDataGatewayConfiguration();

  const [selectedSource, setSelectedSource] = useState<"blocks" | "others">("blocks");
  const [isConfirmDialogOpen, setIsConfirmDialogOpen] = useState(false);
  const atomicBatch = useAtomicBatchAvailability();

  const form = useForm({
    defaultValues: dataGatewayConfigurationFormDefaultValue,
    resolver: zodResolver(createDataGatewayConfigurationFormSchema()),
  });

  useEffect(() => {
    if (!isLoading) {
      setSelectedSource(isCustomConnection(configuration) ? "others" : "blocks");
      form.reset(toDataGatewayConfigurationFormValues(configuration));
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isLoading, configuration]);

  const handleSave = () => setIsConfirmDialogOpen(true);

  const handleConfirmSave = async () => {
    // A new save hides the last answer; a successful "My data sources" save asks again.
    atomicBatch.clear();
    try {
      const formData = form.getValues();
      // Empty on a saved Custom config = omit the string (keep the stored secret); never "".
      const connectionString = toConnectionStringPayload(
        selectedSource,
        formData.connectionString,
        configuration,
      );
      const mutableSettings = {
        ...(connectionString === undefined ? {} : { connectionString }),
        databaseName:
          selectedSource === "others" ? formData.databaseName : DEFAULT_DATA_SOURCE_VALUE,
        isCollectionNameEditable: formData.isCollectionNameEditable,
        collectionNamePattern: formData.collectionNamePattern,
        enableAnalytics: formData.enableAnalytics,
      };
      const payload: IDataGatewayConfigurationSavePayload = configuration
        ? { ...mutableSettings, itemId: configuration.itemId, updateRequest: true }
        : { ...mutableSettings, projectKey, updateRequest: false };

      const res = await saveConfiguration(payload);

      if (res.isSuccess) {
        showSuccessToast({
          description: configuration
            ? t("DATA_GATEWAY_CONTENTS.CONFIGURATION_UPDATED_SUCCESSFULLY")
            : t("DATA_GATEWAY_CONTENTS.CONFIGURATION_CREATED_SUCCESSFULLY"),
        });
        // Not awaited: the check never delays, blocks or undoes the save.
        if (selectedSource === "others") atomicBatch.check();
      } else {
        showErrorToast({ errors: res.errors });
      }
      setIsConfirmDialogOpen(false);
    } catch (error) {
      if (isErrorWithErrors(error)) {
        showErrorToast({ errors: error.errors });
      } else {
        showErrorToast({ errors: t("DATA_GATEWAY_CONTENTS.AN_UNEXPECTED_ERROR_OCCURRED") });
      }
      setIsConfirmDialogOpen(false);
    }
  };

  const isFormValid =
    selectedSource === "blocks" ||
    (form.formState.isValid &&
      (canOmitConnectionString(selectedSource, configuration) ||
        !!form.watch("connectionString").trim()) &&
      !!form.watch("databaseName"));

  if (isLoading) {
    return (
      <div className="flex h-64 items-center justify-center">
        <Loader2 className="h-6 w-6 animate-spin text-muted-foreground/40" />
      </div>
    );
  }

  return (
    <>
      <div className="flex flex-col gap-4">
        <Form {...form}>
          <form className="flex flex-col gap-4">
            {/* Data Source Section */}
            <div className="relative overflow-hidden rounded-sm border border-border/40 bg-card">
              <div className="pointer-events-none absolute inset-0 bg-[radial-gradient(ellipse_at_top_right,rgba(99,102,241,0.04),transparent_60%)]" />
              <div className="relative border-b border-border/40 px-6 py-4">
                <div className="flex items-center gap-2.5">
                  <div className="flex h-8 w-8 items-center justify-center rounded-lg bg-indigo-500/10 ring-1 ring-indigo-500/20">
                    <Database className="h-4 w-4 text-indigo-400" />
                  </div>
                  <div>
                    <h2 className="text-sm font-semibold text-foreground">
                      {t("DATA_GATEWAY_CONTENTS.DATA_SOURCE")}
                    </h2>
                    <p className="text-xs text-muted-foreground/60">
                      {t("DATA_GATEWAY_CONTENTS.SELECT_WHERE_YOUR_DATA_WILL")}
                    </p>
                  </div>
                </div>
              </div>

              <div className="relative px-6 py-5">
                <RadioGroup
                  value={selectedSource}
                  onValueChange={(v) => {
                    setSelectedSource(v as "blocks" | "others");
                    atomicBatch.clear();
                  }}
                  className="flex flex-col gap-3"
                >
                  <label
                    htmlFor="blocks"
                    className={cn(
                      "flex cursor-pointer items-center gap-4 rounded-sm border p-4 transition-all duration-150",
                      selectedSource === "blocks"
                        ? "border-primary/30 bg-primary/5 shadow-[0_0_0_1px_rgba(99,102,241,0.15)]"
                        : "border-border/30 hover:border-border/50 hover:bg-muted/10",
                    )}
                  >
                    <RadioGroupItem id="blocks" value="blocks" className="mt-0" />
                    <div
                      className={cn(
                        "flex h-9 w-9 items-center justify-center rounded-lg ring-1 transition-colors",
                        selectedSource === "blocks"
                          ? "bg-indigo-500/10 ring-indigo-500/20"
                          : "bg-muted/30 ring-border/20",
                      )}
                    >
                      <Database
                        className={cn(
                          "h-4 w-4 transition-colors",
                          selectedSource === "blocks"
                            ? "text-indigo-400"
                            : "text-muted-foreground/40",
                        )}
                      />
                    </div>
                    <div>
                      <p className="text-sm font-medium text-foreground">
                        {t("DATA_GATEWAY_CONTENTS.BLOCKS_DATABASE")}
                      </p>
                      <p className="text-xs text-muted-foreground/60">
                        {t("DATA_GATEWAY_CONTENTS.USE_THE_MANAGED_DATABASE_PROVIDED")}
                      </p>
                    </div>
                  </label>

                  <label
                    htmlFor="others"
                    className={cn(
                      "flex cursor-pointer items-center gap-4 rounded-sm border p-4 transition-all duration-150",
                      selectedSource === "others"
                        ? "border-primary/30 bg-primary/5 shadow-[0_0_0_1px_rgba(99,102,241,0.15)]"
                        : "border-border/30 hover:border-border/50 hover:bg-muted/10",
                    )}
                  >
                    <RadioGroupItem id="others" value="others" className="mt-0" />
                    <div
                      className={cn(
                        "flex h-9 w-9 items-center justify-center rounded-lg ring-1 transition-colors",
                        selectedSource === "others"
                          ? "bg-indigo-500/10 ring-indigo-500/20"
                          : "bg-muted/30 ring-border/20",
                      )}
                    >
                      <Server
                        className={cn(
                          "h-4 w-4 transition-colors",
                          selectedSource === "others"
                            ? "text-indigo-400"
                            : "text-muted-foreground/40",
                        )}
                      />
                    </div>
                    <div>
                      <p className="text-sm font-medium text-foreground">
                        {t("DATA_GATEWAY_CONTENTS.MY_DATA_SOURCES")}
                      </p>
                      <p className="text-xs text-muted-foreground/60">
                        {t("DATA_GATEWAY_CONTENTS.CONNECT_YOUR_OWN_DATABASE_WITH")}
                      </p>
                    </div>
                  </label>
                </RadioGroup>

                {selectedSource === "others" && (
                  <div className="mt-4 flex flex-col gap-4 border-t border-border/40 pt-5">
                    <FormField
                      control={form.control}
                      name="connectionString"
                      render={({ field }) => (
                        <FormItem>
                          <FormLabel className="text-xs font-medium uppercase tracking-widest text-muted-foreground/50">
                            {t("DATA_GATEWAY_CONTENTS.CONNECTION_STRING")}
                          </FormLabel>
                          <FormControl>
                            <Input
                              type="password"
                              autoComplete="off"
                              placeholder={t(
                                "DATA_GATEWAY_CONTENTS.MONGODB_USERNAME_PASSWORD_HOST",
                              )}
                              className="border-border/40 bg-muted/10 focus-visible:border-primary/40 focus-visible:ring-primary/20"
                              {...field}
                              disabled={isSavePending}
                            />
                          </FormControl>
                          {isCustomConnection(configuration) && (
                            <FormDescription className="text-xs text-muted-foreground/50">
                              {t("DATA_GATEWAY_CONTENTS.SAVED_ENTER_A_NEW_VALUE")}
                            </FormDescription>
                          )}
                          <FormMessage />
                        </FormItem>
                      )}
                    />
                    <FormField
                      control={form.control}
                      name="databaseName"
                      rules={{
                        required: tStatic(
                          I18N_MODULE,
                          "DATA_GATEWAY_CONTENTS.DATABASE_NAME_IS_REQUIRED",
                        ),
                      }}
                      render={({ field }) => (
                        <FormItem>
                          <FormLabel className="text-xs font-medium uppercase tracking-widest text-muted-foreground/50">
                            {t("DATA_GATEWAY_CONTENTS.DATABASE_NAME")}
                          </FormLabel>
                          <FormControl>
                            <Input
                              placeholder={t("DATA_GATEWAY_CONTENTS.MY_DATABASE")}
                              className="border-border/40 bg-muted/10 focus-visible:border-primary/40 focus-visible:ring-primary/20"
                              {...field}
                              disabled={isSavePending}
                            />
                          </FormControl>
                          <FormMessage />
                        </FormItem>
                      )}
                    />
                    {atomicBatch.state && <AtomicBatchAvailabilityLine state={atomicBatch.state} />}
                  </div>
                )}
              </div>
            </div>

            {/* Collection Settings Section */}
            <div className="relative overflow-hidden rounded-sm border border-border/40 bg-card">
              <div className="pointer-events-none absolute inset-0 bg-[radial-gradient(ellipse_at_bottom_left,rgba(99,102,241,0.03),transparent_60%)]" />
              <div className="relative border-b border-border/40 px-6 py-4">
                <div className="flex items-center gap-2.5">
                  <div className="flex h-8 w-8 items-center justify-center rounded-lg bg-indigo-500/10 ring-1 ring-indigo-500/20">
                    <Settings2 className="h-4 w-4 text-indigo-400" />
                  </div>
                  <div>
                    <h2 className="text-sm font-semibold text-foreground">
                      {t("DATA_GATEWAY_CONTENTS.COLLECTION_SETTINGS")}
                    </h2>
                    <p className="text-xs text-muted-foreground/60">
                      {t("DATA_GATEWAY_CONTENTS.CONFIGURE_HOW_COLLECTION_NAMES_ARE")}
                    </p>
                  </div>
                </div>
              </div>

              <div className="relative flex flex-col gap-5 px-6 py-5">
                <FormField
                  control={form.control}
                  name="isCollectionNameEditable"
                  render={({ field }) => (
                    <FormItem className="flex flex-row items-center justify-between rounded-sm border border-border/30 bg-muted/10 px-4 py-3.5">
                      <div>
                        <FormLabel className="text-sm font-medium text-foreground">
                          {t("DATA_GATEWAY_CONTENTS.COLLECTION_NAME_EDITABLE")}
                        </FormLabel>
                        <FormDescription className="mt-0.5 text-xs text-muted-foreground/60">
                          {t("DATA_GATEWAY_CONTENTS.ALLOW_USERS_TO_EDIT_COLLECTION")}
                        </FormDescription>
                      </div>
                      <FormControl>
                        <Switch
                          checked={field.value}
                          onCheckedChange={field.onChange}
                          disabled={isSavePending}
                        />
                      </FormControl>
                    </FormItem>
                  )}
                />

                <FormField
                  control={form.control}
                  name="collectionNamePattern"
                  rules={{
                    required: tStatic(
                      I18N_MODULE,
                      "DATA_GATEWAY_CONTENTS.COLLECTION_NAME_PATTERN_IS_REQUIRED",
                    ),
                    validate: (value) =>
                      value.includes("{SchemaName}") ||
                      tStatic(
                        I18N_MODULE,
                        "DATA_GATEWAY_CONTENTS.PATTERN_MUST_CONTAIN_SCHEMA_NAME",
                      ),
                  }}
                  render={({ field }) => {
                    const SCHEMA_NAME_PLACEHOLDER = "{SchemaName}";
                    const idx = field.value?.indexOf(SCHEMA_NAME_PLACEHOLDER) ?? -1;
                    const prefix = idx === -1 ? field.value || "" : field.value.substring(0, idx);
                    const postfix =
                      idx === -1 ? "" : field.value.substring(idx + SCHEMA_NAME_PLACEHOLDER.length);

                    return (
                      <FormItem>
                        <FormLabel className="text-xs font-medium uppercase tracking-widest text-muted-foreground/50">
                          {t("DATA_GATEWAY_CONTENTS.COLLECTION_NAME_PATTERN")}
                        </FormLabel>
                        <FormControl>
                          <div className="flex items-center rounded-sm border border-border/40 bg-muted/10 focus-within:border-primary/40 focus-within:ring-1 focus-within:ring-primary/20 transition-colors">
                            <input
                              type="text"
                              value={prefix}
                              onChange={(e) =>
                                field.onChange(
                                  `${e.target.value}${SCHEMA_NAME_PLACEHOLDER}${postfix}`,
                                )
                              }
                              style={{
                                width: `calc(${prefix.length > 0 ? prefix.length : 6}ch + 0.75rem)`,
                              }}
                              className="min-w-0 bg-transparent py-2 pl-3 pr-0 text-sm text-foreground/80 outline-hidden disabled:opacity-50"
                              placeholder={t("DATA_GATEWAY_CONTENTS.PREFIX")}
                              disabled={isSavePending}
                            />
                            <span className="shrink-0 text-sm font-medium text-indigo-400/80">
                              {SCHEMA_NAME_PLACEHOLDER}
                            </span>
                            <input
                              type="text"
                              value={postfix}
                              onChange={(e) =>
                                field.onChange(
                                  `${prefix}${SCHEMA_NAME_PLACEHOLDER}${e.target.value}`,
                                )
                              }
                              className="flex-1 bg-transparent py-2 pl-0 pr-3 text-sm text-foreground/80 outline-hidden disabled:opacity-50"
                              placeholder={t("DATA_GATEWAY_CONTENTS.POSTFIX")}
                              disabled={isSavePending}
                            />
                          </div>
                        </FormControl>
                        <FormDescription className="text-xs text-muted-foreground/50">
                          {t("DATA_GATEWAY_CONTENTS.PATTERN_FOR_GENERATING_COLLECTION", {
                            span: `${SCHEMA_NAME_PLACEHOLDER}`,
                          })}
                        </FormDescription>
                        <FormMessage />
                      </FormItem>
                    );
                  }}
                />
              </div>
            </div>

            {/* Analytics Settings Section */}
            <div className="relative overflow-hidden rounded-sm border border-border/40 bg-card">
              <div className="pointer-events-none absolute inset-0 bg-[radial-gradient(ellipse_at_top_left,rgba(99,102,241,0.03),transparent_60%)]" />
              <div className="relative border-b border-border/40 px-6 py-4">
                <div className="flex items-center gap-2.5">
                  <div className="flex h-8 w-8 items-center justify-center rounded-lg bg-indigo-500/10 ring-1 ring-indigo-500/20">
                    <BarChart3 className="h-4 w-4 text-indigo-400" />
                  </div>
                  <div>
                    <h2 className="text-sm font-semibold text-foreground">
                      {t("DATA_GATEWAY_CONTENTS.ANALYTICS")}
                    </h2>
                    <p className="text-xs text-muted-foreground/60">
                      {t("DATA_GATEWAY_CONTENTS.VIEW_AND_MANAGE_ANALYTICS")}
                    </p>
                  </div>
                </div>
              </div>

              <div className="relative flex flex-col gap-4 px-6 py-5">
                <FormField
                  control={form.control}
                  name="enableAnalytics"
                  render={({ field }) => (
                    <FormItem className="flex flex-row items-center justify-between rounded-sm border border-border/30 bg-muted/10 px-4 py-3.5">
                      <div>
                        <FormLabel className="text-sm font-medium text-foreground">
                          {t("DATA_GATEWAY_CONTENTS.ENABLE_ANALYTICS")}
                        </FormLabel>
                        <FormDescription className="mt-0.5 text-xs text-muted-foreground/60">
                          {t("DATA_GATEWAY_CONTENTS.SHOW_ANALYTICS_IN_THE_MENU")}
                        </FormDescription>
                      </div>
                      <FormControl>
                        <Switch
                          checked={field.value}
                          onCheckedChange={field.onChange}
                          disabled={isSavePending}
                        />
                      </FormControl>
                    </FormItem>
                  )}
                />

                <div className="grid gap-3 sm:grid-cols-2">
                  <div className="rounded-sm border border-border/30 bg-muted/10 px-4 py-3.5">
                    <div className="flex items-center gap-2 text-xs font-medium uppercase tracking-widest text-muted-foreground/50">
                      <CalendarDays className="h-3.5 w-3.5" />
                      {t("DATA_GATEWAY_CONTENTS.ENABLE_DATE")}
                    </div>
                    <p className="mt-2 text-sm text-foreground/80">
                      {formatAnalyticsDate(configuration?.analyticsConfiguration?.enableDate) ??
                        t("DATA_GATEWAY_CONTENTS.NOT_SET")}
                    </p>
                  </div>
                  <div className="rounded-sm border border-border/30 bg-muted/10 px-4 py-3.5">
                    <div className="flex items-center gap-2 text-xs font-medium uppercase tracking-widest text-muted-foreground/50">
                      <CalendarDays className="h-3.5 w-3.5" />
                      {t("DATA_GATEWAY_CONTENTS.VALID_TILL")}
                    </div>
                    <p className="mt-2 text-sm text-foreground/80">
                      {formatAnalyticsDate(configuration?.analyticsConfiguration?.validTill) ??
                        t("DATA_GATEWAY_CONTENTS.NOT_SET_ANALYTICS_UNAVAILABLE")}
                    </p>
                  </div>
                </div>
                <p className="text-xs text-muted-foreground/50">
                  {t("DATA_GATEWAY_CONTENTS.AVAILABILITY_DATES_ARE_MANAGED_BY")}
                </p>
              </div>
            </div>

            {/* Actions */}
            {canEdit && (
              <div className="flex justify-end gap-2">
                <Button
                  variant="outline"
                  type="button"
                  className="border-border/40 text-muted-foreground/70 hover:text-foreground"
                  onClick={() => form.reset(toDataGatewayConfigurationFormValues(configuration))}
                  disabled={isSavePending}
                >
                  {t("common:CANCEL")}
                </Button>
                <Button
                  type="button"
                  className="shadow-[0_0_16px_-2px_rgba(99,102,241,0.4)] hover:shadow-[0_0_20px_-2px_rgba(99,102,241,0.5)]"
                  onClick={handleSave}
                  disabled={!isFormValid || isSavePending}
                >
                  {isSavePending ? (
                    <>
                      <Loader2 className="mr-2 h-4 w-4 animate-spin" />
                      {t("DATA_GATEWAY_CONTENTS.SAVING")}
                    </>
                  ) : (
                    t("DATA_GATEWAY_CONTENTS.SAVE_CHANGES")
                  )}
                </Button>
              </div>
            )}
          </form>
        </Form>
      </div>

      <Dialog open={isConfirmDialogOpen} onOpenChange={setIsConfirmDialogOpen}>
        <DialogContent
          className="w-full max-w-[420px] rounded-sm border border-border/40"
          onCloseAutoFocus={(event) => {
            event.preventDefault();
            (document.activeElement as HTMLElement | null)?.blur();
          }}
        >
          <DialogHeader>
            <DialogTitle className="flex items-center gap-2 text-left text-base font-semibold">
              <AlertTriangle className="h-4 w-4 text-indigo-400" />
              {configuration
                ? t("DATA_GATEWAY_CONTENTS.CONFIRM_DATA_SOURCE_UPDATE")
                : t("DATA_GATEWAY_CONTENTS.CONFIRM_DATA_SOURCE_CONFIGURATION")}
            </DialogTitle>
            <DialogDescription className="mt-2 text-left text-sm text-muted-foreground/70">
              {t("DATA_GATEWAY_CONTENTS.CHANGING_THE_DATA_SOURCE_WILL")}
            </DialogDescription>
          </DialogHeader>
          <DialogFooter className="mt-4 flex flex-row gap-2">
            <Button
              variant="outline"
              size="sm"
              className="border-border/40"
              onClick={() => setIsConfirmDialogOpen(false)}
            >
              {t("common:CANCEL")}
            </Button>
            <Button size="sm" onClick={handleConfirmSave} disabled={isSavePending}>
              {isSavePending ? <Loader2 className="h-4 w-4 animate-spin" /> : t("common:CONFIRM")}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  );
}
