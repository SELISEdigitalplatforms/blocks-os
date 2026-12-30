import { useState } from "react";
import { useForm } from "react-hook-form";
import { Form, FormField, FormItem, FormMessage } from "@/components/ui-kits/form/form";
import {
  createProjectEnvironmentFormDefaultValue,
  createCreateProjectEnvironmentFormSchema,
  getEnvironmentOptions,
} from "./utils";
import { ProjectEnvironmentCheckboxes } from "../project-environment-checkboxes";
import { zodResolver } from "@hookform/resolvers/zod";
import { Button } from "@/components/ui-kits/button/button";
import { useCreateProjectFormState } from "../../utils";
import { useProjectForm } from "@/hooks/use-project";
import { useT } from "@seliseblocks/genesis-os";
import { useBillingPlans } from "@/pages/subscription-usage/use-subscription-usage";
import { PlanPickerDialog } from "@/components/plan-picker-dialog/plan-picker-dialog";
export const CreateProjectEnvironmentsForm = () => {
  const { t } = useT("os.create-project");
  const { isPending, saveProject } = useProjectForm();
  const { formData, setFormData } = useCreateProjectFormState();
  // The plan the project starts on is picked last, in a dialog. Without plans (billing not
  // configured on the host, no permission, an error) the project is created on the default plan.
  const plansQuery = useBillingPlans();
  const plans = plansQuery.data ?? [];
  const plansUnavailable = plansQuery.isError || (plansQuery.isSuccess && plans.length === 0);
  const [pickingPlan, setPickingPlan] = useState(false);
  const form = useForm({
    defaultValues: formData[2],
    resolver: zodResolver(createCreateProjectEnvironmentFormSchema()),
  });
  const onSubmitHandler = (values: typeof createProjectEnvironmentFormDefaultValue) => {
    const sortedEnvironments = [...values.environments].sort(
      (a: { value: string }, b: { value: string }) => {
        const aIndex = getEnvironmentOptions().find((opt) => opt.value === a.value)?.index ?? 0;
        const bIndex = getEnvironmentOptions().find((opt) => opt.value === b.value)?.index ?? 0;
        return aIndex - bIndex;
      },
    );
    setFormData(2, { ...values, environments: sortedEnvironments });
    if (plansUnavailable) {
      saveProject();
      return;
    }
    setPickingPlan(true);
  };
  const createOnPlan = async (planCode: string | null, payFirst?: boolean) => {
    await saveProject(planCode, payFirst);
    setPickingPlan(false);
  };
  const { isValid } = form.formState;
  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit(onSubmitHandler)}>
        <div className="mt-4 flex flex-col gap-1 text-left">
          <p className="text-3xl font-bold tracking-tight">
            {t("CREATE_PROJECT_ENVIRONMENTS_FORM.SELECT_ENVIRONMENTS")}
          </p>
          <p className="text-base font-normal tracking-tight">
            {t("CREATE_PROJECT_ENVIRONMENTS_FORM.SELECT_THE_ENVIRONMENTS_YOU_WANT")}
          </p>
          <div className="">
            <div className="mt-8 text-sm">
              <FormField
                control={form.control}
                name="environments"
                render={({ field }) => (
                  <FormItem>
                    <ProjectEnvironmentCheckboxes
                      selected={(field.value || []).map((env: { value: string }) => env.value)}
                      onToggle={(environment, checked) => {
                        const currentValues = [...(field.value || [])];
                        if (checked) {
                          field.onChange([...currentValues, { value: environment }]);
                        } else {
                          field.onChange(
                            currentValues.filter(
                              (env: { value: string }) => env.value !== environment,
                            ),
                          );
                        }
                      }}
                    />
                    <FormMessage />
                  </FormItem>
                )}
              />
            </div>
          </div>
        </div>
        <div className="mb-4 mt-10">
          <Button size="lg" disabled={!isValid || isPending}>
            {t("common:SUBMIT")}
          </Button>
        </div>
      </form>
      {pickingPlan && (
        <PlanPickerDialog
          open
          plans={plans}
          isLoading={plansQuery.isLoading}
          isUnavailable={plansUnavailable}
          isCreating={isPending}
          // OS creates every project's billing account as offline (the Worker's ProjectBillingAdapter).
          payByInvoice
          onConfirm={createOnPlan}
          onCancel={() => setPickingPlan(false)}
        />
      )}
    </Form>
  );
};
