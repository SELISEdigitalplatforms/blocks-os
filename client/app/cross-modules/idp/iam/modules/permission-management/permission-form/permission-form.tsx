import { useT } from "@seliseblocks/genesis-os";
import { ChipsInput, ChipsInputField, ChipsInputList } from "@/components/chip-input/chips-input";
import { Button } from "@/components/ui-kits/button/button";
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@/components/ui-kits/form/form";
import { Input } from "@/components/ui-kits/input/input";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { PERMISSION_SEVERITY_OPTIONS, RESOURCE_TYPE } from "@blocks-idp/iam/models/permission";
import { zodResolver } from "@hookform/resolvers/zod";
import { useForm } from "react-hook-form";
import {
  permissionFormDefaultValue,
  permissionFormSchema,
  PermissionFormSchemaType,
  getBuiltinPermissionReadonlyMessage,
  isPermissionFormReadOnly,
} from "./utils";
import { Card, CardContent, CardFooter } from "@/components/ui-kits/card/card";
import { DependentPermissions } from "../dependent-permissions";
import { PermissionGroupCombobox } from "@blocks-idp/iam/components/permission-group-combobox/permission-group-combobox";
import { Textarea } from "@/components/ui-kits/textarea/textarea";
import { Banner } from "@/components/ui-kits/banner/banner";
import { useCan } from "@/lib/feature-access/feature-access-context";
type PermissionFormProps = {
  onSave: (data: PermissionFormSchemaType) => void;
  isPending: boolean;
  values?: PermissionFormSchemaType | null;
  isBuiltIn?: boolean;
  /** When set, the form is read-only for this reason (e.g. only the system user may change it). */
  readOnlyReason?: string;
  showTags?: boolean;
};
export const PermissionForm = ({
  onSave,
  isPending,
  values = null,
  isBuiltIn = false,
  showTags = true,
  readOnlyReason,
}: PermissionFormProps) => {
  const { t } = useT("os.idp.permissions");
  const isLockedByRule = isPermissionFormReadOnly(isBuiltIn) || Boolean(readOnlyReason);
  // Without `permissions::manage` the form only shows the permission (SPEC37 H13).
  const canManage = useCan()("permissions", "manage");
  const isReadOnly = isLockedByRule || !canManage;
  const form = useForm({
    values: values || permissionFormDefaultValue,
    resolver: zodResolver(permissionFormSchema),
  });
  const onSubmit = async (data: PermissionFormSchemaType) => {
    onSave(data);
  };
  const resourceType = form.watch("type");
  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit(onSubmit)} className="grid grid-cols-1 gap-4">
        {isLockedByRule ? (
          <Banner
            variant="warning"
            title={t("PERMISSION_FORM.READ_ONLY_TITLE")}
            className="mb-0"
            compact={false}
          >
            {readOnlyReason ?? getBuiltinPermissionReadonlyMessage()}
          </Banner>
        ) : null}
        <Card>
          <CardContent className="grid grid-cols-1 gap-4 md:grid-cols-2">
            <FormField
              name="name"
              control={form.control}
              render={({ field }) => (
                <FormItem>
                  <FormLabel>
                    {t("common:NAME")} <span className="text-red-500">*</span>
                  </FormLabel>
                  <FormControl>
                    <Input
                      {...field}
                      placeholder={t("PERMISSION_FORM.NAME_PLACEHOLDER")}
                      disabled={isReadOnly}
                    />
                  </FormControl>
                  <FormMessage />
                </FormItem>
              )}
            />
            <FormField
              name="type"
              control={form.control}
              render={({ field }) => (
                <FormItem>
                  <FormLabel>
                    {t("common:TYPE")} <span className="text-red-500">*</span>
                  </FormLabel>
                  <FormControl>
                    <Select
                      value={field.value > 0 ? field.value.toString() : undefined}
                      onValueChange={(val) => field.onChange(Number(val))}
                      disabled={isReadOnly}
                    >
                      <SelectTrigger className="border-default col-span-3 flex h-10 w-full items-center justify-between rounded-md border bg-background px-3 py-2 text-sm shadow-none placeholder:text-muted-foreground focus:outline-hidden focus:ring-2 focus:ring-ring focus:ring-offset-2">
                        <SelectValue placeholder={t("PERMISSION_FORM.SELECT_TYPE")} />
                      </SelectTrigger>
                      <SelectContent>
                        {RESOURCE_TYPE.map((item) => (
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
            <FormField
              name="resource"
              control={form.control}
              render={({ field }) => (
                <FormItem>
                  <FormLabel>
                    {t("PERMISSION_FORM.RESOURCE_LABEL")} <span className="text-red-500">*</span>
                  </FormLabel>
                  <FormControl>
                    <Input
                      {...field}
                      placeholder={
                        resourceType === 1
                          ? t("PERMISSION_FORM.RESOURCE_PLACEHOLDER_SERVICE")
                          : t("PERMISSION_FORM.RESOURCE_PLACEHOLDER")
                      }
                      disabled={isReadOnly}
                    />
                  </FormControl>
                  <FormMessage />
                </FormItem>
              )}
            />
            <FormField
              name="resourceGroup"
              control={form.control}
              render={({ field }) => (
                <FormItem>
                  <FormLabel>
                    {t("PERMISSION_FORM.GROUP_LABEL")} <span className="text-red-500">*</span>
                  </FormLabel>
                  <FormControl>
                    <PermissionGroupCombobox
                      value={field.value}
                      onChange={(value) => {
                        field.onChange(value);
                      }}
                      disabled={isReadOnly}
                    />
                  </FormControl>
                  <FormMessage />
                </FormItem>
              )}
            />
            <FormField
              name="permissionSeverity"
              control={form.control}
              render={({ field }) => (
                <FormItem>
                  <FormLabel>
                    {t("PERMISSION_FORM.SEVERITY_LABEL")} <span className="text-red-500">*</span>
                  </FormLabel>
                  <FormControl>
                    <Select
                      value={
                        field.value !== undefined && field.value !== null
                          ? field.value.toString()
                          : undefined
                      }
                      onValueChange={(val) => field.onChange(Number(val))}
                      disabled={isReadOnly}
                    >
                      <SelectTrigger className="border-default col-span-3 flex h-10 w-full items-center justify-between rounded-md border bg-background px-3 py-2 text-sm shadow-none placeholder:text-muted-foreground focus:outline-hidden focus:ring-2 focus:ring-ring focus:ring-offset-2">
                        <SelectValue placeholder={t("PERMISSION_FORM.SELECT_SEVERITY")} />
                      </SelectTrigger>
                      <SelectContent>
                        {PERMISSION_SEVERITY_OPTIONS.map((item) => (
                          <SelectItem key={item.value} value={item.value.toString()}>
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
            {showTags ? (
              <FormField
                name="tags"
                control={form.control}
                render={({ field }) => (
                  <FormItem>
                    <FormLabel>{t("PERMISSION_FORM.TAGS_LABEL")}</FormLabel>
                    <FormControl>
                      <div className={isReadOnly ? "pointer-events-none opacity-60" : undefined}>
                        <ChipsInput {...field}>
                          <ChipsInputList />
                          <ChipsInputField />
                        </ChipsInput>
                      </div>
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
            ) : null}
            <FormField
              name="description"
              control={form.control}
              render={({ field }) => (
                <FormItem className=" md:col-span-2">
                  <FormLabel>{t("common:DESCRIPTION")}</FormLabel>
                  <FormControl>
                    <Textarea
                      {...field}
                      placeholder={t("PERMISSION_FORM.DESCRIPTION_PLACEHOLDER")}
                      disabled={isReadOnly}
                    />
                  </FormControl>
                  <FormMessage />
                </FormItem>
              )}
            />
            {resourceType === 2 && (
              <FormField
                name="dependentPermissions"
                control={form.control}
                render={({ field }) => (
                  <FormItem className="md:col-span-2">
                    <FormControl>
                      <DependentPermissions
                        permissionsResource={field.value}
                        onChange={(data) => {
                          field.onChange(data);
                        }}
                        disabled={isReadOnly}
                      />
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
            )}
          </CardContent>
          <CardFooter className="mt-4 justify-end">
            {canManage && (
              <Button className="min-w-[80px]" type="submit" disabled={isPending || isReadOnly}>
                {t("common:SAVE")}
              </Button>
            )}
          </CardFooter>
        </Card>
      </form>
    </Form>
  );
};
