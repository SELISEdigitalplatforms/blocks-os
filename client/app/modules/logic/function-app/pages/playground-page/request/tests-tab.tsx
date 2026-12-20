import { useT } from "@seliseblocks/genesis-os";
import { Plus, X } from "lucide-react";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { localId, type IRequestTest, type TestKind } from "@/modules/logic/function-app/utils/playground/model";

const KINDS: { value: TestKind; label: string }[] = [
  { value: "status", label: "PG.TEST_STATUS" },
  { value: "exists", label: "PG.TEST_EXISTS" },
  { value: "equals", label: "PG.TEST_EQUALS" },
  { value: "time", label: "PG.TEST_TIME" },
];

const CELL = "h-8 w-full rounded-sm border bg-background px-2 font-mono text-xs outline-hidden focus:border-primary";

/** Simple checks run after each call: status is N, body.path exists / equals, time under N ms. */
export const TestsTab = ({ tests, onChange }: Readonly<{ tests: IRequestTest[]; onChange: (tests: IRequestTest[]) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const change = (id: string, patch: Partial<IRequestTest>) => onChange(tests.map((test) => (test.id === id ? { ...test, ...patch } : test)));
  const needsPath = (kind: TestKind) => kind === "exists" || kind === "equals";
  return (
    <div className="flex flex-col gap-2">
      <p className="text-xs text-medium-emphasis">{t("PG.TESTS_HINT")}</p>
      <ul className="flex flex-col gap-2" aria-label={t("PG.TESTS")}>
        {tests.map((test) => (
          <li key={test.id} className="flex items-center gap-2">
            <Select value={test.kind} onValueChange={(kind) => change(test.id, { kind: kind as TestKind })}>
              <SelectTrigger className="h-8 w-44 text-xs" aria-label={t("PG.TEST_KIND")}>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {KINDS.map((kind) => (
                  <SelectItem key={kind.value} value={kind.value}>
                    {t(kind.label)}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            {needsPath(test.kind) && (
              <input aria-label={t("PG.TEST_PATH")} className={CELL} placeholder={t("PG.TEST_PATH_PLACEHOLDER")} value={test.path} onChange={(event) => change(test.id, { path: event.target.value })} />
            )}
            {test.kind !== "exists" && (
              <input aria-label={t("PG.TEST_VALUE")} className={CELL} placeholder={test.kind === "time" ? "500" : ""} value={test.value} onChange={(event) => change(test.id, { value: event.target.value })} />
            )}
            <button type="button" className="rounded-sm p-1 text-medium-emphasis hover:text-error" aria-label={t("PG.REMOVE_CHECK")} onClick={() => onChange(tests.filter((item) => item.id !== test.id))}>
              <X className="h-3.5 w-3.5" />
            </button>
          </li>
        ))}
      </ul>
      <div>
        <button
          type="button"
          className="flex items-center gap-1 text-xs font-semibold text-primary hover:underline"
          onClick={() => onChange([...tests, { id: localId("t"), kind: "status", path: "", value: "200" }])}
        >
          <Plus className="h-3.5 w-3.5" aria-hidden="true" />
          <span>{t("PG.ADD_CHECK")}</span>
        </button>
      </div>
    </div>
  );
};
