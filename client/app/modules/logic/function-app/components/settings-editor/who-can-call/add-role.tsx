import { useId, useState, type KeyboardEvent, type UIEvent } from "react";
import { Search } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useDebounce } from "@/modules/logic/hooks/use-debounce";
import { useAccessRoleSearch } from "@/modules/logic/function-app/hooks/use-function-access";
import type { IAccessRole } from "@/modules/logic/function-app/types/function-access.types";

const SEARCH_DELAY_MS = 300;
const NEAR_END_PX = 40;
const ADD_ROLE_KEY = "WHO_CAN_CALL.ADD_ROLE_SEARCH";
const HINT = "se-hint";

/** Loads the next page when the list is scrolled near its end. */
export const loadMoreOnScroll = (
  event: UIEvent<HTMLElement>,
  more: { hasNextPage: boolean; isFetchingNextPage: boolean; fetchNextPage: () => unknown },
) => {
  const box = event.currentTarget;
  if (
    box.scrollHeight - box.scrollTop - box.clientHeight < NEAR_END_PX &&
    more.hasNextPage &&
    !more.isFetchingNextPage
  )
    more.fetchNextPage();
};

/** The next row the arrow key lands on, skipping roles that already have access; -1 when there is none. */
export const nextRoleIndex = (roles: readonly IAccessRole[], from: number, step: 1 | -1) => {
  for (let at = from + step; at >= 0 && at < roles.length; at += step) {
    if (!roles[at].hasAccess) return at;
  }
  return -1;
};

interface IAddRoleProps {
  functionId: string;
  organizationId: string;
  disabled: boolean;
  onAdd: (role: IAccessRole) => void;
}

/**
 * "Add role": a combobox over the organization's roles. The list opens on focus or click with the first page (no typing
 * needed); typing filters on the server; more pages load as the list scrolls. Roles that already have access stay in the
 * list, marked and skipped by the arrow keys.
 */
export const AddRole = ({
  functionId,
  organizationId,
  disabled,
  onAdd,
}: Readonly<IAddRoleProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const id = useId();
  const listId = `${id}-roles`;
  const [search, setSearch] = useState("");
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(-1);
  const debounced = useDebounce(search, SEARCH_DELAY_MS);
  const roles = useAccessRoleSearch(functionId, organizationId, debounced, !disabled && open);
  const items = roles.data?.pages.flatMap((page) => page.items) ?? [];
  const total = roles.data?.pages[0]?.total ?? 0;
  const shown = open && !disabled;
  const optionId = (index: number) => `${id}-role-${index}`;

  const choose = (role: IAccessRole) => {
    if (role.hasAccess) return;
    onAdd(role);
    setSearch("");
    setActive(-1);
    setOpen(false);
  };

  const move = (step: 1 | -1) => {
    setOpen(true);
    const next = nextRoleIndex(items, active, step);
    if (next >= 0) setActive(next);
    else if (step === 1 && roles.hasNextPage && !roles.isFetchingNextPage) roles.fetchNextPage();
  };

  const onKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === "ArrowDown") move(1);
    else if (event.key === "ArrowUp") move(-1);
    else if (event.key === "Enter" && shown && items[active]) choose(items[active]);
    else if (event.key === "Escape" && shown) setOpen(false);
    else return;
    event.preventDefault();
  };

  return (
    <div
      className="se-field"
      onBlur={(event) => !event.currentTarget.contains(event.relatedTarget) && setOpen(false)}
    >
      <div className="se-role-search">
        <Search size={13} aria-hidden />
        <input
          className="se-input"
          role="combobox"
          aria-label={t(ADD_ROLE_KEY)}
          aria-expanded={shown}
          aria-controls={listId}
          aria-autocomplete="list"
          aria-activedescendant={shown && active >= 0 ? optionId(active) : undefined}
          placeholder={t(ADD_ROLE_KEY)}
          value={search}
          disabled={disabled}
          onFocus={() => setOpen(true)}
          onClick={() => setOpen(true)}
          onKeyDown={onKeyDown}
          onChange={(event) => {
            setSearch(event.target.value);
            setActive(-1);
            setOpen(true);
          }}
        />
      </div>
      <ul /* NOSONAR custom combobox listbox (name, slug and state per row): a native <select> cannot render it */
        id={listId}
        role="listbox"
        aria-label={t(ADD_ROLE_KEY)}
        hidden={!shown}
        className="se-results se-scroll"
        onScroll={(event) => loadMoreOnScroll(event, roles)}
        data-testid="role-results"
      >
        {items.map((role, index) => (
          <li /* NOSONAR option of the custom listbox above */
            key={role.slug}
            id={optionId(index)}
            role="option"
            aria-selected={index === active}
            aria-disabled={role.hasAccess || undefined}
            data-active={index === active}
            onMouseDown={(event) => event.preventDefault()}
            onClick={() => choose(role)}
          >
            <span className="flex flex-col">
              <span>{role.name}</span>
              <span className={`${HINT} se-mono`}>{role.slug}</span>
            </span>
            <span className={HINT}>
              {role.hasAccess ? t("WHO_CAN_CALL.HAS_ACCESS") : t("WHO_CAN_CALL.ADD")}
            </span>
          </li>
        ))}
      </ul>
      {shown && (
        <output className={`${HINT} se-role-note`}>
          {items.length === 0 && !roles.isFetching
            ? t("WHO_CAN_CALL.NO_ROLES_MATCH")
            : t("WHO_CAN_CALL.ROLES_MATCH", { shown: items.length, total })}
        </output>
      )}
    </div>
  );
};
