"use client";

import { DropdownSearchInput } from "@/layouts/project-overview/project-dropdown-search";
import { Mail, User } from "lucide-react";
import { parseAsArrayOf, parseAsInteger, parseAsString, useQueryStates } from "nuqs";
import { useT } from "@seliseblocks/genesis-os";

export type PeopleSearchField = "name" | "email";

export const usePeopleFilterQueryParams = () => {
  const [queryParams, setQueryParams] = useQueryStates({
    page: parseAsInteger.withDefault(0),
    pageSize: parseAsInteger.withDefault(10),
    search: parseAsString.withDefault(""),
    searchField: parseAsString.withDefault("name"),
    environments: parseAsArrayOf(parseAsString).withDefault([]),
    status: parseAsArrayOf(parseAsString).withDefault([]),
  });
  return { queryParams, setQueryParams };
};

export const PeopleFilterToolbar = () => {
  const { t } = useT("os.people");
  const { queryParams, setQueryParams } = usePeopleFilterQueryParams();

  return (
    <DropdownSearchInput
      placeholder={t("PEOPLE_FILTER_TOOLBAR.MINIMUM_3_CHARACTERS")}
      debounceMs={2000}
      minSearchLength={3}
      keepValueOnTypeChange
      value={{ selected: queryParams.searchField as PeopleSearchField, value: queryParams.search }}
      onChange={({ selected, value }) =>
        setQueryParams((previous) => ({
          ...previous,
          searchField: selected,
          search: value,
          page: 0,
        }))
      }
      options={[
        {
          value: "name",
          label: (
            <span className="flex items-center gap-2">
              <User className="aspect-square w-4" />
              {t("common:NAME")}
            </span>
          ),
        },
        {
          value: "email",
          label: (
            <span className="flex items-center gap-2">
              <Mail className="aspect-square w-4" />
              {t("common:EMAIL")}
            </span>
          ),
        },
      ]}
    />
  );
};
