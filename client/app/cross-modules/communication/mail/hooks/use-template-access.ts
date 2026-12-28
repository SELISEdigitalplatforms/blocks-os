import { useCan } from "@/lib/feature-access/feature-access-context";

/**
 * Who may change an email template (SPEC37 Appendix B): saving, cloning, copying or sending a
 * test needs `email-management::manage`, `email::manage` or `iam-settings::manage`; deleting one
 * needs `email-management::delete`, the only operation the server's list accepts for it. Reading
 * the mailbox needs `email-management::mailbox` and sending a test to any address
 * `email-management::send-any` (SPEC38 §4). The API checks every call again.
 */
export const useTemplateAccess = () => {
  const can = useCan();
  return {
    canSave:
      can("email-management", "manage") || can("email", "manage") || can("iam-settings", "manage"),
    canDelete: can("email-management", "delete"),
    canReadMailbox: can("email-management", "mailbox"),
    canSendToAny: can("email-management", "send-any"),
  };
};
