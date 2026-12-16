import { useMemo, useRef, type MouseEvent } from "react";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { X } from "lucide-react";
import { useStepper } from "@/components/stepper/stepper-provider";
import { useGetProjects } from "@/hooks/use-project";
import { useProjectStore, useT } from "@seliseblocks/genesis-os";
import { getEnvironmentOptions } from "@/components/create-project/form/create-project-environments-form/utils";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Switch } from "@/components/ui-kits/switch/switch";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui-kits/card/card";
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@/components/ui-kits/form/form";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { cn } from "@/lib/utils";
import { useDataMigrationFormState } from "./migration-form-state";
import {
  getEnvironmentServiceSelectionFormDefaultValue,
  createEnvironmentServiceSelectionFormSchema,
  MIGRATION_AREA_GROUPS,
  type MigrationAreaGroup,
  type MigrationGroupSelection,
} from "./migration-form-schema";

type EnvironmentClearButtonProps = {
  label: string;
  onClear: () => void;
};

// Sits next to the Radix trigger rather than inside it: a button nested in the trigger would be
// invalid markup and its pointerdown would open the dropdown before the click could clear it.
const EnvironmentClearButton = ({ label, onClear }: EnvironmentClearButtonProps) => {
  const handleClick = (event: MouseEvent<HTMLButtonElement>) => {
    event.preventDefault();
    event.stopPropagation();
    onClear();
  };

  return (
    <button
      type="button"
      aria-label={label}
      onClick={handleClick}
      className="absolute right-9 top-1/2 -translate-y-1/2 rounded-sm p-0.5 text-muted-foreground hover:bg-muted hover:text-foreground focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring"
    >
      <X className="h-4 w-4" />
    </button>
  );
};

type MigrationAreaGroupCardProps = {
  group: MigrationAreaGroup;
  selection: MigrationGroupSelection | undefined;
  onChange: (next: MigrationGroupSelection) => void;
};

/** One side-menu group: a select-all checkbox, its features and the group's switches. */
const MigrationAreaGroupCard = ({ group, selection, onChange }: MigrationAreaGroupCardProps) => {
  const { t } = useT("os.environments");
  const current: MigrationGroupSelection = selection ?? {
    id: group.id,
    areas: [],
    updateExisting: false,
    copySecrets: false,
  };
  const groupLabel = group.label();
  const total = group.items.length;
  const count = group.items.filter((item) => current.areas.includes(item.area)).length;
  let headerChecked: boolean | "indeterminate" = false;
  if (count === total) headerChecked = true;
  else if (count > 0) headerChecked = "indeterminate";

  const setAll = (checked: boolean) =>
    onChange({ ...current, areas: checked ? group.items.map((item) => item.area) : [] });

  const setArea = (area: string, checked: boolean) =>
    onChange({
      ...current,
      areas: group.items
        .map((item) => item.area)
        .filter((a) => (a === area ? checked : current.areas.includes(a))),
    });

  return (
    <Card className={cn("transition-colors", count > 0 && "border-primary")}>
      <CardHeader className="pb-3">
        <div className="flex items-center justify-between">
          <div className="flex items-center space-x-3">
            <Checkbox
              checked={headerChecked}
              onCheckedChange={(checked) => setAll(checked === true)}
              aria-label={t("ENVIRONMENT_SERVICE_SELECTION_FORM.SELECT", { name: groupLabel })}
            />
            <CardTitle className="text-base font-medium">{groupLabel}</CardTitle>
          </div>
          <span className="text-xs text-muted-foreground">
            {t("ENVIRONMENT_SERVICE_SELECTION_FORM.SELECTED_COUNT", { count, total })}
          </span>
        </div>
      </CardHeader>
      <CardContent className="space-y-4 pt-0">
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-3">
          {group.items.map((item) => (
            <label key={item.area} className="flex cursor-pointer items-center gap-2 text-sm">
              <Checkbox
                checked={current.areas.includes(item.area)}
                onCheckedChange={(checked) => setArea(item.area, checked === true)}
              />
              <span>{item.label()}</span>
            </label>
          ))}
        </div>
        <div className="flex flex-wrap gap-6">
          <div className="flex items-center gap-2">
            <Switch
              checked={current.updateExisting}
              onCheckedChange={(checked) => onChange({ ...current, updateExisting: checked })}
              aria-label={t("ENVIRONMENT_SERVICE_SELECTION_FORM.UPDATE_EXISTING_FOR", {
                name: groupLabel,
              })}
            />
            <span className="text-xs text-muted-foreground">
              {t("ENVIRONMENT_SERVICE_SELECTION_FORM.UPDATE_EXISTING")}
            </span>
          </div>
          {group.hasCopySecrets && (
            <div className="flex items-center gap-2">
              <Switch
                checked={current.copySecrets}
                onCheckedChange={(checked) => onChange({ ...current, copySecrets: checked })}
                aria-label={t("ENVIRONMENT_SERVICE_SELECTION_FORM.COPY_SECRETS_FOR", {
                  name: groupLabel,
                })}
              />
              <span className="text-xs text-muted-foreground">
                {t("ENVIRONMENT_SERVICE_SELECTION_FORM.COPY_SECRETS")}
              </span>
            </div>
          )}
        </div>
      </CardContent>
    </Card>
  );
};

type EnvironmentField = "sourceEnvironment" | "targetEnvironment";

export const EnvironmentServiceSelectionForm = () => {
  const { t } = useT("os.environments");
  const { formData, setFormData } = useDataMigrationFormState();
  const { nextStep } = useStepper();
  const groupId = useProjectStore().selectedTenantGroup;
  const { data: projectGroups = [], isLoading } = useGetProjects({
    tenantGroupId: groupId ?? "",
    enabled: !!groupId,
  });

  const form = useForm({
    values: formData[0],
    resolver: zodResolver(createEnvironmentServiceSelectionFormSchema()),
  });

  const handleSubmit = (
    values: ReturnType<typeof getEnvironmentServiceSelectionFormDefaultValue>,
  ) => {
    setFormData(0, values);
    nextStep();
  };

  const { isValid } = form.formState;
  const sourceEnvironment = form.watch("sourceEnvironment");
  const targetEnvironment = form.watch("targetEnvironment");
  const sourceTriggerRef = useRef<HTMLButtonElement>(null);
  const targetTriggerRef = useRef<HTMLButtonElement>(null);

  // Clearing only touches the form: the persisted wizard state still changes on Continue and on
  // close, and the feature selections keep whatever the user already chose.
  const clearEnvironment = (fieldName: EnvironmentField) => {
    const options = { shouldValidate: true, shouldDirty: true };
    form.setValue(fieldName, "", options);
    form.setValue(
      fieldName === "sourceEnvironment" ? "sourceEnvironmentName" : "targetEnvironmentName",
      "",
      options,
    );
    const trigger = fieldName === "sourceEnvironment" ? sourceTriggerRef : targetTriggerRef;
    trigger.current?.focus();
  };

  const projectEnvironmentOptions = useMemo(() => {
    if (!groupId || isLoading) return [];

    const currentTenantGroup = projectGroups.find((group) => group.tenantGroupId === groupId);

    if (!currentTenantGroup) return [];

    return currentTenantGroup.projects.map((project) => {
      const envOption = getEnvironmentOptions().find((env) => env.value === project.environment);
      return {
        value: project.tenantId,
        label: envOption?.label || project.environment,
        environment: project.environment,
      };
    });
  }, [projectGroups, groupId, isLoading]);

  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit(handleSubmit)}>
        <div className="mt-4 flex flex-col gap-1 text-left">
          <p className="text-3xl font-bold tracking-tight">
            {t("ENVIRONMENT_SERVICE_SELECTION_FORM.SELECT_ENVIRONMENTS_SERVICES")}
          </p>
          <p className="mb-8 text-sm text-medium-emphasis">
            {t("ENVIRONMENT_SERVICE_SELECTION_FORM.CHOOSE_THE_SOURCE_AND_TARGET")}
          </p>
        </div>

        <div className="space-y-6">
          <div>
            <h3 className="mb-4 text-lg font-semibold">
              {t("ENVIRONMENT_SERVICE_SELECTION_FORM.ENVIRONMENTS")}
            </h3>
            <div className="grid grid-cols-1 gap-4 md:grid-cols-2">
              <FormField
                control={form.control}
                name="sourceEnvironment"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel>
                      {t("ENVIRONMENT_SERVICE_SELECTION_FORM.SOURCE_ENVIRONMENT")}
                    </FormLabel>
                    <Select
                      value={field.value}
                      onValueChange={(value) => {
                        if (value === targetEnvironment) return;
                        field.onChange(value);
                        const selectedOption = projectEnvironmentOptions.find(
                          (opt) => opt.value === value,
                        );
                        if (selectedOption) {
                          form.setValue("sourceEnvironmentName", selectedOption.label);
                        }
                      }}
                      disabled={isLoading}
                    >
                      <div className="relative">
                        <FormControl>
                          <SelectTrigger
                            ref={sourceTriggerRef}
                            aria-label={t("ENVIRONMENT_SERVICE_SELECTION_FORM.SOURCE_ENVIRONMENT")}
                            className={cn(field.value && !isLoading && "pr-14")}
                          >
                            <SelectValue
                              placeholder={
                                isLoading
                                  ? t("ENVIRONMENT_SERVICE_SELECTION_FORM.LOADING_ENVIRONMENTS")
                                  : t(
                                      "ENVIRONMENT_SERVICE_SELECTION_FORM.SELECT_SOURCE_ENVIRONMENT",
                                    )
                              }
                            />
                          </SelectTrigger>
                        </FormControl>
                        {field.value && !isLoading ? (
                          <EnvironmentClearButton
                            label={t("ENVIRONMENT_SERVICE_SELECTION_FORM.CLEAR_SOURCE_ENVIRONMENT")}
                            onClear={() => clearEnvironment("sourceEnvironment")}
                          />
                        ) : null}
                      </div>
                      <SelectContent>
                        {projectEnvironmentOptions.map((option) => (
                          <SelectItem
                            key={option.value}
                            value={option.value}
                            disabled={option.value === targetEnvironment}
                          >
                            {option.label}
                          </SelectItem>
                        ))}
                      </SelectContent>
                    </Select>
                    <FormMessage />
                  </FormItem>
                )}
              />

              <FormField
                control={form.control}
                name="targetEnvironment"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel>
                      {t("ENVIRONMENT_SERVICE_SELECTION_FORM.TARGET_ENVIRONMENT")}
                    </FormLabel>
                    <Select
                      value={field.value}
                      onValueChange={(value) => {
                        if (value === sourceEnvironment) return;
                        field.onChange(value);
                        const selectedOption = projectEnvironmentOptions.find(
                          (opt) => opt.value === value,
                        );
                        if (selectedOption) {
                          form.setValue("targetEnvironmentName", selectedOption.label);
                        }
                      }}
                      disabled={isLoading}
                    >
                      <div className="relative">
                        <FormControl>
                          <SelectTrigger
                            ref={targetTriggerRef}
                            aria-label={t("ENVIRONMENT_SERVICE_SELECTION_FORM.TARGET_ENVIRONMENT")}
                            className={cn(field.value && !isLoading && "pr-14")}
                          >
                            <SelectValue
                              placeholder={
                                isLoading
                                  ? t("ENVIRONMENT_SERVICE_SELECTION_FORM.LOADING_ENVIRONMENTS")
                                  : t(
                                      "ENVIRONMENT_SERVICE_SELECTION_FORM.SELECT_TARGET_ENVIRONMENT",
                                    )
                              }
                            />
                          </SelectTrigger>
                        </FormControl>
                        {field.value && !isLoading ? (
                          <EnvironmentClearButton
                            label={t("ENVIRONMENT_SERVICE_SELECTION_FORM.CLEAR_TARGET_ENVIRONMENT")}
                            onClear={() => clearEnvironment("targetEnvironment")}
                          />
                        ) : null}
                      </div>
                      <SelectContent>
                        {projectEnvironmentOptions.map((option) => (
                          <SelectItem
                            key={option.value}
                            value={option.value}
                            disabled={option.value === sourceEnvironment}
                          >
                            {option.label}
                          </SelectItem>
                        ))}
                      </SelectContent>
                    </Select>
                    <FormMessage />
                  </FormItem>
                )}
              />
            </div>
          </div>

          <div>
            <h3 className="mb-4 text-lg font-semibold">
              {t("ENVIRONMENT_SERVICE_SELECTION_FORM.SERVICES")}
            </h3>
            <FormField
              control={form.control}
              name="groups"
              render={({ field }) => (
                <FormItem>
                  <div className="grid grid-cols-1 gap-4">
                    {MIGRATION_AREA_GROUPS.map((group) => (
                      <MigrationAreaGroupCard
                        key={group.id}
                        group={group}
                        selection={field.value.find((g) => g.id === group.id)}
                        onChange={(next) =>
                          // Validated on change, so clearing the last feature shows the message.
                          form.setValue(
                            "groups",
                            field.value.map((g) => (g.id === group.id ? next : g)),
                            { shouldValidate: true, shouldDirty: true },
                          )
                        }
                      />
                    ))}
                  </div>
                  <FormMessage />
                </FormItem>
              )}
            />
          </div>
        </div>

        <div className="mb-8 mt-8 flex">
          <Button type="submit" disabled={!isValid}>
            {t("common:CONTINUE")}
          </Button>
        </div>
      </form>
    </Form>
  );
};
