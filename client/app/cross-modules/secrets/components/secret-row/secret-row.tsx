import { useState } from "react";
import { format } from "date-fns";
import {
  ChevronRight,
  Copy,
  Eye,
  History,
  Lock,
  MoreHorizontal,
  Pencil,
  RefreshCw,
  Archive,
  RotateCcw,
  Trash2,
  Unlock,
} from "lucide-react";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { TableCell, TableRow } from "@/components/ui-kits/table/table";
import {
  Tooltip,
  TooltipContent,
  TooltipProvider,
  TooltipTrigger,
} from "@/components/ui-kits/tooltip/tooltip";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import {
  SECRET_STATUS,
  SECRET_STATUS_LABEL,
  SECRET_TYPE_LABEL,
  displaySecretName,
  secretTagLabel,
  secretTags,
  supportsValueReveal,
  type SecretResult,
  type SecretStatus,
} from "@/cross-modules/secrets/models/secret.model";
import {
  useRevealSecret,
  useSecretTags,
} from "@/cross-modules/secrets/hooks/use-secret-management";
import { describeSecretError } from "@/cross-modules/secrets/utils/secret-error";
import { SecretDetail } from "../secret-detail/secret-detail";
import { RevealSecretModal } from "../reveal-secret-modal/reveal-secret-modal";
import { RotateSecretModal } from "../rotate-secret-modal/rotate-secret-modal";
import { SecretFormModal } from "../secret-form-modal/secret-form-modal";
import { SecretAuditModal } from "../secret-audit-modal/secret-audit-modal";
import {
  SecretActionDialog,
  type SecretLifecycleAction,
} from "../secret-action-dialog/secret-action-dialog";
import { useT, tStatic } from "@seliseblocks/genesis-os";
import { useCan } from "@/lib/feature-access/feature-access-context";

const I18N_MODULE = "os.secrets";

const STATUS_VARIANT: Record<SecretStatus, "success" | "warning" | "secondary"> = {
  active: "success",
  locked: "warning",
  deleted: "secondary",
};

const noReadPermission = () => tStatic(I18N_MODULE, "SECRET_ROW.YOU_DO_NOT_HAVE_PERMISSION");

const formatCreated = (value?: string | null): string => {
  if (!value) return "—";
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : format(date, "dd MMM yyyy");
};

/**
 * Wraps a control in a tooltip that still fires when the control is unavailable.
 *
 * A real `disabled` button swallows pointer events, so the explanation would never appear —
 * which is the whole point of disabling rather than hiding. `aria-disabled` plus a no-op
 * handler keeps the control reachable and announced while making the reason discoverable.
 */
const ExplainedButton = ({
  label,
  reason,
  unavailable,
  busy,
  onClick,
  children,
}: {
  label: string;
  reason?: string;
  /** Permanently refused for this row — carries `reason` as the explanation. */
  unavailable?: boolean;
  /** Momentarily inert while a request is in flight. Not a reason, so the label stays. */
  busy?: boolean;
  onClick: () => void;
  children: React.ReactNode;
}) => {
  const explanation = unavailable && reason ? reason : label;
  const inert = unavailable || busy;

  return (
    <TooltipProvider>
      <Tooltip>
        <TooltipTrigger asChild>
          <Button
            type="button"
            variant="ghost"
            size="sm"
            className={cn("h-7 w-7 p-0", inert && "cursor-not-allowed opacity-50")}
            aria-disabled={inert}
            aria-label={label}
            // Duplicated as a native title so the reason survives without a hover-capable
            // pointer, and so it is assertable without driving the tooltip open.
            title={explanation}
            onClick={() => {
              if (!inert) onClick();
            }}
          >
            {children}
          </Button>
        </TooltipTrigger>
        <TooltipContent className="border-none bg-neutral-500 text-white shadow-none">
          {explanation}
        </TooltipContent>
      </Tooltip>
    </TooltipProvider>
  );
};

interface SecretRowProps {
  secret: SecretResult;
}

/**
 * One secret in the list, with its expanded detail panel and its available actions.
 *
 * The action set is a function of type and status. Reveal and Copy are additionally gated on
 * `canReadValue`, which the backend evaluates per row — the access list, the lock state and
 * root override are all already folded into it, so nothing here re-derives the rule.
 */
export function SecretRow({ secret }: SecretRowProps) {
  const { t } = useT(I18N_MODULE);
  const [expanded, setExpanded] = useState(false);
  const [revealOpen, setRevealOpen] = useState(false);
  const [editOpen, setEditOpen] = useState(false);
  const [rotateOpen, setRotateOpen] = useState(false);
  const [auditOpen, setAuditOpen] = useState(false);
  const [lifecycleAction, setLifecycleAction] = useState<SecretLifecycleAction | null>(null);

  const { mutateAsync: readValue, isPending: isCopying } = useRevealSecret();
  // Shared cache with the toolbar, so rendering labels here costs no extra request.
  const tags = secretTags(secret);
  const { data: tagCatalogue = [] } = useSecretTags(tags.length > 0);

  const isDeleted = secret.status === SECRET_STATUS.Deleted;
  const isLocked = secret.status === SECRET_STATUS.Locked;
  // Reveal/Copy appear for API secrets only. Hiding them on service secrets is a UX choice, not
  // an enforced control: the backend lets any authenticated caller in the tenant read a service
  // value, so nothing here should imply otherwise.
  // Each control only for a member holding its operation in this environment (SPEC37 H13).
  const can = useCan();
  const showValueActions = supportsValueReveal(secret) && !isDeleted && can("secrets", "reveal");
  const canRead = secret.canReadValue;
  const canEdit = can("secrets", "edit");
  const canRotate = can("secrets", "rotate");
  const canLock = can("secrets", "lock");
  const canArchive = can("secrets", "delete");
  const canAudit = can("secrets", "audit");
  const hasLifecycleItems = canEdit || canRotate || canLock || canArchive;

  /**
   * Copy goes through the same audited endpoint as Reveal — one click, one `GetValue` row. The
   * value is written to the clipboard and dropped; it is never held in state or in the cache.
   */
  const copyValue = async () => {
    try {
      const { value } = await readValue(secret.secretId);
      await navigator.clipboard.writeText(value);
      showSuccessToast({ description: t("SECRET_ROW.SECRET_VALUE_COPIED_TO_THE") });
    } catch (error) {
      showErrorToast({
        errors: describeSecretError(
          error,
          tStatic(I18N_MODULE, "SECRET_ROW.COULD_NOT_COPY_THE_VALUE"),
        ).message,
      });
    }
  };

  return (
    <>
      <TableRow className="cursor-pointer hover:bg-muted/50" onClick={() => setExpanded((v) => !v)}>
        <TableCell className="w-8 py-3.5 pl-4">
          <ChevronRight
            className={cn(
              "h-4 w-4 text-muted-foreground transition-transform duration-200",
              expanded && "rotate-90",
            )}
          />
        </TableCell>

        <TableCell className="py-3.5">
          {/* Name and tags. The description lives in the expanded panel, where it has room. */}
          <p
            className={cn(
              "truncate font-medium",
              isDeleted ? "text-muted-foreground" : "text-high-emphasis",
            )}
            title={secret.name}
          >
            {displaySecretName(secret.name)}
          </p>
          {tags.length > 0 && (
            <div className="mt-1 flex flex-wrap items-center gap-1">
              {/* Capped at three: a heavily tagged secret would otherwise set the row height
                  for the whole table. The rest are in the expanded panel. */}
              {tags.slice(0, 3).map((key) => (
                <Badge
                  key={key}
                  variant="outline"
                  className="w-fit max-w-[140px] truncate px-1.5 py-0 text-[10px] font-normal text-muted-foreground"
                >
                  {secretTagLabel(key, tagCatalogue)}
                </Badge>
              ))}
              {tags.length > 3 && (
                <span className="text-[10px] text-muted-foreground">+{tags.length - 3}</span>
              )}
            </div>
          )}
        </TableCell>

        <TableCell className="py-3.5">
          <Badge variant="secondary" className="w-fit whitespace-nowrap font-normal">
            {SECRET_TYPE_LABEL[secret.type]}
          </Badge>
        </TableCell>

        {isDeleted ? (
          // Matches the archived view's columns: Created On, then Archived On in place of status.
          <>
            <TableCell className="py-3.5 text-sm text-muted-foreground">
              {formatCreated(secret.createdDate)}
            </TableCell>
            <TableCell className="py-3.5 text-sm text-muted-foreground">
              {formatCreated(secret.deletedDate)}
            </TableCell>
          </>
        ) : (
          <>
            <TableCell className="py-3.5">
              <Badge
                variant={STATUS_VARIANT[secret.status]}
                className="w-fit whitespace-nowrap font-normal"
              >
                {SECRET_STATUS_LABEL[secret.status]}
              </Badge>
            </TableCell>

            <TableCell className="py-3.5 text-sm text-muted-foreground">
              {formatCreated(secret.createdDate)}
            </TableCell>
          </>
        )}

        <TableCell className="py-3.5 pr-4 text-right" onClick={(event) => event.stopPropagation()}>
          <div className="flex items-center justify-end gap-0.5">
            {isDeleted && canArchive && (
              // The two things an archived secret is for, in plain sight rather than in the menu.
              <div className="mr-1 flex items-center gap-1.5">
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  className="h-7 gap-1.5 px-2.5"
                  onClick={() => setLifecycleAction("restore")}
                >
                  <RotateCcw className="h-3.5 w-3.5" aria-hidden />
                  {t("SECRET_ROW.RESTORE")}
                </Button>
                <Button
                  type="button"
                  variant="ghost"
                  size="sm"
                  className="h-7 gap-1.5 px-2.5 text-destructive hover:bg-destructive/10 hover:text-destructive"
                  onClick={() => setLifecycleAction("purge")}
                >
                  <Trash2 className="h-3.5 w-3.5" aria-hidden />
                  {t("SECRET_ROW.PURGE")}
                </Button>
              </div>
            )}

            {showValueActions && !isLocked && (
              <>
                <ExplainedButton
                  label={t("SECRET_ROW.REVEAL_VALUE")}
                  reason={noReadPermission()}
                  unavailable={!canRead}
                  onClick={() => setRevealOpen(true)}
                >
                  <Eye className="h-3.5 w-3.5" />
                </ExplainedButton>
                <ExplainedButton
                  label={t("SECRET_ROW.COPY_VALUE")}
                  reason={noReadPermission()}
                  unavailable={!canRead}
                  busy={isCopying}
                  onClick={copyValue}
                >
                  <Copy className="h-3.5 w-3.5" />
                </ExplainedButton>
              </>
            )}

            {((!isDeleted && hasLifecycleItems) || canAudit) && (
              <DropdownMenu>
                <DropdownMenuTrigger asChild>
                  <Button
                    type="button"
                    variant="ghost"
                    size="sm"
                    className="h-7 w-7 p-0"
                    aria-label={t("SECRET_ROW.ACTIONS_FOR", { name: secret.name })}
                  >
                    <MoreHorizontal className="h-4 w-4" />
                  </Button>
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end">
                  {/* Restore and Purge sit on the row itself for an archived secret; its menu
                    keeps only what applies to any state. */}
                  {!isDeleted && (
                    <>
                      {canEdit && (
                        <DropdownMenuItem onClick={() => setEditOpen(true)}>
                          <Pencil className="mr-2 h-4 w-4" />
                          {t("common:EDIT")}
                        </DropdownMenuItem>
                      )}
                      {canRotate && (
                        <DropdownMenuItem onClick={() => setRotateOpen(true)}>
                          <RefreshCw className="mr-2 h-4 w-4" />
                          {t("SECRET_ROW.ROTATE")}
                        </DropdownMenuItem>
                      )}
                      {canLock &&
                        (isLocked ? (
                          <DropdownMenuItem onClick={() => setLifecycleAction("unlock")}>
                            <Unlock className="mr-2 h-4 w-4" />
                            {t("SECRET_ROW.UNLOCK")}
                          </DropdownMenuItem>
                        ) : (
                          <DropdownMenuItem onClick={() => setLifecycleAction("lock")}>
                            <Lock className="mr-2 h-4 w-4" />
                            {t("SECRET_ROW.LOCK")}
                          </DropdownMenuItem>
                        ))}
                      {canArchive && (
                        <DropdownMenuItem onClick={() => setLifecycleAction("delete")}>
                          <Archive className="mr-2 h-4 w-4" />
                          {t("SECRET_ROW.ARCHIVE")}
                        </DropdownMenuItem>
                      )}
                    </>
                  )}
                  {!isDeleted && hasLifecycleItems && canAudit && <DropdownMenuSeparator />}
                  {canAudit && (
                    <DropdownMenuItem onClick={() => setAuditOpen(true)}>
                      <History className="mr-2 h-4 w-4" />
                      {t("SECRET_ROW.AUDIT")}
                    </DropdownMenuItem>
                  )}
                </DropdownMenuContent>
              </DropdownMenu>
            )}
          </div>
        </TableCell>
      </TableRow>

      {expanded && (
        <TableRow className="hover:bg-transparent">
          <TableCell colSpan={6} className="p-0">
            <SecretDetail secret={secret} />
          </TableCell>
        </TableRow>
      )}

      {revealOpen && (
        <RevealSecretModal open={revealOpen} onOpenChange={setRevealOpen} secret={secret} />
      )}
      {editOpen && <SecretFormModal open={editOpen} onOpenChange={setEditOpen} secret={secret} />}
      {rotateOpen && (
        <RotateSecretModal open={rotateOpen} onOpenChange={setRotateOpen} secret={secret} />
      )}
      {auditOpen && (
        <SecretAuditModal open={auditOpen} onOpenChange={setAuditOpen} secret={secret} />
      )}
      {lifecycleAction && (
        <SecretActionDialog
          open
          onOpenChange={(open) => !open && setLifecycleAction(null)}
          secret={secret}
          action={lifecycleAction}
        />
      )}
    </>
  );
}
