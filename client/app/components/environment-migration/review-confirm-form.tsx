import { Fragment, useMemo, useState } from "react";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { useNavigate } from "react-router";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui-kits/card/card";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@/components/ui-kits/form/form";
import { InputOTP, InputOTPGroup, InputOTPSlot } from "@/components/ui-kits/input-otp/input-otp";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import { transferJobReasonText } from "@/components/data-transfer/transfer-job-reason-text";
import type {
  IMigrationAreaReview,
  IMigrationRequest,
} from "@blocks-identifier/models/project.model";
import { useCountDown } from "@seliseblocks/genesis-os/hooks";
import { useInitiateMigration, useReviewMigration, useVerifyMigration } from "@/hooks/use-project";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { useProjectStore, useT, tStatic } from "@seliseblocks/genesis-os";
import { useDataMigrationFormState } from "./migration-form-state";
import {
  buildMigrationAreas,
  createMigrationVerificationSchema,
  getMigrationAreaLabel,
} from "./migration-form-schema";

const I18N_MODULE = "os.environments";

const CustomInputOTPSlot = ({ index }: { index: number }) => (
  <InputOTPSlot
    index={index}
    className="h-12 w-[46px] rounded-sm border px-4 py-3.5 first:rounded-l-sm first:border-l last:rounded-r-sm"
  />
);

type ReviewRowProps = {
  review: IMigrationAreaReview;
  isOpen: boolean;
  onToggle: () => void;
};

/** One feature of the review: its counts, or the reason it could not be reviewed. */
const ReviewRow = ({ review, isOpen, onToggle }: ReviewRowProps) => {
  const { t } = useT(I18N_MODULE);
  const label = getMigrationAreaLabel(review.area);

  if (review.reasonCode) {
    return (
      <TableRow>
        <TableCell className="font-medium">{label}</TableCell>
        <TableCell colSpan={4} className="text-muted-foreground">
          {transferJobReasonText(review.reasonCode)}
        </TableCell>
      </TableRow>
    );
  }

  return (
    <Fragment>
      <TableRow>
        <TableCell className="font-medium">{label}</TableCell>
        <TableCell>{review.new}</TableCell>
        <TableCell>{review.update}</TableCell>
        <TableCell>{review.unchanged}</TableCell>
        <TableCell>
          {review.blocked > 0 ? (
            <Button
              type="button"
              variant="link"
              className="h-auto p-0"
              aria-expanded={isOpen}
              aria-label={t("REVIEW_CONFIRM_FORM.SHOW_CANT_MOVE", {
                count: review.blocked,
                name: label,
              })}
              onClick={onToggle}
            >
              {review.blocked}
            </Button>
          ) : (
            review.blocked
          )}
        </TableCell>
      </TableRow>
      {isOpen && review.blocked > 0 && (
        <TableRow>
          <TableCell colSpan={5}>
            <ul className="space-y-1 text-sm">
              {(review.issues ?? []).map((issue, index) => (
                <li key={`${issue.name}-${index}`}>
                  <span className="font-medium">{issue.name}</span>
                  <span className="text-muted-foreground">
                    {" "}
                    — {transferJobReasonText(issue.code, issue.values)}
                  </span>
                </li>
              ))}
            </ul>
          </TableCell>
        </TableRow>
      )}
    </Fragment>
  );
};

export const ReviewConfirmForm = () => {
  const { t } = useT(I18N_MODULE);
  const navigate = useNavigate();
  const { formData } = useDataMigrationFormState();
  const groupId = useProjectStore().selectedTenantGroup;
  const [isVerificationModalOpen, setIsVerificationModalOpen] = useState(false);
  const [verificationId, setVerificationId] = useState("");
  const { remainingTime, reset } = useCountDown(300);

  const [confirmed, setConfirmed] = useState(false);
  const [openArea, setOpenArea] = useState<string | null>(null);

  const migrationPayload = useMemo((): IMigrationRequest | undefined => {
    const areas = buildMigrationAreas(formData[0].groups);
    if (!groupId || areas.length === 0) return undefined;
    return {
      projectKey: formData[0].sourceEnvironment,
      targetedProjectKey: formData[0].targetEnvironment,
      tenantGroupId: groupId,
      areas,
    };
  }, [formData, groupId]);

  const {
    data: reviews,
    isLoading: isReviewing,
    isError: isReviewFailed,
    refetch: retryReview,
  } = useReviewMigration(migrationPayload);

  const { mutateAsync: initiateMigration, isPending: isInitiating } = useInitiateMigration();
  const { mutateAsync: verifyMigration, isPending: isVerifying } = useVerifyMigration();

  const verificationForm = useForm({
    resolver: zodResolver(createMigrationVerificationSchema()),
    defaultValues: { verificationCode: "" },
  });

  const handleStartMigration = async () => {
    if (!groupId || !migrationPayload) {
      showErrorToast({
        errors: { general: tStatic(I18N_MODULE, "REVIEW_CONFIRM_FORM.NO_PROJECT_SELECTED") },
      });
      return;
    }

    try {
      const response = await initiateMigration(migrationPayload);
      if (response.isSuccess && response.verificationId) {
        setVerificationId(response.verificationId);
        setIsVerificationModalOpen(true);
        reset();
        return;
      }
      showErrorToast({
        errors: {
          general: tStatic(I18N_MODULE, "REVIEW_CONFIRM_FORM.FAILED_TO_INITIATE_MIGRATION"),
        },
      });
    } catch {
      showErrorToast({
        errors: {
          general: tStatic(I18N_MODULE, "REVIEW_CONFIRM_FORM.AN_ERROR_OCCURRED_WHILE_INITIATING"),
        },
      });
    }
  };

  const handleResendVerification = async () => {
    if (!groupId || !migrationPayload) {
      showErrorToast({
        errors: { general: tStatic(I18N_MODULE, "REVIEW_CONFIRM_FORM.NO_PROJECT_SELECTED") },
      });
      return;
    }

    try {
      const response = await initiateMigration(migrationPayload);
      if (response.isSuccess && response.verificationId) {
        setVerificationId(response.verificationId);
        reset();
        showSuccessToast({
          description: t("REVIEW_CONFIRM_FORM.VERIFICATION_CODE_SENT"),
        });
        return;
      }
      showErrorToast({
        errors: {
          general: tStatic(I18N_MODULE, "REVIEW_CONFIRM_FORM.FAILED_TO_RESEND_VERIFICATION_CODE"),
        },
      });
    } catch {
      showErrorToast({
        errors: {
          general: tStatic(I18N_MODULE, "REVIEW_CONFIRM_FORM.AN_ERROR_OCCURRED_WHILE_RESENDING"),
        },
      });
    }
  };

  const handleVerifyMigration = async (values: { verificationCode: string }) => {
    try {
      const response = await verifyMigration({
        verificationId,
        verificationCode: values.verificationCode,
        tenantGroupId: groupId ?? "",
      });

      if (response.isSuccess && response.isValid) {
        showSuccessToast({ description: t("REVIEW_CONFIRM_FORM.MIGRATION_HAS_BEEN_STARTED_YOU") });
        setIsVerificationModalOpen(false);
        navigate(groupId ? `/app/project/${groupId}/environments` : "/app/console");
        return;
      }
      showErrorToast({
        errors: { general: tStatic(I18N_MODULE, "REVIEW_CONFIRM_FORM.INVALID_VERIFICATION_CODE") },
      });
    } catch {
      showErrorToast({
        errors: {
          general: tStatic(
            I18N_MODULE,
            "REVIEW_CONFIRM_FORM.AN_ERROR_OCCURRED_DURING_VERIFICATION",
          ),
        },
      });
    }
  };

  const hasSelection = !!migrationPayload;
  const canStart = hasSelection && confirmed && !isInitiating && !isReviewing && !isReviewFailed;

  return (
    <>
      <div className="mt-4 flex flex-col gap-6 text-left">
        <div>
          <p className="text-3xl font-bold tracking-tight">
            {t("REVIEW_CONFIRM_FORM.REVIEW_CONFIRM")}
          </p>
          <p className="mt-2 text-sm text-muted-foreground">
            {t("REVIEW_CONFIRM_FORM.CHECK_THE_DETAILS_BELOW_BEFORE")}
          </p>
        </div>

        <div className="rounded-lg border border-yellow-200 bg-yellow-50 p-4">
          <p className="text-sm text-yellow-800">
            {t("REVIEW_CONFIRM_FORM.YOU_ARE_ABOUT_TO_MIGRATE", {
              strong: t("REVIEW_CONFIRM_FORM.PLEASE_NOTE"),
            })}
          </p>
        </div>

        <Card>
          <CardHeader>
            <CardTitle>{t("REVIEW_CONFIRM_FORM.SUMMARY")}</CardTitle>
          </CardHeader>
          <CardContent className="space-y-4">
            <div className="grid grid-cols-2 gap-4">
              <div>
                <p className="text-sm font-medium text-muted-foreground">
                  {t("REVIEW_CONFIRM_FORM.SOURCE_ENVIRONMENT")}
                </p>
                <p className="text-base font-medium">
                  {formData[0].sourceEnvironmentName || formData[0].sourceEnvironment}
                </p>
              </div>
              <div>
                <p className="text-sm font-medium text-muted-foreground">
                  {t("REVIEW_CONFIRM_FORM.TARGET_ENVIRONMENT")}
                </p>
                <p className="text-base font-medium">
                  {formData[0].targetEnvironmentName || formData[0].targetEnvironment}
                </p>
              </div>
            </div>

            {hasSelection && (
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>{t("REVIEW_CONFIRM_FORM.FEATURE")}</TableHead>
                    <TableHead>{t("REVIEW_CONFIRM_FORM.NEW")}</TableHead>
                    <TableHead>{t("REVIEW_CONFIRM_FORM.UPDATE")}</TableHead>
                    <TableHead>{t("REVIEW_CONFIRM_FORM.NO_CHANGE")}</TableHead>
                    <TableHead>{t("REVIEW_CONFIRM_FORM.CANT_MOVE")}</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {isReviewing && (
                    <TableRow>
                      <TableCell colSpan={5} className="text-muted-foreground">
                        {t("REVIEW_CONFIRM_FORM.REVIEWING")}
                      </TableCell>
                    </TableRow>
                  )}
                  {isReviewFailed && (
                    <TableRow>
                      <TableCell colSpan={5} className="text-muted-foreground">
                        {t("REVIEW_CONFIRM_FORM.REVIEW_FAILED")}{" "}
                        <Button
                          type="button"
                          variant="link"
                          className="h-auto p-0"
                          onClick={() => void retryReview()}
                        >
                          {t("common:RETRY")}
                        </Button>
                      </TableCell>
                    </TableRow>
                  )}
                  {(reviews ?? []).map((review) => (
                    <ReviewRow
                      key={review.area}
                      review={review}
                      isOpen={openArea === review.area}
                      onToggle={() =>
                        setOpenArea((current) => (current === review.area ? null : review.area))
                      }
                    />
                  ))}
                </TableBody>
              </Table>
            )}
          </CardContent>
        </Card>

        <label className="flex cursor-pointer items-center gap-2 text-sm">
          <Checkbox
            checked={confirmed}
            onCheckedChange={(checked) => setConfirmed(checked === true)}
          />
          <span>{t("REVIEW_CONFIRM_FORM.CONFIRM")}</span>
        </label>

        <div className="flex gap-2">
          <Button type="button" onClick={handleStartMigration} disabled={!canStart}>
            {isInitiating
              ? t("REVIEW_CONFIRM_FORM.STARTING_MIGRATION")
              : t("REVIEW_CONFIRM_FORM.START_MIGRATION")}
          </Button>
        </div>
      </div>

      <Dialog open={isVerificationModalOpen} onOpenChange={setIsVerificationModalOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>{t("REVIEW_CONFIRM_FORM.VERIFY_YOUR_MIGRATION")}</DialogTitle>
            <DialogDescription>
              {t("REVIEW_CONFIRM_FORM.YOU_RE_ABOUT_TO_MIGRATE", {
                strong: `${formData[0].sourceEnvironmentName || formData[0].sourceEnvironment}`,
                strong2: `${formData[0].targetEnvironmentName || formData[0].targetEnvironment}`,
              })}
            </DialogDescription>
          </DialogHeader>

          <div className="space-y-4">
            <p className="text-sm text-medium-emphasis">
              {t("REVIEW_CONFIRM_FORM.WE_VE_SENT_A_VERIFICATION")}
            </p>

            <Form {...verificationForm}>
              <form
                onSubmit={verificationForm.handleSubmit(handleVerifyMigration)}
                className="space-y-4"
              >
                <FormField
                  control={verificationForm.control}
                  name="verificationCode"
                  render={({ field }) => (
                    <FormItem>
                      <FormLabel>{t("REVIEW_CONFIRM_FORM.VERIFICATION_CODE")}</FormLabel>
                      <FormControl>
                        <InputOTP maxLength={5} {...field}>
                          <InputOTPGroup className="gap-4">
                            <CustomInputOTPSlot index={0} />
                            <CustomInputOTPSlot index={1} />
                            <CustomInputOTPSlot index={2} />
                            <CustomInputOTPSlot index={3} />
                            <CustomInputOTPSlot index={4} />
                          </InputOTPGroup>
                        </InputOTP>
                      </FormControl>
                      <FormMessage />
                    </FormItem>
                  )}
                />

                <div className="text-sm text-medium-emphasis">
                  <p>
                    {t("REVIEW_CONFIRM_FORM.DID_NOT_RECEIVE_MAIL")}{" "}
                    <Button
                      type="button"
                      variant="link"
                      className="p-0 text-sm font-medium no-underline!"
                      disabled={!!remainingTime || isInitiating}
                      onClick={handleResendVerification}
                    >
                      {remainingTime
                        ? t("REVIEW_CONFIRM_FORM.RESEND_IN", {
                            value1: Math.floor(remainingTime / 60),
                            value2: String(remainingTime % 60).padStart(2, "0"),
                          })
                        : t("REVIEW_CONFIRM_FORM.RESEND")}
                    </Button>
                  </p>
                </div>

                <div className="flex justify-end gap-2">
                  <Button
                    type="button"
                    variant="outline"
                    onClick={() => setIsVerificationModalOpen(false)}
                    disabled={isVerifying}
                  >
                    {t("common:CANCEL")}
                  </Button>
                  <Button type="submit" disabled={isVerifying}>
                    {isVerifying
                      ? t("REVIEW_CONFIRM_FORM.VERIFYING")
                      : t("REVIEW_CONFIRM_FORM.VERIFY_BEGIN")}
                  </Button>
                </div>
              </form>
            </Form>
          </div>
        </DialogContent>
      </Dialog>
    </>
  );
};
