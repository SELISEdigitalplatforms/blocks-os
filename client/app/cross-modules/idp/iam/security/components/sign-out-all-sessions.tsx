import { useMemo, useRef, useState } from "react";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { useAuthStore } from "@seliseblocks/genesis-os/store";
import { Button } from "@/components/ui-kits/button/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from "@/components/ui-kits/dialog/dialog";
import {
  Form,
  FormControl,
  FormDescription,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@/components/ui-kits/form/form";
import { Textarea } from "@/components/ui-kits/textarea/textarea";
import { showSuccessToast } from "@/hooks/use-toast";
import { useCan } from "@/lib/feature-access/feature-access-context";
import { isHttpErrorStatus } from "@/lib/http/http-error.util";
import { DisabledReason } from "@blocks-idp/iam/components/disabled-reason";
import { getUserDisplayName, type UserNameFields } from "@blocks-idp/iam/utils/user-display-name";
import { useRevokeUserSessions, useUserSessions } from "../hooks";

const I18N_MODULE = "os.idp.security";

// blocks-iam accepts 3 to 500 characters after trimming.
const REASON_MIN_LENGTH = 3;
const REASON_MAX_LENGTH = 500;

const createReasonSchema = (t: (key: string) => string) =>
  z.object({
    reason: z
      .string()
      .trim()
      .min(REASON_MIN_LENGTH, t("SIGN_OUT_ALL.REASON_TOO_SHORT"))
      .max(REASON_MAX_LENGTH, t("SIGN_OUT_ALL.REASON_TOO_LONG")),
  });

/** The text for a refused request: server texts are never shown. */
const requestErrorKey = (error: unknown) => {
  const code =
    typeof error === "object" && error !== null && "errors" in error
      ? (error as { errors?: { error?: unknown } }).errors?.error
      : undefined;
  if (isHttpErrorStatus(error, 400) && code === "cannot_revoke_own_sessions") {
    return "SIGN_OUT_ALL.OWN_ACCOUNT";
  }
  if (isHttpErrorStatus(error, 403)) return "SIGN_OUT_ALL.ERROR_FORBIDDEN";
  return "SIGN_OUT_ALL.ERROR_GENERIC";
};

type SignOutAllSessionsProps = {
  userId: string;
  /** The person, once loaded; until then the button is off. */
  user?: UserNameFields | null;
  /** When set, the button is off for this reason (e.g. a person the caller cannot manage). */
  readOnlyReason?: string;
};

/**
 * Ends every session of one person, with a reason, through blocks-iam. Shown only to members who
 * hold `users::status`; off for the caller's own account, a person they cannot manage, and an
 * empty session list. The dialog closes only on a full success; otherwise it keeps the reason so
 * the admin can confirm again.
 */
export const SignOutAllSessions = ({
  userId,
  user,
  readOnlyReason,
}: Readonly<SignOutAllSessionsProps>) => {
  const { t } = useT(I18N_MODULE);
  const can = useCan();
  const callerId = useAuthStore().user?.sub;
  // Same query as the session list below, so the tab still sends one sessions request.
  const { data: sessions } = useUserSessions(userId);
  const { mutateAsync, isPending } = useRevokeUserSessions(userId);
  const [open, setOpen] = useState(false);
  const [requestError, setRequestError] = useState<string | null>(null);
  // Guards the submit that lands before the pending state has re-rendered the disabled button.
  const inFlight = useRef(false);
  const schema = useMemo(() => createReasonSchema(t), [t]);
  const form = useForm({ defaultValues: { reason: "" }, resolver: zodResolver(schema) });
  const { reset } = form;

  if (!can("users", "status")) return null;

  // `isSelf` of useUserManageability is false for unrestricted admins, so compare ids here.
  const disabledReason =
    callerId !== undefined && callerId === userId ? t("SIGN_OUT_ALL.OWN_ACCOUNT") : readOnlyReason;
  const disabled = Boolean(disabledReason) || !user || !sessions?.length;

  // Every opening starts from an empty reason, without a leftover error; nothing closes it while a
  // request is in flight.
  const changeOpen = (next: boolean) => {
    if (isPending || inFlight.current) return;
    if (next) {
      reset({ reason: "" });
      setRequestError(null);
    }
    setOpen(next);
  };

  const signOutAll = async ({ reason }: z.output<typeof schema>) => {
    if (inFlight.current) return;
    inFlight.current = true;
    setRequestError(null);
    try {
      const { revokedSessions, failedSessions } = await mutateAsync(reason);
      if (failedSessions > 0) {
        setRequestError(
          t("SIGN_OUT_ALL.PARTIAL", { ended: revokedSessions, failed: failedSessions }),
        );
      } else {
        showSuccessToast({ description: t("SIGN_OUT_ALL.SUCCESS", { count: revokedSessions }) });
        setOpen(false);
      }
    } catch (error) {
      setRequestError(t(requestErrorKey(error)));
    } finally {
      inFlight.current = false;
    }
  };

  return (
    <div className="flex justify-end">
      <Dialog open={open} onOpenChange={changeOpen}>
        <DisabledReason reason={disabledReason}>
          <DialogTrigger asChild>
            <Button variant="destructive-outline" size="sm" disabled={disabled}>
              {t("SIGN_OUT_ALL.BUTTON")}
            </Button>
          </DialogTrigger>
        </DisabledReason>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>{t("SIGN_OUT_ALL.DIALOG_TITLE")}</DialogTitle>
            <DialogDescription className="wrap-anywhere">
              {t("SIGN_OUT_ALL.DIALOG_DESCRIPTION", { person: getUserDisplayName(user) })}
            </DialogDescription>
          </DialogHeader>
          <Form {...form}>
            <form
              noValidate
              onSubmit={(event) => void form.handleSubmit(signOutAll)(event)}
              className="flex flex-col gap-4"
            >
              <FormField
                control={form.control}
                name="reason"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel>{t("SIGN_OUT_ALL.REASON_LABEL")}</FormLabel>
                    <FormControl>
                      <Textarea
                        {...field}
                        maxLength={REASON_MAX_LENGTH}
                        placeholder={t("SIGN_OUT_ALL.REASON_PLACEHOLDER")}
                      />
                    </FormControl>
                    <FormDescription>{t("SIGN_OUT_ALL.REASON_HINT")}</FormDescription>
                    <FormMessage />
                  </FormItem>
                )}
              />
              {requestError ? (
                <p role="alert" className="text-sm text-destructive">
                  {requestError}
                </p>
              ) : null}
              <DialogFooter>
                <Button
                  type="button"
                  variant="outline"
                  disabled={isPending}
                  onClick={() => changeOpen(false)}
                >
                  {t("common:CANCEL")}
                </Button>
                <Button type="submit" variant="destructive" disabled={isPending}>
                  {isPending && <Loader2 className="mr-2 h-4 w-4 animate-spin" />}
                  <span>
                    {isPending ? t("SESSION_LIST_CARD.SIGNING_OUT") : t("SIGN_OUT_ALL.BUTTON")}
                  </span>
                </Button>
              </DialogFooter>
            </form>
          </Form>
        </DialogContent>
      </Dialog>
    </div>
  );
};
