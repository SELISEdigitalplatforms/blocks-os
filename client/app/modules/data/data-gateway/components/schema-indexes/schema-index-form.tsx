"use client";

import { Button } from "@/components/ui-kits/button/button";
import { Card } from "@/components/ui-kits/card/card";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Input } from "@/components/ui-kits/input/input";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { zodResolver } from "@hookform/resolvers/zod";
import { Plus, X } from "lucide-react";
import { useFieldArray, useForm } from "react-hook-form";
import { z } from "zod";
import { useCreateSchemaIndex } from "@/modules/data/data-gateway/hooks/use-configuration";
import type { ICreateSchemaIndexPayload } from "@/modules/data/data-gateway/models/data-service";
import {
  INDEX_DIRECTION_LABELS,
  MAX_INDEX_FIELDS,
  mapIndexErrorFromException,
  mapIndexRelatedErrorMessage,
} from "@/modules/data/data-gateway/utils/schema-index.utils";
import { useT, tStatic } from "@seliseblocks/genesis-os/i18n";

const DATA_GATEWAY_SCHEMA_MODULE = "data.gateway.schema";

const indexFormSchema = z.lazy(() => z.object({
  name: z.string().trim().max(128, tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_INDEX_FORM.INDEX_NAME_CANNOT_EXCEED_128")),
  fields: z
    .array(
      z.object({
        fieldName: z.string().min(1, tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_INDEX_FORM.FIELD_IS_REQUIRED")),
        direction: z.enum(["ASC", "DESC"]),
      }),
    )
    .min(1, tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_INDEX_FORM.SELECT_AT_LEAST_ONE_FIELD"))
    .max(MAX_INDEX_FIELDS, tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_INDEX_FORM.AN_INDEX_CAN_COVER_AT_MOST", { MAX_INDEX_FIELDS }))
    .refine(
      (fields) => new Set(fields.map((f) => f.fieldName)).size === fields.length,
      { message: tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_INDEX_FORM.SELECT_AT_LEAST_ONE_FIELD_WITH") },
    ),
  isUnique: z.boolean(),
}));

type IndexFormValues = z.infer<typeof indexFormSchema>;

interface SchemaIndexFormProps {
  schemaDefinitionItemId: string;
  availableFields: string[];
  onSaved: () => void;
  onCancel: () => void;
}

export function SchemaIndexForm({
  schemaDefinitionItemId,
  availableFields,
  onSaved,
  onCancel,
}: SchemaIndexFormProps) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  const { mutateAsync: createIndex, isPending } = useCreateSchemaIndex();

  const form = useForm<IndexFormValues>({
    resolver: zodResolver(indexFormSchema),
    mode: "onChange",
    defaultValues: {
      name: "",
      fields: [{ fieldName: "", direction: "ASC" }],
      isUnique: false,
    },
  });

  const { fields, append, remove } = useFieldArray({
    control: form.control,
    name: "fields",
  });

  const selectedFieldNames = form.watch("fields").map((f) => f.fieldName);

  const onSubmit = async (values: IndexFormValues) => {
    const payload: ICreateSchemaIndexPayload = {
      schemaDefinitionItemId,
      ...(values.name ? { name: values.name } : {}),
      fields: values.fields,
      isUnique: values.isUnique,
    };

    try {
      const res = await createIndex(payload);
      if (res.isSuccess) {
        showSuccessToast({ description: t("SCHEMA_INDEX_FORM.INDEX_ADDED_SUCCESSFULLY") });
        onSaved();
      } else {
        const mapped = mapIndexRelatedErrorMessage(res);
        form.setError("root", { message: mapped ?? t("SCHEMA_INDEX_FORM.FAILED_TO_CREATE_INDEX") });
        if (!mapped) showErrorToast({ errors: res.errors });
      }
    } catch (error) {
      const mapped = mapIndexErrorFromException(error);
      form.setError("root", { message: mapped ?? t("SCHEMA_INDEX_FORM.FAILED_TO_CREATE_INDEX") });
      if (!mapped) showErrorToast({ errors: error });
    }
  };

  return (
    <Card className="flex flex-col gap-4 p-4 shadow-none">
      <p className="text-sm font-medium">{t("SCHEMA_INDEX_FORM.ADD_INDEX")}</p>

      <div className="flex flex-col gap-1.5">
        <label htmlFor="index-name" className="text-sm font-medium">
          {t("SCHEMA_INDEX_FORM.INDEX_NAME")} <span className="font-normal text-muted-foreground">{t("SCHEMA_INDEX_FORM.OPTIONAL")}</span>
        </label>
        <Input
          id="index-name"
          placeholder={t("SCHEMA_INDEX_FORM.GENERATED_FROM_PROPERTIES_WHEN_LEFT")}
          maxLength={128}
          {...form.register("name")}
        />
        {form.formState.errors.name?.message ? (
          <p className="text-xs text-destructive">{form.formState.errors.name.message}</p>
        ) : (
          <p className="text-xs text-muted-foreground">
            {t("SCHEMA_INDEX_FORM.LEAVE_BLANK_TO_USE_THE_DEFAULT")}
          </p>
        )}
      </div>

      <div className="flex flex-col gap-3">
        {fields.map((fieldRow, index) => {
          // eslint-disable-next-line react-hooks/incompatible-library -- react-hook-form's watch() returns values the React Compiler cannot memoize; switching to useWatch would change when this component re-renders.
          const currentFieldName = form.watch(`fields.${index}.fieldName`);
          const fieldOptions = availableFields.filter(
            (name) => name === currentFieldName || !selectedFieldNames.includes(name),
          );

          return (
            <div key={fieldRow.id} className="flex items-center gap-2">
              <Select
                value={currentFieldName || undefined}
                onValueChange={(value) =>
                  form.setValue(`fields.${index}.fieldName`, value, {
                    shouldValidate: true,
                  })
                }
              >
                <SelectTrigger className="h-9 w-full min-w-0 flex-1">
                  <SelectValue placeholder={t("SCHEMA_INDEX_FORM.SELECT_FIELD")} />
                </SelectTrigger>
                <SelectContent>
                  {fieldOptions.map((name) => (
                    <SelectItem key={name} value={name}>
                      {name}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>

              <Select
                value={form.watch(`fields.${index}.direction`)}
                onValueChange={(value) =>
                  form.setValue(
                    `fields.${index}.direction`,
                    value as "ASC" | "DESC",
                    { shouldValidate: true },
                  )
                }
              >
                <SelectTrigger className="h-9 w-40 shrink-0">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value="ASC">{INDEX_DIRECTION_LABELS.ASC}</SelectItem>
                  <SelectItem value="DESC">{INDEX_DIRECTION_LABELS.DESC}</SelectItem>
                </SelectContent>
              </Select>

              <Button
                type="button"
                variant="ghost"
                size="icon"
                className="h-9 w-9 shrink-0 text-muted-foreground hover:text-destructive"
                aria-label={t("SCHEMA_INDEX_FORM.REMOVE_FIELD")}
                disabled={fields.length === 1}
                onClick={() => remove(index)}
              >
                <X className="h-4 w-4" />
              </Button>
            </div>
          );
        })}
      </div>

      {form.formState.errors.fields?.root?.message && (
        <p className="text-xs text-destructive">
          {form.formState.errors.fields.root.message}
        </p>
      )}
      {form.formState.errors.fields?.message && (
        <p className="text-xs text-destructive">
          {form.formState.errors.fields.message}
        </p>
      )}

      <div>
        <Button
          type="button"
          variant="outline"
          size="sm"
          className="gap-2"
          disabled={fields.length >= MAX_INDEX_FIELDS}
          onClick={() => append({ fieldName: "", direction: "ASC" })}
        >
          <Plus className="h-4 w-4" />
          {t("SCHEMA_INDEX_FORM.ADD_FIELD")}
        </Button>
      </div>

      <div className="flex items-center gap-2">
        <Checkbox
          id="index-is-unique"
          checked={form.watch("isUnique")}
          onCheckedChange={(checked) =>
            form.setValue("isUnique", checked === true)
          }
        />
        <label htmlFor="index-is-unique" className="cursor-pointer text-sm">
          {t("SCHEMA_INDEX_FORM.UNIQUE")}
        </label>
      </div>

      {form.formState.errors.root?.message && (
        <p className="text-sm text-destructive">
          {form.formState.errors.root.message}
        </p>
      )}

      <div className="flex justify-end gap-2">
        <Button type="button" variant="outline" size="sm" onClick={onCancel}>
          {t("common:CANCEL")}
        </Button>
        <Button
          type="button"
          size="sm"
          disabled={!form.formState.isValid || isPending}
          onClick={() => void form.handleSubmit(onSubmit)()}
        >
          {isPending ? t("SCHEMA_INDEX_FORM.SAVING") : t("common:SAVE")}
        </Button>
      </div>
    </Card>
  );
}
