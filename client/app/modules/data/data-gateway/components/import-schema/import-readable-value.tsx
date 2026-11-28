import { useId, useMemo, useState } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { IMPORT_REVIEW_MODULE } from "@/components/import-review/import-review.constants";
import { Button } from "@/components/ui-kits/button/button";
import {
  changeGroupOf,
  FIELD_PROPERTY_KEYS,
  INDEX_PROPERTY_KEYS,
  POLICY_PROPERTY_KEYS,
  RULE_PROPERTY_KEYS,
} from "@/modules/data/data-gateway/components/import-schema/change-labels";
import {
  type JsonValue,
  parseJsonLossless,
  printJson,
} from "@/modules/data/data-gateway/components/import-schema/json-text";

const DATA_MODULE = "data.gateway.schema";
const PRE_CLASS = "max-h-40 overflow-auto whitespace-pre-wrap break-all font-mono";

const PROPERTY_KEYS_BY_GROUP = {
  fields: FIELD_PROPERTY_KEYS,
  validations: RULE_PROPERTY_KEYS,
  policies: POLICY_PROPERTY_KEYS,
  indexes: INDEX_PROPERTY_KEYS,
} as const;

type Entry = [string, JsonValue];
type Line = { id: string; property: string; value: JsonValue; labelKey: string | undefined };

/**
 * Known properties in label-map order, then unknown ones in received order; `name` is in the label already. Only own
 * label-map entries count, and a key the value repeats (the lossless parser keeps duplicates) gets its own line id.
 */
const readableLines = (entries: Entry[], known: Record<string, string>): Line[] => {
  const shown = entries.filter(([key]) => key !== "name");
  const order = Object.keys(known);
  const seen = new Map<string, number>();
  return [
    ...order.flatMap((key) => shown.filter(([name]) => name === key)),
    ...shown.filter(([name]) => !Object.hasOwn(known, name)),
  ].map(([property, value]) => {
    const count = seen.get(property) ?? 0;
    seen.set(property, count + 1);
    return {
      id: count === 0 ? property : `${property}#${count}`,
      property,
      value,
      labelKey: Object.hasOwn(known, property) ? known[property] : undefined,
    };
  });
};

/** The keys of an index value's `fields` (`[{direction, fieldName}]`), or null when the value has another shape. */
const indexKeys = (value: JsonValue): { fieldName: string; descending: boolean }[] | null => {
  if (value.kind !== "array") return null;
  const keys: { fieldName: string; descending: boolean }[] = [];
  for (const item of value.items) {
    if (item.kind !== "object") return null;
    const fieldName = item.entries.find(([key]) => key === "fieldName")?.[1];
    const direction = item.entries.find(([key]) => key === "direction")?.[1];
    if (fieldName?.kind !== "string" || direction?.kind !== "number") return null;
    keys.push({ fieldName: fieldName.value, descending: Number(direction.text) < 0 });
  }
  return keys;
};

const PropertyValue = ({
  property,
  value,
  isIndex,
}: {
  property: string;
  value: JsonValue;
  isIndex: boolean;
}) => {
  const { t } = useT(DATA_MODULE);
  const { t: tShared } = useT(IMPORT_REVIEW_MODULE);
  if (value.kind === "literal") {
    if (value.text === "null")
      return (
        <span className="italic text-muted-foreground">{tShared("IMPORT_VALUE_PAIR.NOT_SET")}</span>
      );
    return <>{t(value.text === "true" ? "IMPORT_SCHEMA_MODAL.YES" : "IMPORT_SCHEMA_MODAL.NO")}</>;
  }
  if (value.kind === "string") return <>{value.value}</>;
  if (value.kind === "number") return <>{value.text}</>;
  const keys = isIndex && property === "fields" ? indexKeys(value) : null;
  if (keys)
    return (
      <>
        {keys
          .map(({ fieldName, descending }) =>
            t(
              descending
                ? "IMPORT_SCHEMA_MODAL.INDEX_FIELD_DESCENDING"
                : "IMPORT_SCHEMA_MODAL.INDEX_FIELD_ASCENDING",
              { field: fieldName },
            ),
          )
          .join(", ")}
      </>
    );
  return <pre className={PRE_CLASS}>{printJson(value)}</pre>;
};

type Props = {
  /** The change address, which decides the property labels. */
  field: string;
  /** The change label, for the Show JSON toggle's accessible name. */
  label: string;
  side: "mine" | "incoming";
  value: string | null;
};

/**
 * An added or removed field, rule, policy or index as readable "label: value" lines, with Show JSON for the raw
 * value (spec #132 §6.4). A value that is not a JSON object stays plain text.
 */
export const ImportReadableValue = ({ field, label, side, value }: Props) => {
  const { t } = useT(DATA_MODULE);
  const { t: tShared } = useT(IMPORT_REVIEW_MODULE);
  const [showJson, setShowJson] = useState(false);
  const jsonId = useId();
  const parsed = useMemo(() => (value === null ? null : parseJsonLossless(value)), [value]);
  const pretty = useMemo(() => (showJson && parsed ? printJson(parsed) : null), [showJson, parsed]);

  const title = (
    <p className="mb-1 font-medium text-medium-emphasis">
      {side === "mine"
        ? tShared("IMPORT_VALUE_PAIR.MINE_HERE_NOW")
        : tShared("IMPORT_VALUE_PAIR.INCOMING_FILE")}
    </p>
  );
  if (value === null)
    return (
      <div className="min-w-0 text-xs">
        {title}
        <span className="italic text-muted-foreground">{tShared("IMPORT_VALUE_PAIR.NOT_SET")}</span>
      </div>
    );
  if (parsed?.kind !== "object")
    return (
      <div className="min-w-0 text-xs">
        {title}
        <pre className={PRE_CLASS}>{value}</pre>
      </div>
    );

  const group = changeGroupOf(field);
  const known: Record<string, string> = PROPERTY_KEYS_BY_GROUP[group];
  return (
    <div className="min-w-0 text-xs">
      {title}
      <dl className="flex flex-col gap-0.5">
        {readableLines(parsed.entries, known).map(({ id, property, value: item, labelKey }) => {
          const nested = item.kind === "object" || item.kind === "array";
          return (
            <div
              key={id}
              className={nested ? "flex min-w-0 flex-col gap-0.5" : "flex min-w-0 flex-wrap gap-1"}
            >
              <dt className="font-medium text-medium-emphasis">
                {t("IMPORT_SCHEMA_MODAL.PROPERTY_LINE_LABEL", {
                  property: labelKey ? t(`IMPORT_SCHEMA_MODAL.${labelKey}`) : property,
                })}
              </dt>
              <dd className="min-w-0 break-words">
                <PropertyValue property={property} value={item} isIndex={group === "indexes"} />
              </dd>
            </div>
          );
        })}
      </dl>
      <Button
        type="button"
        size="xs"
        variant="ghost"
        className="mt-1 w-fit"
        aria-expanded={showJson}
        aria-controls={jsonId}
        aria-label={t(
          showJson ? "IMPORT_SCHEMA_MODAL.HIDE_JSON_FOR" : "IMPORT_SCHEMA_MODAL.SHOW_JSON_FOR",
          {
            label,
          },
        )}
        onClick={() => setShowJson((current) => !current)}
      >
        {showJson ? t("IMPORT_SCHEMA_MODAL.HIDE_JSON") : t("IMPORT_SCHEMA_MODAL.SHOW_JSON")}
      </Button>
      <div id={jsonId}>{pretty !== null && <pre className={PRE_CLASS}>{pretty}</pre>}</div>
    </div>
  );
};
