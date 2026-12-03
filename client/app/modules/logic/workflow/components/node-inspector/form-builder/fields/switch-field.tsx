"use client";
import { useEffect } from "react";
import { Switch } from "@/components/ui-kits/switch/switch";
import { FieldProps } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { useLockedValue } from "@/modules/logic/workflow/components/node-inspector/form-builder/utils/use-locked-value";
import { useT } from "@seliseblocks/genesis-os";

export const SwitchField = ({
  field,
  value,
  onChange,
  readOnly,
  data,
  config,
}: FieldProps<boolean>) => {
  const { t } = useT("logic.workflow.nodes.inspector");
  // `locked` resolving to true forces the switch on, e.g. when a proxy's config always sends rows.
  const { locked } = useLockedValue<boolean>(field, data, config);
  const forced = locked === true;
  const editable = !readOnly && !field.disabled;

  // Saved as on too, so fields that depend on this switch show.
  useEffect(() => {
    if (forced && editable && value !== true) onChange(true);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [forced, editable, value]);

  return (
    <Switch
      id={field.id}
      // Any saved value is on: a switch can stand for an optional object (e.g. Merge's n8n Clash Handling collection).
      checked={forced || Boolean(value)}
      onCheckedChange={readOnly || forced ? undefined : (checked) => onChange(checked)}
      disabled={(field.disabled as boolean) || forced}
      title={forced ? t("SWITCH_FIELD.ALWAYS_ON") : undefined}
    />
  );
};
