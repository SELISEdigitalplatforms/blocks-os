import { useEffect, useState } from "react";
import { parseAsBoolean, useQueryState } from "nuqs";
import { DomainFormDialog } from "./domain-form-dialog";
import { DomainTable } from "./domain-table";
import type { IDomain } from "@/models/project.model";

interface DomainsSectionProps {
  applications: IDomain[];
}

export const DomainsSection = ({ applications }: DomainsSectionProps) => {
  const [addDialogOpen, setAddDialogOpen] = useState(false);

  // Lets the command palette's "Add Domain" action deep-link here via `?addDomain=true`.
  const [addDomainQueryParam, setAddDomainQueryParam] = useQueryState(
    "addDomain",
    parseAsBoolean.withDefault(false),
  );
  useEffect(() => {
    if (!addDomainQueryParam) return;
    // eslint-disable-next-line react-hooks/set-state-in-effect -- synchronizing with the URL's deep-link flag, not deriving local state
    setAddDialogOpen(true);
    void setAddDomainQueryParam(null);
  }, [addDomainQueryParam, setAddDomainQueryParam]);

  return (
    <>
      {/* Add dialog — self-contained here, no prop callbacks needed */}
      <DomainFormDialog
        open={addDialogOpen}
        onOpenChange={setAddDialogOpen}
        // No application prop → add mode
      />

      <DomainTable data={applications} onAddDomain={() => setAddDialogOpen(true)} />
    </>
  );
};
