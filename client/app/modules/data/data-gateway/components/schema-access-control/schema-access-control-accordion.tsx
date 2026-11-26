import { ConfirmationModal } from "@/components/confirmation-modal/confirmation-modal";
import { Button } from "@/components/ui-kits/button/button";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { Input } from "@/components/ui-kits/input/input";
import { cn } from "@/lib/utils";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { lookupRules } from "@/components/policy-reference/policy-reference.model";
import { compactPolicyReference } from "@/components/policy-reference/policy-reference-summary";
import {
  CROSS_SCHEMA_OPERATOR_KEYS,
  LOGICAL_OPERATOR,
  NUMBER_TO_OPERATOR,
} from "@/modules/data/data-gateway/constants/schema-access-control";
import { useDeletePolicy } from "@/modules/data/data-gateway/hooks/use-configuration";
import type { IPolicyItem } from "@/modules/data/data-gateway/models/data-service";
import { ruleSetLines } from "@/modules/data/data-gateway/utils/access-phrase";
import {
  countPolicyGroups,
  countPolicyRules,
} from "@/modules/data/data-gateway/utils/schema-access-control.utils";
import {
  AlertTriangle,
  ChevronDown,
  Info,
  MoreHorizontal,
  Pencil,
  Plus,
  Trash2,
} from "lucide-react";
import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";

/** How far each level of a nested group steps in, in the expanded rule-set list. */
const RULE_GROUP_INDENT_PX = 18;

interface SchemaAccessControlAccordionProps {
  policies?: IPolicyItem[];
  onAddRuleSet?: () => void;
  onEditPolicy?: (policy: IPolicyItem) => void;
  /**
   * Fires after a delete actually succeeds. `useDeletePolicy`'s own cache
   * invalidation can't target just this entity's policy list (a delete only
   * carries `itemId`, not the schema/field it belonged to), so the list this
   * accordion renders is whatever `policies` its parent passed in — it has
   * to be told to refetch, the same way a create or update already is.
   */
  onDeleteSuccess?: () => void;
  /** Reported through the host's own status snackbar instead of a toast —
   *  same treatment a rule-set save/update result already gets, so a delete
   *  doesn't show up in a different place than every other result on this
   *  panel. See `useTransientStatus`. */
  onDeleteError?: (errors: unknown) => void;
  isEditing?: boolean;
}

export const SchemaAccessControlAccordion = ({
  policies = [],
  onAddRuleSet,
  onEditPolicy,
  onDeleteSuccess,
  onDeleteError,
  isEditing,
}: SchemaAccessControlAccordionProps) => {
  const { t } = useT("data.gateway.access");
  const [openId, setOpenId] = useState<number | null>(null);
  const [searchText, setSearchText] = useState("");
  const [deletingPolicy, setDeletingPolicy] = useState<IPolicyItem | null>(
    null,
  );
  const projectKey = useProjectStore().selectedProject?.tenantId || "";
  const { mutateAsync: deletePolicy, isPending: isDeleting } =
    useDeletePolicy();

  const handleDeletePolicy = async () => {
    if (!deletingPolicy?.itemId) return;
    try {
      const res = await deletePolicy({
        itemId: deletingPolicy.itemId,
        projectKey,
      });
      if (res?.isSuccess) {
        onDeleteSuccess?.();
      } else {
        onDeleteError?.(res?.errors);
      }
    } catch (error) {
      onDeleteError?.(error);
    }
    setDeletingPolicy(null);
  };

  const filteredPolicies = searchText
    ? policies.filter((p) =>
        p.policyName.toLowerCase().includes(searchText.toLowerCase()),
      )
    : policies;

  /**
   * Custom grants only what its rule sets allow, so removing the last one
   * leaves the schema on Custom with nothing in it — denying everyone.
   *
   * The tier footer refuses to *save* into that state, but a delete arrives
   * from the other side: the tier is already saved as Custom, so the schema
   * silently became a lockout with nothing having looked wrong at the time.
   * The delete is still allowed — clearing the rules out on the way to
   * another tier is legitimate — but it says what it will do first.
   *
   * Counted against `policies`, not `filteredPolicies`: a search that hides
   * the others does not make this the last one.
   */
  const isLastRuleSet = policies.length === 1;

  return (
    <div className="space-y-2">
      {!isEditing && (
        <div className="flex items-center gap-2">
          <span className="text-[11px] font-medium uppercase tracking-widest text-muted-foreground/70">
            {t("SCHEMA_ACCESS_CONTROL_ACCORDION.RULE_SETS")}
          </span>
          <span className="rounded-full bg-access-custom-bg px-1.5 py-0.5 text-[10px] font-bold text-access-custom-fg">
            {policies.length}
          </span>
          <div className="flex-1" />
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="h-8 shrink-0 gap-1.5 px-2.5 text-xs"
            onClick={onAddRuleSet}
          >
            <Plus className="h-3.5 w-3.5" />
            <span>{t("SCHEMA_ACCESS_CONTROL_ACCORDION.ADD_RULE_SET")}</span>
          </Button>
        </div>
      )}

      {!isEditing && policies.length > 0 && (
        <Input
          placeholder={t("SCHEMA_ACCESS_CONTROL_ACCORDION.SEARCH_RULE_SETS")}
          aria-label={t("SCHEMA_ACCESS_CONTROL_ACCORDION.SEARCH_RULE_SETS")}
          className="h-9 text-xs"
          value={searchText}
          onChange={(e) => setSearchText(e.target.value)}
        />
      )}

      {!isEditing && policies.length > 0 && (
        <div className="flex items-center gap-1.5 rounded-md bg-muted/40 px-2.5 py-1.5">
          <Info className="h-3 w-3 shrink-0 text-muted-foreground" aria-hidden />
          <span className="text-[11px] leading-relaxed text-muted-foreground">
            {t("SCHEMA_ACCESS_CONTROL_ACCORDION.ACCESS_IS_GRANTED_WHEN")} <strong className="font-semibold text-foreground">{t("SCHEMA_ACCESS_CONTROL_ACCORDION.ANY")}</strong> {t("SCHEMA_ACCESS_CONTROL_ACCORDION.RULE_SET_MATCHES")}
          </span>
        </div>
      )}

      {filteredPolicies.length > 0 && (
        <ul className="flex flex-col gap-1.5">
          {filteredPolicies.map((policy, index) => {
            const isOpen = openId === index;
            const rulesCount = countPolicyRules(policy.ruleGroup);
            const groupsCount = countPolicyGroups(policy.ruleGroup);
            const matchesAll = policy.ruleGroup.logicalOperator === LOGICAL_OPERATOR.AND;
            const logicalLabel = matchesAll
              ? t("SCHEMA_ACCESS_CONTROL_ACCORDION.EVERY_RULE_MUST_MATCH")
              : t("SCHEMA_ACCESS_CONTROL_ACCORDION.ANY_RULE_MAY_MATCH");
            const rulesLabel = t("SCHEMA_ACCESS_CONTROL_ACCORDION.RULES_COUNT", { count: rulesCount });
            // Only mentioned once a set has groups, so a flat set reads as it always has.
            const groupsLabel =
              groupsCount === 0
                ? ""
                : ` · ${t("SCHEMA_ACCESS_CONTROL_ACCORDION.GROUPS_COUNT", { count: groupsCount })}`;
            const matchModeLabel = matchesAll
              ? t("SCHEMA_ACCESS_CONTROL_ACCORDION.MATCH_ALL")
              : t("SCHEMA_ACCESS_CONTROL_ACCORDION.MATCH_ANY");
            // A set with "exists in" rules says each of them on one line under its name.
            const lookupLines = lookupRules(policy.ruleGroup, (rule) =>
              CROSS_SCHEMA_OPERATOR_KEYS.includes(NUMBER_TO_OPERATOR[rule.operator] ?? ""),
            ).map((rule) =>
              compactPolicyReference(
                rule.leftOperand,
                NUMBER_TO_OPERATOR[rule.operator] as "EXISTS_IN" | "NOT_EXISTS_IN",
                rule.reference!,
              ),
            );

            return (
              <li
                key={policy.itemId ?? index}
                className="overflow-hidden rounded-md border border-border/50"
              >
                <div className="flex items-center gap-1 pr-1.5">
                  <button
                    type="button"
                    onClick={() => setOpenId(isOpen ? null : index)}
                    aria-expanded={isOpen}
                    className="flex min-w-0 flex-1 items-center gap-2 px-2.5 py-2 text-left"
                  >
                    <ChevronDown
                      className={cn(
                        "h-3.5 w-3.5 shrink-0 text-muted-foreground transition-transform duration-200",
                        isOpen ? "rotate-0" : "-rotate-90",
                      )}
                      aria-hidden
                    />
                    <span className="flex min-w-0 flex-1 flex-col">
                      <span className="truncate text-xs font-medium text-foreground">
                        {policy.policyName}
                      </span>
                      {lookupLines.map((line) => (
                        <span key={line} className="truncate text-[11px] text-muted-foreground">
                          {line}
                        </span>
                      ))}
                    </span>
                    <span className="shrink-0 self-start text-[11px] text-muted-foreground">
                      {rulesLabel}
                      {groupsLabel} · {matchModeLabel}
                    </span>
                  </button>

                  <DropdownMenu>
                    <DropdownMenuTrigger asChild>
                      <button
                        type="button"
                        aria-label={t("SCHEMA_ACCESS_CONTROL_ACCORDION.ACTIONS_FOR_POLICYNAME", { policyName: policy.policyName })}
                        className="inline-flex h-7 w-7 shrink-0 items-center justify-center rounded-md text-muted-foreground hover:bg-muted hover:text-foreground"
                      >
                        <MoreHorizontal className="h-4 w-4" />
                      </button>
                    </DropdownMenuTrigger>
                    <DropdownMenuContent align="end">
                      <DropdownMenuItem
                        className="cursor-pointer"
                        onClick={() => onEditPolicy?.(policy)}
                      >
                        <Pencil className="mr-2 h-4 w-4" />
                        <span>{t("common:EDIT")}</span>
                      </DropdownMenuItem>
                      <DropdownMenuItem
                        className="cursor-pointer text-destructive focus:text-destructive"
                        onClick={() => setDeletingPolicy(policy)}
                      >
                        <Trash2 className="mr-2 h-4 w-4" />
                        <span>{t("common:DELETE")}</span>
                      </DropdownMenuItem>
                    </DropdownMenuContent>
                  </DropdownMenu>
                </div>

                {isOpen && (
                  <div className="border-t border-border/40 bg-muted/20 px-2.5 py-2">
                    {/* Read as a sentence: "when X, and Y" — the joiner is the
                        set's own operator, so the relation is never guessed. */}
                    <p className="text-[11px] text-muted-foreground">
                      {t("SCHEMA_ACCESS_CONTROL_ACCORDION.GRANTS_ACCESS_WHEN_LOGICALLABEL", { logicalLabel })}
                    </p>
                    <ul className="mt-1.5 flex flex-col">
                      {ruleSetLines(policy).map((line, ruleIdx) => (
                        <li
                          key={ruleIdx}
                          className="relative flex gap-1.5 py-0.5 text-xs leading-relaxed"
                          style={{ paddingLeft: line.depth * RULE_GROUP_INDENT_PX }}
                        >
                          {/* One guide per group this line sits inside, so a group
                              reads as a block even where its lines run on. */}
                          {Array.from({ length: line.depth }, (_, level) => (
                            <span
                              key={level}
                              aria-hidden
                              className="absolute bottom-0 top-0 w-px bg-border"
                              style={{ left: level * RULE_GROUP_INDENT_PX + 4 }}
                            />
                          ))}
                          <span className="shrink-0 font-medium text-muted-foreground">
                            {line.lead}
                          </span>
                          <span
                            className={cn(
                              "min-w-0",
                              line.kind === "group" ? "text-muted-foreground" : "text-foreground",
                            )}
                          >
                            {line.text}
                          </span>
                        </li>
                      ))}
                    </ul>
                  </div>
                )}
              </li>
            );
          })}
        </ul>
      )}

      {filteredPolicies.length === 0 && !isEditing && (
        <p className="mt-6 text-center text-sm text-muted-foreground">
          {searchText
            ? t("SCHEMA_ACCESS_CONTROL_ACCORDION.NO_RULE_SETS_MATCH_SEARCHTEXT", { searchText })
            : t("SCHEMA_ACCESS_CONTROL_ACCORDION.NO_RULE_SETS_ADDED_YET_CLICK")}
        </p>
      )}

      <Dialog
        open={!!deletingPolicy}
        onOpenChange={(open) => {
          if (!open) setDeletingPolicy(null);
        }}
      >
        <ConfirmationModal
          onCancel={() => setDeletingPolicy(null)}
          onConfirm={handleDeletePolicy}
          data={{
            dialogTitle: isLastRuleSet ? t("SCHEMA_ACCESS_CONTROL_ACCORDION.DELETE_THE_ONLY_RULE_SET") : t("SCHEMA_ACCESS_CONTROL_ACCORDION.DELETE_RULE_SET"),
            dialogSubtitle: (
              <>
                <span className="block">
                  {t("SCHEMA_ACCESS_CONTROL_ACCORDION.ARE_YOU_SURE_YOU_WANT_TO", { policyName: deletingPolicy?.policyName ?? "" })}
                </span>
                {isLastRuleSet && (
                  <span className="mt-3 flex items-start gap-2.5 rounded-md border border-warning-500/50 bg-warning-100 px-3 py-2.5 text-warning-800">
                    <AlertTriangle className="mt-px h-4 w-4 shrink-0" aria-hidden />
                    <span className="min-w-0">
                      <span className="block text-xs font-semibold">
                        {t("SCHEMA_ACCESS_CONTROL_ACCORDION.THIS_LEAVES_ACCESS_WITH_NOBODY")}
                      </span>
                      <span className="mt-0.5 block text-xs leading-relaxed opacity-90">
                        {t("SCHEMA_ACCESS_CONTROL_ACCORDION.CUSTOM_ACCESS_GRANTS_ONLY_WHAT_ITS")}
                      </span>
                    </span>
                  </span>
                )}
              </>
            ),
            confirmButton: t("common:DELETE"),
            cancelButton: t("common:CANCEL"),
          }}
          buttonState={{ confirm: { disable: isDeleting } }}
        />
      </Dialog>
    </div>
  );
};
