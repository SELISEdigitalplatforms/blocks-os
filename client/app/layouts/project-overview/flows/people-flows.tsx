import { projectText } from "@/layouts/project-overview/project-text";
import { useGetPeople, useRemoveAccess, useTransferOwnership } from "@/hooks/use-people";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import type { PeopleGroupedByEnvironments } from "@/models/people";
import { type ConfirmProps, type PickerProps, type PickerTarget } from "@/pages/console/palette";
import { ConfirmStep, PickerEmpty, PickerLoading, PickerRow } from "@/pages/console/palette";

/**
 * One page deep enough to cover any project this palette is useful for. The list is not paged
 * here on purpose: cmdk already filters the rendered rows against the palette's own input, so
 * a second, server-side search box would be the only thing a paged picker could add.
 */
const PICKER_PAGE_SIZE = 100;

const displayName = (person: PeopleGroupedByEnvironments): string => {
  const { firstName, lastName, email } = person.peopleDetails;
  const full = [firstName, lastName].filter(Boolean).join(" ").trim();
  return full || email;
};

const toTarget = (person: PeopleGroupedByEnvironments): PickerTarget => ({
  id: person.peopleDetails.userId || person.peopleDetails.email,
  name: displayName(person),
  desc: projectText("UI_VALUE_VALUE", {
    value0: String(person.peopleDetails.email),
    value1: String(person.role === "owner" ? "Owner" : "Contributor"),
  }),
  payload: person,
});

const usePeoplePicker = () =>
  useGetPeople({ page: 0, pageSize: PICKER_PAGE_SIZE, filter: "", searchField: "name" });

/** Members whose access can be revoked — owners cannot, so they are left out. */
export function RemoveAccessPicker({ onPick }: PickerProps) {
  const { data, isLoading } = usePeoplePicker();

  if (isLoading) return <PickerLoading />;

  const people = (data?.peoples ?? []).filter((person) => person.role !== "owner");
  if (people.length === 0) {
    return (
      <PickerEmpty
        message={projectText("UI_NO_MEMBERS_TO_REMOVE_THE_PROJECT_HAS_ONLY_ITS_OWNER")}
      />
    );
  }

  return (
    <>
      {people.map((person) => (
        <PickerRow key={person.peopleDetails.email} target={toTarget(person)} onPick={onPick} />
      ))}
    </>
  );
}

export function RemoveAccessConfirm({ scopeId, target, onDone, onCancel }: ConfirmProps) {
  const person = target.payload as PeopleGroupedByEnvironments;
  const { mutateAsync, isPending } = useRemoveAccess();

  // Revoking is per environment row, so every tenant this person holds in the group goes at
  // once — the same set the People table sends for its own Remove Access.
  const tenantIds = person.sharedEnviroments
    .map((environment) => environment.tenantId)
    .filter((id): id is string => Boolean(id));

  const handleConfirm = async () => {
    try {
      await mutateAsync({
        email: person.peopleDetails.email,
        tenantIds,
        groupId: scopeId,
      });
      showSuccessToast({
        get description() {
          return projectText("UI_REMOVED_ACCESS_SUCCESSFULLY");
        },
      });
      onDone();
    } catch (error) {
      showErrorToast({ errors: error });
    }
  };

  return (
    <ConfirmStep
      title={projectText("UI_REMOVE_VALUE_FROM_THIS_PROJECT", { value0: String(target.name) })}
      body={
        <>
          <p>
            {person.peopleDetails.email} {projectText("UI_LOSES_ACCESS_TO")}{" "}
            {tenantIds.length === 1 ? "this environment" : `all ${tenantIds.length} environments`}{" "}
            {projectText("UI_IN_THE_PROJECT")}
          </p>
          <p className="mt-1">{projectText("UI_THEY_CAN_BE_INVITED_AGAIN_LATER")}</p>
        </>
      }
      confirmLabel={projectText("UI_REMOVE_ACCESS")}
      isPending={isPending}
      disabled={tenantIds.length === 0}
      onConfirm={handleConfirm}
      onCancel={onCancel}
    />
  );
}

/** Ownership can only move to someone already on the project, and never to the current owner. */
export function TransferOwnershipPicker({ onPick }: PickerProps) {
  const { data, isLoading } = usePeoplePicker();

  if (isLoading) return <PickerLoading />;

  const candidates = (data?.peoples ?? []).filter((person) => person.role !== "owner");
  if (candidates.length === 0) {
    return (
      <PickerEmpty
        message={projectText("UI_INVITE_SOMEONE_TO_THE_PROJECT_BEFORE_TRANSFERRING_OWNERSHIP")}
      />
    );
  }

  return (
    <>
      {candidates.map((person) => (
        <PickerRow key={person.peopleDetails.email} target={toTarget(person)} onPick={onPick} />
      ))}
    </>
  );
}

export function TransferOwnershipConfirm({ scopeId, target, onDone, onCancel }: ConfirmProps) {
  const person = target.payload as PeopleGroupedByEnvironments;
  const { mutateAsync, isPending } = useTransferOwnership();

  const handleConfirm = async () => {
    try {
      await mutateAsync({
        tenantGroupId: scopeId,
        transferToUserEmail: person.peopleDetails.email,
      });
      showSuccessToast({
        get description() {
          return projectText("UI_OWNERSHIP_TRANSFERRED_SUCCESSFULLY");
        },
      });
      onDone();
    } catch (error) {
      showErrorToast({ errors: error });
    }
  };

  return (
    <ConfirmStep
      title={projectText("UI_MAKE_VALUE_THE_OWNER", { value0: String(target.name) })}
      body={
        <>
          <p>
            {person.peopleDetails.email}{" "}
            {projectText("UI_TAKES_OVER_EVERY_OWNER_ONLY_CAPABILITY_ON_THIS_PROJECT")}
          </p>
          <p className="mt-1">
            {projectText("UI_YOU_BECOME_A_CONTRIBUTOR_AND_CANNOT_UNDO_THIS_YOURSELF")}
          </p>
        </>
      }
      confirmLabel={projectText("UI_TRANSFER_OWNERSHIP")}
      isPending={isPending}
      onConfirm={handleConfirm}
      onCancel={onCancel}
    />
  );
}
